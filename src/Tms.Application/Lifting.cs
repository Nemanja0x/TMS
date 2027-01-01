using System.Globalization;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Jedan razlog zbog kog nalog ne sme (ili uz upozorenje sme) da se utovari, i šta treba uraditi.</summary>
/// <param name="Code">Oznaka pravila i zapisa na koji se odnosi, npr. QUOTA:12.</param>
/// <param name="Overrun">Za koliko je granica prekoračena (litri ili novac); izuzetak važi samo do iznosa koji je odobren.</param>
public record LiftingFinding(string Code, bool Blocking, string Message, string Fix, decimal Overrun);
public record LiftingCheck(int ShipmentId, bool Allowed, List<LiftingFinding> Findings, LiftingWaiver? Waiver);
public record QuotaUsage(Quota Quota, string Customer, string? Product, DateTime? FromUtc, DateTime? ToUtc, decimal LoadedL15, decimal ReservedL15, decimal RemainingL15);
public record CreditUsage(CreditAccount Account, string Customer, decimal LoadedValue, decimal ReservedValue, decimal Available);

/// <summary>Kvote i kredit: da li kupac sme da preuzme robu sa naloga. Proverava se kada nalog ulazi u red, a kod železnice pre prvog vagona.</summary>
public class LiftingService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly OwnershipService _ownership;
    public LiftingService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, OwnershipService ownership) { _ownership = ownership; _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; }

    /// <summary>Jedna količina koju je kupac preuzeo ili će je preuzeti po nalogu koji je već u redu.</summary>
    private sealed record Line(int ShipmentId, int CustomerId, int? ProductId, decimal Loaded, decimal Open, DateTime? LoadedUtc, decimal? UnitPrice);

    private static decimal OpenQuantity(Segment x) => x.Status == SegmentStatus.Done ? 0 : Math.Max(0, x.OrderedQuantity - x.LoadedQuantity);
    private static bool IsLoading(Shipment s) => s.Type is ShipmentType.TruckLoading or ShipmentType.RailLoading;

    /// <summary>Utovari zadatih kupaca, i rezervisane količine po nalozima koji su u toku ili u redu.</summary>
    private List<Line> Lines(IReadOnlyCollection<int> customers)
    {
        var queued = _store.Set<QueueEntry>().Where(e => e.Status != QueueStatus.Completed && e.Status != QueueStatus.Removed && e.Status != QueueStatus.TimedOut).Select(e => e.ShipmentId).ToHashSet();
        var orders = _store.Set<Order>().Where(o => o.Type == OrderType.Sales && customers.Contains(o.PartnerId)).ToDictionary(o => o.Id);
        var shipments = _store.Set<Shipment>().Where(s => s.Status != ShipmentStatus.Cancelled && (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading)).ToList()
            .Where(s => s.Originals().Any(x => customers.Contains(x.PartnerId))).ToList();
        var ids = shipments.Select(s => s.Id).ToHashSet();
        var ended = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && ids.Contains(t.ShipmentId)).Select(t => new { t.ShipmentId, t.SegmentNumber, t.EndedUtc }).ToList()
            .GroupBy(t => (t.ShipmentId, t.SegmentNumber)).ToDictionary(g => g.Key, g => g.Max(t => t.EndedUtc));
        return shipments.SelectMany(s =>
        {
            var reserves = queued.Contains(s.Id) || s.Status is ShipmentStatus.InProgress;
            return s.Originals().Where(x => customers.Contains(x.PartnerId)).Select(x => new Line(s.Id, x.PartnerId, x.ProductId, x.BookedVolumeL15 ?? x.LoadedQuantity, reserves ? OpenQuantity(x) : 0,
                ended.TryGetValue((s.Id, x.ControlNumber ?? x.Number), out var at) ? at : null, orders.GetValueOrDefault(x.OrderId ?? 0)?.UnitPrice));
        }).ToList();
    }

    private QuotaUsage Usage(Quota q, List<Line> lines, int? exceptShipment)
    {
        var (from, to) = _terminal.Period(q.Period, _journal.Now);
        if (q.ValidFrom is { } vf && vf > from) from = vf;
        if (q.ValidTo is { } vt && vt < to) to = vt;
        var mine = lines.Where(l => l.CustomerId == q.CustomerId && (q.ProductId is null || l.ProductId == q.ProductId)).ToList();
        var loaded = mine.Where(l => l.LoadedUtc is { } at && at >= from && at < to).Sum(l => l.Loaded);
        var reserved = mine.Where(l => l.ShipmentId != exceptShipment).Sum(l => l.Open);
        return new QuotaUsage(q, _dir.Name<Company>(q.CustomerId), q.ProductId is null ? null : _dir.Name<Product>(q.ProductId), q.Period == QuotaPeriod.Total ? q.ValidFrom : from, q.Period == QuotaPeriod.Total ? q.ValidTo : to,
            loaded, reserved, q.QuantityL15 - loaded - reserved);
    }
    private CreditUsage Usage(CreditAccount a, List<Line> lines, int? exceptShipment)
    {
        var mine = lines.Where(l => l.CustomerId == a.CustomerId).ToList();
        // Utovareno pre poslednjeg podatka o dugovanju je već u njemu; posle njega se dodaje ovde.
        var loaded = mine.Where(l => l.LoadedUtc is { } at && (a.ExposureAtUtc is null || at > a.ExposureAtUtc)).Sum(l => l.Loaded / 1000m * (l.UnitPrice ?? 0));
        var reserved = mine.Where(l => l.ShipmentId != exceptShipment).Sum(l => l.Open / 1000m * (l.UnitPrice ?? 0));
        return new CreditUsage(a, _dir.Name<Company>(a.CustomerId), Math.Round(loaded, 2), Math.Round(reserved, 2), Math.Round(a.Limit - a.Exposure - loaded - reserved, 2));
    }

    private bool InForce(Quota q) => q.Active && (q.ValidFrom is null || q.ValidFrom <= _journal.Now) && (q.ValidTo is null || q.ValidTo > _journal.Now);
    public List<QuotaUsage> QuotaOverview()
    {
        var quotas = _store.Set<Quota>().OrderBy(q => q.Id).ToList(); var lines = Lines(quotas.Select(q => q.CustomerId).ToHashSet());
        return quotas.Select(q => Usage(q, lines, null)).ToList();
    }
    public List<CreditUsage> CreditOverview()
    {
        var accounts = _store.Set<CreditAccount>().OrderBy(a => a.Id).ToList(); var lines = Lines(accounts.Select(a => a.CustomerId).ToHashSet());
        return accounts.Select(a => Usage(a, lines, null)).ToList();
    }

    public LiftingCheck Check(int shipmentId)
    {
        var s = _store.Get<Shipment>(shipmentId);
        var findings = new List<LiftingFinding>();
        if (!IsLoading(s)) return new LiftingCheck(s.Id, true, findings, null);
        findings.AddRange(_ownership.Check(s));
        var customers = s.Originals().Select(x => x.PartnerId).ToHashSet();
        var quotas = _store.Set<Quota>().Where(q => customers.Contains(q.CustomerId)).ToList().Where(InForce).ToList();
        var accounts = _store.Set<CreditAccount>().Where(a => customers.Contains(a.CustomerId)).ToList();
        if (quotas.Count == 0 && accounts.Count == 0 && findings.Count == 0) return new LiftingCheck(s.Id, true, findings, null);
        var lines = Lines(customers); var currency = _terminal.Current().Currency;
        string L(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture); string C(decimal v) => v.ToString("#,0.00", CultureInfo.InvariantCulture) + " " + currency;

        foreach (var q in quotas)
        {
            var wanted = s.Originals().Where(x => x.PartnerId == q.CustomerId && (q.ProductId is null || x.ProductId == q.ProductId)).Sum(OpenQuantity);
            if (wanted <= 0) continue;
            var u = Usage(q, lines, s.Id); var over = wanted - u.RemainingL15;
            if (over <= 0) continue;
            var what = u.Product is null ? u.Customer : $"{u.Customer}, {u.Product}";
            findings.Add(new LiftingFinding($"QUOTA:{q.Id}", q.Blocking, $"Kvota ({what}): preostalo je {L(Math.Max(0, u.RemainingL15))} L, a nalog traži {L(wanted)} L.",
                $"Smanjite nalog za {L(over)} L, povećajte kvotu ili zatražite izuzetak.", over));
        }
        foreach (var a in accounts)
        {
            var mine = s.Originals().Where(x => x.PartnerId == a.CustomerId).ToList();
            var u = Usage(a, lines, s.Id);
            if (a.OnHold) findings.Add(new LiftingFinding($"HOLD:{a.Id}", true, string.IsNullOrWhiteSpace(a.HoldReason) ? $"Isporuka je zaustavljena za kupca {u.Customer}." : $"Isporuka je zaustavljena za kupca {u.Customer}: {a.HoldReason}",
                "Obratite se prodaji; isporuku pušta onaj ko je zaustavio, ili odobrite izuzetak.", 0));
            var priced = mine.Select(x => (Quantity: OpenQuantity(x), Price: _store.Find<Order>(x.OrderId)?.UnitPrice)).ToList();
            if (priced.Any(x => x.Quantity > 0 && x.Price is null))
                findings.Add(new LiftingFinding($"PRICE:{a.Id}", false, $"Porudžbina kupca {u.Customer} nema cenu, pa njena vrednost nije uračunata u proveru kredita.", "Unesite cenu na porudžbini.", 0));
            var value = Math.Round(priced.Sum(x => x.Quantity / 1000m * (x.Price ?? 0)), 2);
            if (value > 0 && value > u.Available)
                findings.Add(new LiftingFinding($"CREDIT:{a.Id}", true, $"Kredit kupca {u.Customer}: raspoloživo je {C(u.Available)}, a nalog vredi {C(value)}.",
                    $"Potrebna je uplata ili veći limit od {C(value - u.Available)}, ili izuzetak.", value - u.Available));
        }
        var waiver = _store.Set<LiftingWaiver>().Where(w => w.ShipmentId == s.Id).OrderByDescending(w => w.Id).FirstOrDefault();
        return new LiftingCheck(s.Id, findings.Where(f => f.Blocking).All(f => waiver is not null && Covers(waiver, f)), findings, waiver);
    }

    private static string Mark(LiftingFinding f) => $"{f.Code}={f.Overrun.ToString(CultureInfo.InvariantCulture)}";
    private static bool Covers(LiftingWaiver w, LiftingFinding f) => w.Covered.Any(c =>
        c.LastIndexOf('=') is var i and > 0 && c[..i] == f.Code && decimal.TryParse(c[(i + 1)..], NumberStyles.Number, CultureInfo.InvariantCulture, out var approved) && f.Overrun <= approved);

    /// <summary>Zaustavlja nalog koji ne sme da se utovari. Vozaču na kiosku se ne ispisuju finansijski podaci kupca.</summary>
    public void Ensure(int shipmentId, bool forDriver = false)
    {
        var check = Check(shipmentId);
        if (check.Allowed) return;
        if (forDriver) throw TmsException.Conflict("Nalog trenutno nije odobren za utovar. Javite se dispečeru.");
        throw new TmsException("Nalog nije odobren za utovar.", 409, check.Findings.Where(f => f.Blocking).SelectMany(f => new[] { f.Message, f.Fix }));
    }

    public LiftingWaiver Waive(int shipmentId, string? reason)
    {
        Guard.Required(reason, "Razlog");
        var check = Check(shipmentId);
        if (check.Allowed) throw TmsException.Conflict("Nalog je već odobren; izuzetak nije potreban.");
        var blocking = check.Findings.Where(f => f.Blocking).ToList();
        var w = _store.Add(new LiftingWaiver { ShipmentId = shipmentId, Reason = reason!.Trim(), ApprovedBy = _journal.Operator, ApprovedUtc = _journal.Now, Findings = blocking.Select(f => f.Message).ToList(), Covered = blocking.Select(Mark).ToList() });
        _audit.Created(w);
        _journal.Write(LogCategory.Override, $"Nalog {_store.Get<Shipment>(shipmentId).Number}: odobren izuzetak od kvote, kredita ili zalihe vlasnika. Razlog: {w.Reason}", shipmentId);
        return w;
    }

    // ---------- Unos ----------
    public Quota Save(Quota q)
    {
        Customer(q.CustomerId); if (q.ProductId is { } p) _store.Get<Product>(p);
        Guard.Positive(q.QuantityL15, "Količina");
        if (q.ValidFrom is not null && q.ValidTo is not null && q.ValidTo <= q.ValidFrom) throw new TmsException("Period važenja nije ispravan.");
        return Upsert(q);
    }
    public CreditAccount Save(CreditAccount a)
    {
        Customer(a.CustomerId);
        if (a.Limit < 0) throw new TmsException("Kreditni limit ne može biti negativan.");
        if (a.OnHold) Guard.Required(a.HoldReason, "Razlog zaustavljanja"); else a.HoldReason = null;
        if (_store.Set<CreditAccount>().Any(x => x.CustomerId == a.CustomerId && x.Id != a.Id)) throw TmsException.Conflict("Kupac već ima kreditni račun.");
        var old = _store.Find<CreditAccount>(a.Id);
        a.ExposureAtUtc = old is null || old.Exposure != a.Exposure ? _journal.Now : old.ExposureAtUtc;
        return Upsert(a);
    }
    /// <summary>Podatak o dugovanju iz poslovnog sistema. Polje koje nije poslato ostaje kakvo je bilo.</summary>
    public CreditAccount Import(string customerCode, decimal? limit, decimal? exposure, bool? onHold, string? holdReason)
    {
        var c = _store.Set<Company>().FirstOrDefault(x => x.ExternalId == customerCode) ?? throw new TmsException($"Nepoznat kupac '{customerCode}'.", 422);
        var stored = _store.Set<CreditAccount>().FirstOrDefault(x => x.CustomerId == c.Id);
        if (stored is null) { if (limit is null) throw new TmsException("Za novi kreditni račun je obavezan limit.", 422); stored = _store.Add(new CreditAccount { CustomerId = c.Id, Limit = limit.Value }); _audit.Created(stored); }
        var before = Audit.Copy(stored);
        if (limit is { } l) { if (l < 0) throw new TmsException("Kreditni limit ne može biti negativan.", 422); stored.Limit = l; }
        if (exposure is { } e) { stored.Exposure = e; stored.ExposureAtUtc = _journal.Now; }
        if (onHold is { } h) { stored.OnHold = h; stored.HoldReason = h ? holdReason : null; }
        _audit.Updated(before, stored);
        _journal.Write(LogCategory.Erp, $"ERP: osvežen kredit kupca {c.Name}.");
        return stored;
    }
    public void Delete<T>(int id) where T : Entity { var e = _store.Get<T>(id); _audit.Deleted(e); _store.Remove(e); }

    private void Customer(int id) { if (_store.Find<Company>(id) is not { } c || !c.Types.HasFlag(CompanyType.Customer)) throw new TmsException("Polje 'Kupac' je obavezno."); }
    private T Upsert<T>(T e) where T : Entity
    {
        if (e.Id == 0) { _store.Add(e); _audit.Created(e); return e; }
        var old = _store.Get<T>(e.Id); Concurrency.Check(old, e.Version);
        var changes = Audit.Diff(old, e);
        _store.Update(e);
        var saved = _store.Get<T>(e.Id); _audit.Updated(saved, changes);
        return saved;
    }
}
