using System.Globalization;
using Tms.Domain;

namespace Tms.Application;

public record StatementCheck(decimal IssuedNet, decimal CurrentNet, bool Same);

/// <summary>
/// Naplata usluga vlasnicima robe. Obračun je za kalendarski mesec po satu terminala i izvodi se iz istih zapisa kao i zalihe:
/// dok nije izdat računa se iznova pri svakom gledanju, a izdat se čuva sa celim prilogom i više se ne menja.
/// </summary>
public class BillingService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly OwnershipService _ownership;
    private readonly OutboundService _outbound;
    private readonly ErpOutbox _erp;
    public BillingService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, OwnershipService ownership, OutboundService outbound, ErpOutbox erp)
    { _erp = erp; _outbound = outbound; _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; _ownership = ownership; }

    public static readonly IReadOnlyDictionary<ServiceKind, (string Name, string Unit)> Services = new Dictionary<ServiceKind, (string, string)>
    {
        [ServiceKind.Throughput] = ("Otprema robe", "m3"), [ServiceKind.Receipt] = ("Prijem robe u rezervoar", "m3"), [ServiceKind.Storage] = ("Skladištenje", "m3 × dan"), [ServiceKind.AdditiveDosing] = ("Aditiviranje", "m3"),
        [ServiceKind.AdditiveSupply] = ("Aditiv terminala", "L"), [ServiceKind.Waiting] = ("Zadržavanje vozila", "h"), [ServiceKind.BerthTime] = ("Zauzeće veza", "h"), [ServiceKind.OwnershipTransfer] = ("Prenos vlasništva", "prenos"), [ServiceKind.MonthlyFee] = ("Mesečna naknada", "mesec"),
        [ServiceKind.MinimumThroughput] = ("Razlika do ugovorenog prometa", "m3")
    };

    // ---------- Ugovori ----------
    public List<ServiceContract> Contracts() => _store.Set<ServiceContract>().OrderBy(c => c.Id).ToList();

    public ServiceContract Save(ServiceContract c)
    {
        Guard.Required(c.Number, "Broj ugovora");
        if (_store.Find<Company>(c.CustomerId) is null) throw new TmsException("Polje 'Vlasnik robe' je obavezno.");
        if (c.ValidFrom == default) throw new TmsException("Polje 'Važi od' je obavezno.");
        if (c.ValidTo < c.ValidFrom) throw new TmsException("Ugovor ističe pre nego što počne da važi.");
        if (c.TaxPercent is < 0 or > 100) throw new TmsException("Porez mora biti između 0 i 100 %.");
        if (c.Prices.Count == 0) throw new TmsException("Ugovor mora imati bar jednu cenu usluge.");
        foreach (var p in c.Prices)
        {
            if (p.Price < 0 || p.Allowance < 0 || p.Tiers.Any(t => t.Price < 0)) throw new TmsException("Cene i slobodne količine ne mogu biti negativne.");
            if (p.MaterialId is { } m) _store.Get<Material>(m);
            if (p.MaterialId is not null && p.Service is ServiceKind.Waiting or ServiceKind.OwnershipTransfer or ServiceKind.MonthlyFee) p.MaterialId = null;
            if (p.Service is ServiceKind.MonthlyFee or ServiceKind.MinimumThroughput) p.Tiers.Clear();
            p.Tiers = p.Tiers.OrderBy(t => t.From).ToList();
            if (p.Tiers.Any(t => t.From <= 0) || p.Tiers.GroupBy(t => t.From).Any(g => g.Count() > 1)) throw new TmsException("Pragovi količine moraju biti veći od nule i različiti.");
            if (p.Service == ServiceKind.MinimumThroughput && p.Allowance <= 0) throw new TmsException("Uz najmanji promet mora da stoji ugovorena količina u m3.");
        }
        if (c.Prices.GroupBy(p => (p.Service, p.MaterialId)).Any(g => g.Count() > 1)) throw new TmsException("Ista usluga za isti materijal je navedena više puta.");
        if (c.Active && _store.Set<ServiceContract>().Where(x => x.Id != c.Id && x.CustomerId == c.CustomerId && x.Active).ToList().FirstOrDefault(x => x.ValidFrom <= (c.ValidTo ?? DateOnly.MaxValue) && c.ValidFrom <= (x.ValidTo ?? DateOnly.MaxValue)) is { } other)
            throw TmsException.Conflict($"Ugovor {other.Number} važi za istog vlasnika u istom periodu.");
        if (c.Id == 0) { _store.Add(c); _audit.Created(c); return c; }
        var old = _store.Get<ServiceContract>(c.Id); Concurrency.Check(old, c.Version);
        if (old.CustomerId != c.CustomerId && _store.Set<ServiceStatement>().Any(s => s.ContractId == c.Id)) throw TmsException.Conflict("Po ovom ugovoru su izdati obračuni, pa se vlasnik robe ne može menjati.");
        var changes = Audit.Diff(old, c);
        _store.Update(c);
        var saved = _store.Get<ServiceContract>(c.Id); _audit.Updated(saved, changes);
        return saved;
    }
    public void Delete(int id)
    {
        var c = _store.Get<ServiceContract>(id);
        if (_store.Set<ServiceStatement>().Any(s => s.ContractId == id)) throw TmsException.Conflict("Po ovom ugovoru su izdati obračuni; umesto brisanja mu postavite kraj važenja.");
        _audit.Deleted(c); _store.Remove(c);
    }

    // ---------- Obračun ----------
    /// <summary>Obračun za mesec, izračunat iz trenutnih zapisa; ništa se ne čuva. Za tekući mesec obuhvata ono što je do sada urađeno.</summary>
    public ServiceStatement Preview(int contractId, int year, int month)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12) throw new TmsException("Mesec obračuna nije ispravan.");
        var contract = _store.Get<ServiceContract>(contractId);
        var first = new DateOnly(year, month, 1); var last = first.AddMonths(1).AddDays(-1); var days = last.Day;
        var from = contract.ValidFrom > first ? contract.ValidFrom : first; var to = contract.ValidTo is { } end && end < last ? end : last;
        if (to < from) throw TmsException.Conflict("Ugovor u tom mesecu ne važi.");
        DateTime Start(DateOnly d) => _terminal.ToUtc(d.ToDateTime(TimeOnly.MinValue));
        DateTime fromUtc = Start(from), toUtc = Start(to.AddDays(1)), now = _journal.Now; var part = (decimal)(to.DayNumber - from.DayNumber + 1) / days;
        var customer = contract.CustomerId; var materials = _store.Set<Material>().ToDictionary(m => m.Id);
        bool Fuel(int? id) => id is { } i && materials.GetValueOrDefault(i)?.Group is not (MaterialGroup.Additive or MaterialGroup.Marker);
        var since = _ownership.MovementsSince(fromUtc); var mine = since.Where(m => m.OwnerId == customer).ToList(); var inside = since.Where(m => m.AtUtc < toUtc).ToList();

        // Šta je urađeno, po usluzi i materijalu; svaka stavka ostaje u prilogu.
        var work = new List<StatementDetail>();
        void Add(ServiceKind service, DateTime at, int? material, string reference, decimal quantity) { if (quantity != 0) work.Add(new StatementDetail { Service = service, AtUtc = at, MaterialId = material, Reference = reference, Quantity = Math.Round(quantity, 3, MidpointRounding.AwayFromZero) }); }
        foreach (var g in inside.Where(m => m.OwnerId == customer && Fuel(m.MaterialId) && m.Kind is StockMovementKind.Dispatch or StockMovementKind.Receipt).GroupBy(m => (m.Kind, m.AtUtc, m.Reference, m.MaterialId)))
            if (g.First().OwnerId == customer) Add(g.Key.Kind == StockMovementKind.Dispatch ? ServiceKind.Throughput : ServiceKind.Receipt, g.Key.AtUtc, g.Key.MaterialId, g.Key.Reference, Math.Abs(g.Sum(m => m.Quantity)) / 1000m);
        foreach (var t in inside.Where(m => m.Kind == StockMovementKind.OwnershipOut && m.OwnerId == customer).GroupBy(m => (m.AtUtc, m.Reference, m.MaterialId))) Add(ServiceKind.OwnershipTransfer, t.Key.AtUtc, null, t.Key.Reference, 1);

        // Aditiviranje: koliko je goriva ovog vlasnika dobilo aditiv, i koliko je aditiva pri tome potrošeno tuđeg (sopstveni aditiv se ne naplaćuje).
        foreach (var tx in inside.Where(m => m.Kind == StockMovementKind.Dispatch && m.TransactionId is not null).GroupBy(m => m.TransactionId))
        {
            var ours = tx.Where(m => (m.ForOwnerId ?? m.OwnerId) == customer).ToList(); var fuel = -ours.Where(m => Fuel(m.MaterialId)).Sum(m => m.Quantity) / 1000m;
            foreach (var a in ours.Where(m => !Fuel(m.MaterialId)).GroupBy(m => m.MaterialId))
            {
                Add(ServiceKind.AdditiveDosing, a.First().AtUtc, a.Key, a.First().Reference, fuel);
                Add(ServiceKind.AdditiveSupply, a.First().AtUtc, a.Key, a.First().Reference, -a.Where(m => m.OwnerId != customer).Sum(m => m.Quantity));
            }
        }

        // Skladištenje: stanje na kraju svakog završenog dana, unazad od sadašnjeg stanja.
        var stock = _store.Set<Sublot>().Where(s => s.OwnerId == customer && s.RemainingQuantity != 0).ToList().GroupBy(s => s.MaterialId).ToDictionary(g => g.Key, g => g.Sum(s => s.RemainingQuantity));
        foreach (var material in stock.Keys.Union(mine.Select(m => m.MaterialId)).Where(m => Fuel(m) || contract.Prices.Any(p => p.Service == ServiceKind.Storage && p.MaterialId == m)).OrderBy(m => m))
        {
            var moves = mine.Where(m => m.MaterialId == material).ToList();
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                var close = Start(day.AddDays(1));
                if (close > now) break;
                Add(ServiceKind.Storage, close.AddSeconds(-1), material, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Math.Max(0, stock.GetValueOrDefault(material) - moves.Where(m => m.AtUtc >= close).Sum(m => m.Quantity)) / 1000m);
            }
        }

        // Zadržavanje: od poziva do kraja poslednjeg točenja. Plaća ga onaj čije je robe u vozilu najviše.
        if (contract.Prices.FirstOrDefault(p => p.Service == ServiceKind.Waiting) is { } waiting)
            foreach (var truck in inside.Where(m => m.Kind == StockMovementKind.Dispatch && m.ShipmentId is not null && Fuel(m.MaterialId)).GroupBy(m => m.ShipmentId!.Value).ToList())
            {
                // Vozilo pripada periodu u kom je završilo utovar, da se isti utovar ne bi naplatio dvaput.
                var all = since.Where(m => m.ShipmentId == truck.Key && m.Kind == StockMovementKind.Dispatch && Fuel(m.MaterialId)).ToList(); var ended = all.Max(m => m.AtUtc);
                if (ended >= toUtc || all.GroupBy(m => m.OwnerId).OrderBy(g => g.Sum(m => m.Quantity)).ThenBy(g => g.Key).First().Key != customer) continue;
                if (_store.Set<QueueEntry>().Where(e => e.ShipmentId == truck.Key && e.CalledUtc != null && e.CalledUtc <= ended).OrderBy(e => e.Id).FirstOrDefault()?.CalledUtc is not { } called) continue;
                Add(ServiceKind.Waiting, ended, null, all[0].Reference, Math.Max(0, Math.Round((decimal)(ended - called).TotalHours, 2) - waiting.Allowance));
            }

        // Vez: od vezivanja do isplovljenja, po satu preko slobodnog vremena. Plaća ga onaj čijeg je tereta na brodu najviše.
        if (contract.Prices.FirstOrDefault(p => p.Service == ServiceKind.BerthTime) is { } berth)
            foreach (var call in _store.Set<VesselCall>().Where(c => c.DepartedUtc >= fromUtc && c.DepartedUtc < toUtc && c.BerthedUtc != null).OrderBy(c => c.Id).ToList())
                if (call.Cargo.GroupBy(x => x.OwnerId).OrderByDescending(g => g.Sum(x => x.NominatedL15)).ThenBy(g => g.Key).First().Key == customer)
                    Add(ServiceKind.BerthTime, call.DepartedUtc!.Value, null, call.Number, Math.Max(0, Math.Round((decimal)(call.DepartedUtc.Value - call.BerthedUtc!.Value).TotalHours, 2) - berth.Allowance));

        var s = new ServiceStatement { ContractId = contract.Id, ContractNumber = contract.Number, CustomerId = customer, PeriodFrom = from, PeriodTo = to, Currency = _terminal.Current().Currency, TaxPercent = contract.TaxPercent };
        void Line(ServicePrice p, int? material, decimal quantity, decimal price, decimal? tier) => s.Lines.Add(new StatementLine { Service = p.Service, MaterialId = material, Quantity = quantity, Price = price, TierFrom = tier, Amount = Math.Round(quantity * price, 2, MidpointRounding.AwayFromZero) });
        foreach (var p in contract.Prices.OrderBy(p => p.Service).ThenBy(p => p.MaterialId))
        {
            if (p.Service == ServiceKind.MonthlyFee) { Line(p, null, Math.Round(part, 3), p.Price, null); continue; }
            if (p.Service == ServiceKind.MinimumThroughput)
            {
                var moved = work.Where(w => w.Service == ServiceKind.Throughput && (p.MaterialId is null || w.MaterialId == p.MaterialId)).Sum(w => w.Quantity); var missing = Math.Round(p.Allowance * part, 3) - moved;
                if (missing > 0) Line(p, p.MaterialId, missing, p.Price, null);
                continue;
            }
            // Cena za određeni materijal ima prednost nad opštom cenom iste usluge.
            var priced = work.Where(w => w.Service == p.Service && (p.MaterialId is null ? !contract.Prices.Any(x => x.Service == p.Service && x.MaterialId is { } own && own == w.MaterialId) : w.MaterialId == p.MaterialId)).ToList();
            s.Details.AddRange(priced);
            if (priced.Count == 0) continue;
            if (p.Tiers.Count == 0) { foreach (var g in priced.GroupBy(w => w.MaterialId).OrderBy(g => g.Key)) Line(p, g.Key, g.Sum(w => w.Quantity), p.Price, null); continue; }
            // Više cena po količini: pragovi važe za zbir svih materijala na koje se cena odnosi.
            var total = priced.Sum(w => w.Quantity); var steps = p.Tiers.Prepend(new PriceTier { From = 0, Price = p.Price }).ToList();
            for (var i = 0; i < steps.Count && steps[i].From < total; i++)
                Line(p, p.MaterialId, Math.Min(total, i + 1 < steps.Count ? steps[i + 1].From : total) - steps[i].From, steps[i].Price, steps[i].From);
        }
        s.Details = s.Details.OrderBy(d => d.Service).ThenBy(d => d.AtUtc).ToList();
        s.Net = s.Lines.Sum(l => l.Amount); s.Tax = Math.Round(s.Net * s.TaxPercent / 100m, 2, MidpointRounding.AwayFromZero); s.Total = s.Net + s.Tax;
        return s;
    }

    /// <summary>Izdaje obračun za završen mesec. Dok ima neraspoređene ili neobračunate robe iz tog meseca, obračun bi bio nepotpun, pa se odbija.</summary>
    public ServiceStatement Issue(int contractId, int year, int month)
    {
        var s = Preview(contractId, year, month); var now = _journal.Now;
        DateTime from = _terminal.ToUtc(s.PeriodFrom.ToDateTime(TimeOnly.MinValue)), to = _terminal.ToUtc(s.PeriodTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (to > now) throw TmsException.Conflict("Obračun se izdaje kada se period završi.");
        if (_store.Set<ServiceStatement>().Where(x => x.CustomerId == s.CustomerId && x.Status == StatementStatus.Issued).ToList().FirstOrDefault(x => x.PeriodFrom <= s.PeriodTo && s.PeriodFrom <= x.PeriodTo) is { } issued)
            throw TmsException.Conflict($"Za ovaj period je već izdat obračun {issued.Number}.");
        var open = _store.Set<Transaction>().Where(t => t.PendingAssignment && !t.Reversed && t.EndedUtc >= from && t.EndedUtc < to).ToList();
        if (open.Any(t => t.Unassigned.Any(u => u.ForOwnerId is null || u.ForOwnerId == s.CustomerId))) throw TmsException.Conflict("U ovom periodu ima utovara kojima nije dodeljen sublot; prvo ih rasporedite u zalihama.");
        var loaded = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= from && t.EndedUtc < to).ToList().Select(t => t.ShipmentId).ToHashSet();
        if (_store.Set<Shipment>().Where(x => x.Type == ShipmentType.RailLoading && x.Status != ShipmentStatus.Processed && x.Status != ShipmentStatus.Cancelled).ToList().FirstOrDefault(x => loaded.Contains(x.Id)) is { } rail)
            throw TmsException.Conflict($"Kompozicija {rail.Number} iz ovog perioda još nije obračunata po vagi.");
        if (s.Lines.Count == 0) throw TmsException.Conflict("U ovom periodu nema usluga za naplatu.");
        s.Number = $"OB-{(_store.Set<ServiceStatement>().OrderByDescending(x => x.Id).Select(x => (int?)x.Id).FirstOrDefault() ?? 0) + 1:000000}"; s.IssuedUtc = now; s.IssuedBy = _journal.Operator;
        _store.Add(s); _audit.Created(Brief(s));
        _journal.Write(LogCategory.Operator, $"Izdat obračun {s.Number} za {_dir.Name<Company>(s.CustomerId)}: {s.Net.ToString("#,0.00", CultureInfo.InvariantCulture)} {s.Currency} bez poreza.");
        Announce(NotificationKind.StatementIssued, s);
        return s;
    }
    /// <summary>Za istoriju izmena: bez priloga, koji ume da ima hiljade stavki i ionako stoji uz obračun.</summary>
    private static ServiceStatement Brief(ServiceStatement s) { var copy = Audit.Copy(s); copy.Details = new(); return copy; }

    public ServiceStatement Cancel(int id, string? reason)
    {
        Guard.Required(reason, "Razlog");
        var s = _store.Get<ServiceStatement>(id);
        if (s.Status == StatementStatus.Cancelled) throw TmsException.Conflict("Obračun je već poništen.");
        var before = Brief(s);
        s.Status = StatementStatus.Cancelled; s.CancelledUtc = _journal.Now; s.CancelledBy = _journal.Operator; s.CancelReason = reason!.Trim();
        _audit.Updated(before, Brief(s));
        _journal.Write(LogCategory.Operator, $"Poništen obračun {s.Number}. Razlog: {s.CancelReason}");
        Announce(NotificationKind.StatementCancelled, s);
        return s;
    }
    /// <summary>Obračun ide u ERP, gde se pravi faktura, i onima koji su tražili obaveštenje.</summary>
    private void Announce(NotificationKind kind, ServiceStatement s) { _erp.PostAsync(kind.ToString(), null, _outbound.StatementData(s)); _outbound.Statement(kind, s); }
    public List<ServiceStatement> Statements(int? customerId = null) => _store.Set<ServiceStatement>().Where(s => customerId == null || s.CustomerId == customerId).OrderByDescending(s => s.Id).Take(500).ToList();

    /// <summary>Da li bi isti obračun danas bio isti: otkriva zapise koji su ispravljani posle izdavanja.</summary>
    public StatementCheck Recheck(int id)
    {
        var s = _store.Get<ServiceStatement>(id); var current = Preview(s.ContractId, s.PeriodFrom.Year, s.PeriodFrom.Month);
        return new StatementCheck(s.Net, current.Net, s.Net == current.Net);
    }

    /// <summary>Obračun sa prilogom kao Excel fajl.</summary>
    public byte[] Export(ServiceStatement s, Func<string, string> tr)
    {
        string Name(ServiceKind k) => tr(Services[k].Name); object? Material(int? id) => id is null ? null : _dir.Name<Material>(id);
        var rows = new List<IReadOnlyList<object?>>();
        foreach (var l in s.Lines) rows.Add(new object?[] { Name(l.Service), Material(l.MaterialId), null, l.TierFrom is > 0 ? tr("iznad") + " " + l.TierFrom.Value.ToString("0.###", CultureInfo.InvariantCulture) : null, l.Quantity, tr(Services[l.Service].Unit), l.Price, l.Amount });
        rows.Add(new object?[] { tr("Ukupno bez poreza"), null, null, null, null, s.Currency, null, s.Net }); rows.Add(new object?[] { tr("Porez") + " " + s.TaxPercent.ToString("0.##", CultureInfo.InvariantCulture) + " %", null, null, null, null, s.Currency, null, s.Tax }); rows.Add(new object?[] { tr("Za naplatu"), null, null, null, null, s.Currency, null, s.Total });
        rows.Add(new object?[] { null, null, null, null, null, null, null, null }); rows.Add(new object?[] { tr("Prilog: pojedinačne stavke"), null, null, null, null, null, null, null });
        foreach (var d in s.Details) rows.Add(new object?[] { Name(d.Service), Material(d.MaterialId), _terminal.ToLocal(d.AtUtc), d.Reference, d.Quantity, tr(Services[d.Service].Unit), null, null });
        return Spreadsheet.Write(s.Number.Length > 0 ? s.Number : tr("Obračun"), new[] { "Usluga", "Materijal", "Vreme", "Oznaka", "Količina", "Jedinica", "Cena", "Iznos" }.Select(tr).ToList(), rows);
    }
}
