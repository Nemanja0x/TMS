using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Stop: ne može dok se ne ispravi. Reason: može uz razlog koji ostaje zapisan. Warning: samo upozorenje.</summary>
public enum FindingLevel { Stop, Reason, Warning }
public record BlendFinding(FindingLevel Level, string Text, string? Advice = null);

/// <summary>Zajednički sitni poslovi svih delova mešanja: čitanje sa jasnom greškom, čuvanje sa tragom, podešavanja.</summary>
public class BlendKit
{
    public readonly ITmsStore Store; public readonly Journal Journal; public readonly Audit Audit; public readonly Directory Dir;
    public BlendKit(ITmsStore store, Journal journal, Audit audit, Directory dir) { Store = store; Journal = journal; Audit = audit; Dir = dir; }

    public static string N(decimal v) => v.ToString("#,0.#", CultureInfo.InvariantCulture);
    public T Need<T>(int id, string what) where T : Entity => Store.Find<T>(id) ?? throw TmsException.NotFound(what);
    public T Need<T>(int id, string what, int version) where T : Entity { var e = Need<T>(id, what); Concurrency.Check(e, version); return e; }
    public string Next<T>(string prefix) where T : Entity => $"{prefix}-{(Store.Set<T>().OrderByDescending(x => x.Id).Select(x => (int?)x.Id).FirstOrDefault() ?? 0) + 1:000000}";
    public T Save<T>(T e, string what) where T : Entity
    {
        if (e.Id == 0) { Store.Add(e); Audit.Created(e); Journal.Write(LogCategory.Operator, $"Mešanje, dodato: {what}."); return e; }
        var old = Need<T>(e.Id, "Zapis"); Concurrency.Check(old, e.Version);
        var changes = Audit.Diff(old, e); Store.Update(e); var saved = Need<T>(e.Id, "Zapis"); Audit.Updated(saved, changes);
        Journal.Write(LogCategory.Operator, $"Mešanje, izmenjeno: {what}.");
        return saved;
    }
    public void Delete<T>(int id) where T : Entity { var e = Need<T>(id, "Zapis"); Audit.Deleted(e); Store.Remove(e); Journal.Write(LogCategory.Operator, $"Mešanje, obrisan zapis #{id}."); }

    public BlendSettings Settings() => Store.Set<BlendSettings>().OrderBy(s => s.Id).FirstOrDefault() ?? new BlendSettings();
    public void Check(BlendSettings s)
    {
        if (s.LineShareTolerance is < 0 || s.AdditiveTolerancePercent is < 0) throw new TmsException("Dozvoljeno odstupanje ne može biti negativno.");
        if (Settings() is { Id: > 0 } old) Concurrency.Check(old, s.Version);
    }
    public BlendSettings Save(BlendSettings s)
    {
        Check(s); s.Id = Settings().Id; return Save(s, "podešavanja");
    }
    /// <summary>Kada terminal traži dva čoveka, onaj ko je napravio zapis ne može i da ga odobri.</summary>
    public void EnsureOther(string? author)
    {
        if (Settings().SeparateApprover && (Journal.Operator is null || string.Equals(author, Journal.Operator, StringComparison.OrdinalIgnoreCase))) throw new TmsException("Terminal traži da odobri neko drugi, a ne onaj ko je zapis napravio.", 403);
    }
    public GoodsProfile? Profile(int materialId) => Store.Set<GoodsProfile>().FirstOrDefault(p => p.MaterialId == materialId);
    public decimal Capacity(Tank tank) => Profile(tank.MaterialId)?.MaxFillPercent is { } fill ? Math.Floor(tank.CapacityL * fill / 100m) : tank.CapacityL;
    public decimal Booked(int tankId) => Store.Set<Sublot>().Where(s => s.TankId == tankId && !s.Closed).Sum(s => s.RemainingQuantity);
    public decimal Available(int tankId, int ownerId) => Store.Set<Sublot>().Where(s => s.TankId == tankId && s.OwnerId == ownerId && s.Active && !s.Closed).Sum(s => s.RemainingQuantity);

    /// <summary>Šta je na rezervoaru u toku: točenje, prepumpavanje ili pretovar.</summary>
    public bool Busy(int tankId, bool receiptOnly = false)
    {
        var open = Store.Set<MeterAuthorization>().Where(a => a.Open).ToList();
        return open.Any(a => a.TankId == tankId || !receiptOnly && a.TankIds.Contains(tankId))
            || Store.Set<TankTransfer>().Any(t => t.Status == TransferStatus.InProgress && (t.DestinationTankId == tankId || !receiptOnly && t.SourceTankId == tankId))
            || Store.Set<BulkMovement>().Any(m => m.Status == BulkStatus.InProgress && m.TankId == tankId && (!receiptOnly || m.Direction == TransactionDirection.Receipt));
    }
}

/// <summary>
/// Kada mešanje ili promena kvaliteta zaustavlja točenje iz rezervoara. Poziva ga QualityService, pa važi za ruku, vagon, brod i cevovod.
/// Čita samo skladište, da postojeće službe ne zavise od ove funkcije.
/// </summary>
public static class BlendGate
{
    public static string? Blocks(ITmsStore store, Tank tank)
    {
        if (store.Set<TankChangeover>().FirstOrDefault(c => c.TankId == tank.Id && c.Status == ChangeoverStatus.Open) is { } change) return $"Rezervoar {tank.Name}: promena robe {change.Number} nije završena.";
        foreach (var b in store.Set<BlendOrder>().Where(b => b.TankId == tank.Id && (b.Status == BlendStatus.InProgress || b.Status == BlendStatus.Mixing || b.Status == BlendStatus.AwaitingSample)).ToList())
        {
            if (b.Status != BlendStatus.AwaitingSample) return $"Rezervoar {tank.Name}: mešanje {b.Number} je u toku; točenje čeka uzorak.";
            if (Passed(store, tank, b.MixedUtc ?? b.CreatedUtc) is null) return $"Rezervoar {tank.Name}: mešavina {b.Number} čeka uzorak uzet posle mešanja.";
        }
        foreach (var c in store.Set<GoodsConversion>().Where(c => c.TargetTankId == tank.Id && c.Status == ConversionStatus.Booked && c.SampleRequired).OrderByDescending(c => c.Id).Take(1).ToList())
            if (c.DecidedUtc is { } at && Passed(store, tank, at) is null) return $"Rezervoar {tank.Name}: posle promene {c.Number} uzorak još nije pušten.";
        return null;
    }
    /// <summary>Uzorak ove robe uzet posle zadatog trenutka, koji je laboratorija pustila i posle koga nije bilo odbijenog.</summary>
    public static QualityTest? Passed(ITmsStore store, Tank tank, DateTime since)
        => store.Set<QualityTest>().Where(t => t.TankId == tank.Id && t.MaterialId == tank.MaterialId && t.SampledUtc >= since && t.Verdict != QualityVerdict.Pending).ToList()
            .OrderByDescending(t => t.SampledUtc).ThenByDescending(t => t.Id).FirstOrDefault() is { Verdict: QualityVerdict.Released } passed ? passed : null;
}

/// <summary>
/// Knjiženje robe koja prelazi u drugi rezervoar ili u drugu vrstu. Svaka skinuta količina je zaključen transfer: sa izvornog sublot-a silazi,
/// a na odredištu nastaje nov sublot istog vlasnika. Zato bilans, promet vlasnika i obračun rade bez posebnih pravila, a zbir ostaje isti.
/// </summary>
public class GoodsBooking
{
    private readonly BlendKit _kit; private readonly StockService _stock; private readonly ISimulationHooks _simulation; private readonly BalanceService _balances;
    public GoodsBooking(BlendKit kit, StockService stock, ISimulationHooks simulation, BalanceService balances) { _kit = kit; _stock = stock; _simulation = simulation; _balances = balances; }

    private int Post(Sublot lot, Tank from, Tank to, int fromMaterial, decimal quantity, string label)
    {
        var now = _kit.Journal.Now;
        var t = _kit.Store.Add(new TankTransfer
        {
            Number = $"T-{_kit.Store.Set<TankTransfer>().Count() + 1:000000}", Status = TransferStatus.Completed, OwnerId = lot.OwnerId, MaterialId = fromMaterial, OrderedQuantity = quantity, TransferredQuantity = quantity,
            SourceTankId = from.Id, SourceSublotId = lot.Id, DestinationTankId = to.Id, Manual = true, Note = label, CreatedUtc = now, StartedUtc = now, EndedUtc = now, Operator = _kit.Journal.Operator
        });
        t.CreatedSublotId = _stock.CreateSublot(to, quantity, $"{label} iz {from.Name} ({lot.Number})", null, lot.OwnerId, SublotKind.Transfer).Id;
        return t.Id;
    }

    /// <summary>Prelazak u drugi rezervoar. Pozivalac je već proverio da vlasnik ima toliko robe i da na odredištu ima mesta.</summary>
    public List<int> Move(Tank from, Tank to, int ownerId, decimal quantity, string label)
    {
        if (_kit.Available(from.Id, ownerId) < quantity) throw TmsException.Conflict("Vlasnik nema dovoljno robe u rezervoaru.");
        var ids = _stock.DrawOldest(from.Id, from.MaterialId, ownerId, quantity, null).Select(d => Post(_kit.Store.Get<Sublot>(d.SublotId), from, to, from.MaterialId, d.Quantity, label)).ToList();
        // U simulaciji nema pumpe koja bi robu stvarno prebacila; u radu ovo ne radi ništa.
        _simulation.PumpStarted(from.Id, to.Id, quantity, label);
        return ids;
    }

    /// <summary>Ceo sadržaj rezervoara menja vrstu robe, a ostaje gde jeste.</summary>
    public List<int> Convert(Tank tank, int toMaterial, string label)
    {
        var from = tank.MaterialId; var lots = _kit.Store.Set<Sublot>().Where(s => s.TankId == tank.Id && !s.Closed && s.RemainingQuantity > 0).OrderBy(s => s.Id).ToList();
        tank.MaterialId = toMaterial; var ids = new List<int>();
        foreach (var lot in lots) { var q = lot.RemainingQuantity; lot.RemainingQuantity = 0; ids.Add(Post(lot, tank, tank, from, q, label)); }
        return ids;
    }

    /// <summary>
    /// Poništava knjiženje: količina se vraća na iste sublot-ove sa kojih je skinuta. Moguće je samo dok se nova roba nije trošila.
    /// Nastali sublot ostaje u evidenciji sa nulom, da se njegov broj ne dodeli drugom.
    /// </summary>
    public void Undo(IReadOnlyCollection<int> transferIds)
    {
        var all = transferIds.Select(id => _kit.Store.Get<TankTransfer>(id)).ToList();
        foreach (var t in all)
        {
            var made = _kit.Store.Get<Sublot>(t.CreatedSublotId!.Value); var source = _kit.Store.Get<Sublot>(t.SourceSublotId);
            if (made.Closed || made.RemainingQuantity != made.ReceivedQuantity) throw TmsException.Conflict($"Sublot {made.Number} je već korišćen; knjiženje se ne može poništiti.");
            if (source.Closed) throw TmsException.Conflict($"Sublot {source.Number} je u međuvremenu zatvoren; knjiženje se ne može poništiti.");
            if (t.SourceTankId != t.DestinationTankId && _kit.Store.Get<Tank>(t.SourceTankId) is var home && home.MaterialId != source.MaterialId) throw TmsException.Conflict($"Rezervoar {home.Name} je u međuvremenu promenio robu; knjiženje se ne može poništiti.");
        }
        foreach (var t in all)
        {
            var made = _kit.Store.Get<Sublot>(t.CreatedSublotId!.Value); var source = _kit.Store.Get<Sublot>(t.SourceSublotId); var quantity = t.TransferredQuantity ?? 0;
            source.RemainingQuantity += quantity; made.RemainingQuantity = 0; made.ReceivedQuantity = 0; made.Closed = true; made.Active = false;
            t.Status = TransferStatus.Cancelled;
            _kit.Journal.Write(LogCategory.Stock, $"Poništen transfer {t.Number}: {quantity:0.#} L15 vraćeno na sublot {source.Number}.");
            if (t.SourceTankId != t.DestinationTankId) _simulation.PumpStarted(t.DestinationTankId, t.SourceTankId, quantity, $"{t.Number} nazad");
        }
        // Dan koji je već zaključen računa se ponovo, jer se promet tog dana promenio.
        if (all.Count > 0 && all.Min(t => t.EndedUtc) is { } first && first < _kit.Journal.Now.AddHours(-1)) _balances.Recalculate(first);
    }
}
