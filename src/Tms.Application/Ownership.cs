using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum StockMovementKind { Opening, Receipt, Return, Dispatch, TransferIn, TransferOut, OwnershipIn, OwnershipOut, Gain, Loss, Closing }
/// <param name="Quantity">Sa predznakom: plus je ulaz u zalihu vlasnika, minus izlaz.</param>
/// <param name="ForOwnerId">Kod otpreme: vlasnik goriva za koje je količina skinuta (kod aditiva ne mora biti vlasnik aditiva).</param>
public record StockMovement(DateTime AtUtc, int OwnerId, int MaterialId, int TankId, StockMovementKind Kind, decimal Quantity, string Reference, int? ShipmentId, int? ForOwnerId = null, int? TransactionId = null);
/// <summary>Promet vlasnika po materijalu u periodu. Početno stanje sa svim promenama daje završno.</summary>
public record OwnerBalance(int OwnerId, string Owner, int MaterialId, string Material, decimal Opening, decimal Receipts, decimal Returns, decimal Dispatches, decimal Ownership, decimal Adjustments, decimal Closing);
public record OwnerTankStock(int OwnerId, string Owner, int TankId, string Tank, int MaterialId, string Material, decimal Quantity, decimal SharePercent, bool Commingled);
public record OwnerStock(int OwnerId, string Owner, int MaterialId, string Material, decimal Quantity, decimal Reserved, decimal Available);
public record OwnershipTransferInput(int FromOwnerId, int ToOwnerId, int TankId, decimal Quantity, string? Reference, string? Note);
public record DifferenceShare(int OwnerId, string Owner, decimal Stock, decimal Quantity);

/// <summary>
/// Roba više vlasnika na jednom terminalu: čije je šta, koliko je slobodno, prenos vlasništva i promet po vlasniku.
/// Promet se ne vodi posebno, nego se izvodi iz istih zapisa iz kojih se vode zalihe, pa se sa njima uvek slaže.
/// </summary>
public class OwnershipService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly StockService _stock;
    public OwnershipService(ITmsStore store, Journal journal, Audit audit, Directory dir, StockService stock) { _store = store; _journal = journal; _audit = audit; _dir = dir; _stock = stock; }

    private static string L(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);
    private static decimal Open(Segment x) => x.Status == SegmentStatus.Done ? 0 : Math.Max(0, x.OrderedQuantity - x.LoadedQuantity);
    private static bool Goods(ProductComponent c) => !c.IsAdditive;

    // ---------- Stanje ----------
    /// <summary>Stanje po rezervoaru i vlasniku, sa udelom vlasnika u rezervoaru.</summary>
    public List<OwnerTankStock> ByTank(int? ownerId = null)
    {
        var tanks = _store.Set<Tank>().ToDictionary(t => t.Id);
        return _store.Set<Sublot>().Where(s => !s.Closed && s.RemainingQuantity > 0).ToList().GroupBy(s => s.TankId).SelectMany(g =>
        {
            var total = g.Sum(s => s.RemainingQuantity); var tank = tanks.GetValueOrDefault(g.Key);
            return g.GroupBy(s => (s.OwnerId, s.MaterialId)).Where(o => ownerId is null || o.Key.OwnerId == ownerId).Select(o => new OwnerTankStock(o.Key.OwnerId, _dir.Name<Company>(o.Key.OwnerId), g.Key, tank?.Name ?? "-", o.Key.MaterialId,
                _dir.Name<Material>(o.Key.MaterialId), o.Sum(s => s.RemainingQuantity), Math.Round(o.Sum(s => s.RemainingQuantity) / total * 100m, 1), tank?.Commingled ?? false));
        }).OrderBy(x => x.Owner).ThenBy(x => x.Material).ThenBy(x => x.TankId).ToList();
    }

    /// <summary>Stanje po vlasniku i materijalu, umanjeno za ono što čeka utovar.</summary>
    public List<OwnerStock> Overview(int? ownerId = null)
    {
        var reserved = Reserved(null);
        return ByTank(ownerId).GroupBy(x => (x.OwnerId, x.Owner, x.MaterialId, x.Material)).Select(g =>
        {
            var quantity = g.Sum(x => x.Quantity); var r = reserved.GetValueOrDefault((g.Key.OwnerId, g.Key.MaterialId));
            return new OwnerStock(g.Key.OwnerId, g.Key.Owner, g.Key.MaterialId, g.Key.Material, quantity, r, quantity - r);
        }).ToList();
    }

    /// <summary>
    /// Količine koje su obećane nalozima u redu ili u toku, po vlasniku i materijalu. Kod železnice se zaliha skida tek pri obračunu po vagi,
    /// pa se do tada računa i ono što je već u vagonima.
    /// </summary>
    private Dictionary<(int Owner, int Material), decimal> Reserved(int? exceptShipment)
    {
        var queued = _store.Set<QueueEntry>().Where(e => e.Status != QueueStatus.Completed && e.Status != QueueStatus.Removed && e.Status != QueueStatus.TimedOut).Select(e => e.ShipmentId).ToHashSet();
        var products = _store.Set<Product>().ToDictionary(p => p.Id);
        var result = new Dictionary<(int, int), decimal>();
        foreach (var s in _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading) && s.Status != ShipmentStatus.Cancelled && s.Status != ShipmentStatus.Processed).ToList())
        {
            var rail = s.Type == ShipmentType.RailLoading;
            if (s.Id == exceptShipment || !(queued.Contains(s.Id) || s.Status == ShipmentStatus.InProgress || rail && s.Status is ShipmentStatus.PartiallyLoaded or ShipmentStatus.Loaded)) continue;
            foreach (var x in s.Originals())
            {
                if (!products.TryGetValue(x.ProductId ?? 0, out var product)) continue;
                var quantity = Open(x) + (rail ? x.LoadedQuantity : 0);
                var owner = _store.Find<Order>(x.OrderId)?.StockOwnerId ?? product.OwnerId;
                foreach (var c in product.Components.Where(Goods)) result[(owner, c.MaterialId)] = result.GetValueOrDefault((owner, c.MaterialId)) + quantity * c.Percent / 100m;
            }
        }
        return result;
    }

    // ---------- Provere pre utovara ----------
    /// <summary>Da li vlasnik čija se roba izdaje ima dovoljno na terminalu. Važi samo za porudžbine na kojima je vlasnik naveden.</summary>
    public List<LiftingFinding> Check(Shipment s)
    {
        var wanted = new Dictionary<(int Owner, int Material), decimal>();
        foreach (var x in s.Originals())
            if (_store.Find<Order>(x.OrderId)?.StockOwnerId is { } owner && _store.Find<Product>(x.ProductId) is { } product)
                foreach (var c in product.Components.Where(Goods)) wanted[(owner, c.MaterialId)] = wanted.GetValueOrDefault((owner, c.MaterialId)) + Open(x) * c.Percent / 100m;
        if (wanted.Values.All(v => v <= 0)) return new();
        var reserved = Reserved(s.Id); var findings = new List<LiftingFinding>();
        foreach (var ((owner, material), quantity) in wanted.Where(w => w.Value > 0))
        {
            var available = _store.Set<Sublot>().Where(l => l.OwnerId == owner && l.MaterialId == material && l.Active && !l.Closed).Sum(l => l.RemainingQuantity) - reserved.GetValueOrDefault((owner, material));
            if (quantity <= available) continue;
            findings.Add(new LiftingFinding($"STOCK:{owner}:{material}", true, $"Zaliha vlasnika {_dir.Name<Company>(owner)} ({_dir.Name<Material>(material)}): slobodno je {L(Math.Max(0, available))} L, a nalog traži {L(quantity)} L.",
                $"Smanjite nalog za {L(quantity - available)} L, sačekajte prijem ili prenesite vlasništvo sa drugog vlasnika.", quantity - available));
        }
        return findings;
    }

    /// <summary>Pred samo točenje: u rezervoaru iz kog ruka toči mora biti dovoljno robe vlasnika sa naloga. Odobren izuzetak ovo preskače.</summary>
    public void EnsureInTank(Shipment s, Segment seg, Tank tank, ProductComponent component)
    {
        if (component.IsAdditive) return;
        var wanted = Originals(s, seg).Select(x => (Owner: _store.Find<Order>(x.OrderId)?.StockOwnerId, Quantity: Open(x) * component.Percent / 100m)).Where(x => x.Owner is not null && x.Quantity > 0).GroupBy(x => x.Owner!.Value).ToList();
        if (wanted.Count == 0 || _store.Set<LiftingWaiver>().Where(w => w.ShipmentId == s.Id).ToList().Any(w => w.Covered.Any(c => c.StartsWith("STOCK:", StringComparison.Ordinal)))) return;
        var running = _store.Set<MeterAuthorization>().Where(a => a.Open && a.Direction == TransactionDirection.Dispatch).ToList().Where(a => a.TankIds.Contains(tank.Id)).ToList();
        foreach (var g in wanted)
        {
            var promised = running.Sum(a =>
            {
                var other = _store.Get<Shipment>(a.ShipmentId); var active = other.Segments.First(x => x.Number == a.SegmentNumber);
                return Originals(other, active).Where(x => _store.Find<Order>(x.OrderId)?.StockOwnerId == g.Key).Sum(Open) * component.Percent / 100m;
            });
            var available = _store.Set<Sublot>().Where(l => l.TankId == tank.Id && l.OwnerId == g.Key && l.MaterialId == component.MaterialId && l.Active && !l.Closed).Sum(l => l.RemainingQuantity) - promised;
            var quantity = g.Sum(x => x.Quantity);
            if (quantity > available) throw TmsException.Conflict($"U rezervoaru {tank.Name} vlasnik {_dir.Name<Company>(g.Key)} ima slobodno {L(Math.Max(0, available))} L, a utovar traži {L(quantity)} L. Dodelite ruci drugi rezervoar ili prenesite vlasništvo.");
        }
    }
    private static IEnumerable<Segment> Originals(Shipment s, Segment seg) => seg.IsControl ? s.Segments.Where(x => x.ControlNumber == seg.Number) : new[] { seg };

    // ---------- Prenos vlasništva i raspodela razlike ----------
    public List<OwnershipTransfer> Transfers(int? ownerId = null) => _store.Set<OwnershipTransfer>().Where(t => ownerId == null || t.FromOwnerId == ownerId || t.ToOwnerId == ownerId).OrderByDescending(t => t.Id).Take(200).ToList();

    public OwnershipTransfer Transfer(OwnershipTransferInput r)
    {
        var tank = _store.Find<Tank>(r.TankId) ?? throw new TmsException("Polje 'Rezervoar' je obavezno.");
        if (_store.Find<Company>(r.FromOwnerId) is not { } from) throw new TmsException("Polje 'Predaje' je obavezno.");
        if (_store.Find<Company>(r.ToOwnerId) is not { } to) throw new TmsException("Polje 'Prima' je obavezno.");
        if (from.Id == to.Id) throw new TmsException("Roba se prenosi na drugog vlasnika; izaberite dve kompanije.");
        Guard.Positive(r.Quantity, "Količina");
        if (_stock.Refuses(tank, to.Id) is { } refusal) throw TmsException.Conflict(refusal);
        var available = _store.Set<Sublot>().Where(s => s.TankId == tank.Id && s.OwnerId == from.Id && s.MaterialId == tank.MaterialId && s.Active && !s.Closed).Sum(s => s.RemainingQuantity);
        var reserved = Reserved(null).GetValueOrDefault((from.Id, tank.MaterialId)); var everywhere = _store.Set<Sublot>().Where(s => s.OwnerId == from.Id && s.MaterialId == tank.MaterialId && s.Active && !s.Closed).Sum(s => s.RemainingQuantity);
        available = Math.Max(0, Math.Min(available, everywhere - reserved));
        if (r.Quantity > available) throw TmsException.Conflict($"Vlasnik {from.Name} u rezervoaru {tank.Name} ima slobodno {L(available)} L.");
        var t = _store.Add(new OwnershipTransfer { Number = $"PV-{(_store.Set<OwnershipTransfer>().OrderByDescending(x => x.Id).Select(x => (int?)x.Id).FirstOrDefault() ?? 0) + 1:000000}", FromOwnerId = from.Id, ToOwnerId = to.Id, TankId = tank.Id, MaterialId = tank.MaterialId,
            Quantity = r.Quantity, AtUtc = _journal.Now, Reference = r.Reference, Note = r.Note, Operator = _journal.Operator, Draws = _stock.DrawOldest(tank.Id, tank.MaterialId, from.Id, r.Quantity, from.Id) });
        t.CreatedSublotId = _stock.CreateSublot(tank, r.Quantity, $"Prenos vlasništva {t.Number}", null, to.Id, SublotKind.Ownership).Id;
        _audit.Created(t);
        _journal.Write(LogCategory.Stock, $"Prenos vlasništva {t.Number}: {L(r.Quantity)} L u rezervoaru {tank.Name}, {from.Name} -> {to.Name}.");
        return t;
    }

    /// <summary>Kako bi se razlika u rezervoaru podelila na vlasnike: srazmerno stanju, a ostatak zaokruživanja ide najvećem.</summary>
    public List<DifferenceShare> Shares(int tankId, decimal quantity)
    {
        _store.Get<Tank>(tankId);
        var stock = _store.Set<Sublot>().Where(s => s.TankId == tankId && !s.Closed && s.Active && s.RemainingQuantity > 0).ToList().GroupBy(s => s.OwnerId).Select(g => (Owner: g.Key, Stock: g.Sum(s => s.RemainingQuantity))).OrderByDescending(x => x.Stock).ThenBy(x => x.Owner).ToList();
        var total = stock.Sum(x => x.Stock);
        if (total <= 0) throw TmsException.Conflict("U rezervoaru nema robe na koju bi se razlika podelila.");
        if (-quantity > total) throw TmsException.Conflict("Manjak je veći od knjiženog stanja rezervoara.");
        var shares = stock.Select(x => new DifferenceShare(x.Owner, _dir.Name<Company>(x.Owner), x.Stock, Math.Round(quantity * x.Stock / total, 1))).ToList();
        shares[0] = shares[0] with { Quantity = quantity - shares.Skip(1).Sum(x => x.Quantity) };
        return shares;
    }

    /// <summary>Knjiži razliku rezervoara (višak je pozitivan, manjak negativan) na sve vlasnike srazmerno njihovom stanju.</summary>
    public List<StockAdjustment> ShareDifference(int tankId, decimal quantity, string? note)
    {
        if (quantity == 0) throw new TmsException("Razlika ne može biti nula.");
        var tank = _store.Get<Tank>(tankId); var result = new List<StockAdjustment>();
        foreach (var share in Shares(tankId, quantity).Where(x => x.Quantity != 0))
        {
            if (share.Quantity > 0) { result.Add(_stock.ReconcileGain(tankId, share.Quantity, note, share.OwnerId)); continue; }
            foreach (var d in _stock.DrawOldest(tankId, tank.MaterialId, share.OwnerId, -share.Quantity, null))
                result.Add(_store.Add(new StockAdjustment { Kind = AdjustmentKind.ReconciliationLoss, AtUtc = _journal.Now, TankId = tankId, MaterialId = tank.MaterialId, SublotId = d.SublotId, PartnerId = share.OwnerId, Quantity = d.Quantity, Note = note, Operator = _journal.Operator }));
        }
        _journal.Write(LogCategory.Stock, $"Razlika {L(quantity)} L u rezervoaru {tank.Name} podeljena na vlasnike srazmerno stanju.");
        return result;
    }

    // ---------- Promet ----------
    /// <summary>Sve promene stanja od zadatog trenutka do sada, hronološki.</summary>
    public List<StockMovement> MovementsSince(DateTime fromUtc, int? ownerId = null)
    {
        var list = new List<StockMovement>(); var sublots = new Dictionary<int, Sublot?>();
        Sublot? Lot(int? id) { if (id is null) return null; if (!sublots.TryGetValue(id.Value, out var s)) sublots[id.Value] = s = _store.Find<Sublot>(id); return s; }
        void Out(DateTime at, int? sublotId, int tankId, StockMovementKind kind, decimal quantity, string reference, int? shipmentId = null, int? forOwner = null, int? tx = null)
        {
            if (quantity != 0 && Lot(sublotId) is { } s) list.Add(new StockMovement(at, s.OwnerId, s.MaterialId, tankId, kind, -quantity, reference, shipmentId, forOwner, tx));
        }
        foreach (var s in _store.Set<Sublot>().Where(s => s.CreatedUtc >= fromUtc).ToList())
        {
            sublots[s.Id] = s;
            list.Add(new StockMovement(s.CreatedUtc, s.OwnerId, s.MaterialId, s.TankId, s.Kind switch { SublotKind.Receipt => StockMovementKind.Receipt, SublotKind.Return => StockMovementKind.Return, SublotKind.Transfer => StockMovementKind.TransferIn,
                SublotKind.Ownership => StockMovementKind.OwnershipIn, SublotKind.Gain => StockMovementKind.Gain, _ => StockMovementKind.Opening }, s.ReceivedQuantity, _store.Find<Shipment>(s.ShipmentId)?.Number ?? s.Reference ?? s.Number, s.ShipmentId));
        }
        // I transakcija poništena povraćajem ostaje u prometu: njena roba se vratila kao nov sublot, a ne u stari. Obično poništavanje prazni spisak skinutih količina.
        foreach (var t in _store.Set<Transaction>().Where(t => t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= fromUtc).ToList())
            foreach (var d in t.Draws) Out(t.EndedUtc, d.SublotId, d.TankId, StockMovementKind.Dispatch, d.Quantity, _store.Find<Shipment>(t.ShipmentId)?.Number ?? t.Reference, t.ShipmentId == 0 ? null : t.ShipmentId, d.ForOwnerId, t.Id);
        foreach (var a in _store.Set<StockAdjustment>().Where(a => a.AtUtc >= fromUtc && a.Kind != AdjustmentKind.ReconciliationGain).ToList())
            Out(a.AtUtc, a.SublotId, a.TankId, a.Kind == AdjustmentKind.SublotClosing ? StockMovementKind.Closing : StockMovementKind.Loss, a.Quantity, Lot(a.SublotId)?.Number ?? "-");
        foreach (var t in _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.Completed && t.EndedUtc >= fromUtc).ToList())
            Out(t.EndedUtc!.Value, t.SourceSublotId, t.SourceTankId, StockMovementKind.TransferOut, t.TransferredQuantity ?? 0, t.Number);
        foreach (var t in _store.Set<OwnershipTransfer>().Where(t => t.AtUtc >= fromUtc).ToList())
            foreach (var d in t.Draws) Out(t.AtUtc, d.SublotId, d.TankId, StockMovementKind.OwnershipOut, d.Quantity, t.Number);
        return list.Where(m => ownerId is null || m.OwnerId == ownerId).OrderBy(m => m.AtUtc).ToList();
    }
    public List<StockMovement> Movements(DateTime fromUtc, DateTime toUtc, int? ownerId = null) => MovementsSince(fromUtc, ownerId).Where(m => m.AtUtc < toUtc).ToList();

    /// <summary>Promet u periodu. Računa se unazad od sadašnjeg stanja, pa ne zavisi od toga koliko je stara evidencija.</summary>
    public List<OwnerBalance> Balance(DateTime fromUtc, DateTime toUtc, int? ownerId = null)
    {
        var since = MovementsSince(fromUtc, ownerId);
        var now = _store.Set<Sublot>().Where(s => (ownerId == null || s.OwnerId == ownerId) && s.RemainingQuantity != 0).ToList().GroupBy(s => (s.OwnerId, s.MaterialId)).ToDictionary(g => g.Key, g => g.Sum(s => s.RemainingQuantity));
        var byKey = since.ToLookup(m => (m.OwnerId, m.MaterialId));
        return now.Keys.Union(byKey.Select(g => g.Key)).Select(key =>
        {
            var all = byKey[key].ToList(); var inside = all.Where(m => m.AtUtc < toUtc).ToList(); var closing = now.GetValueOrDefault(key) - all.Where(m => m.AtUtc >= toUtc).Sum(m => m.Quantity);
            decimal Sum(params StockMovementKind[] kinds) => inside.Where(m => kinds.Contains(m.Kind)).Sum(m => m.Quantity);
            // Prenos između rezervoara i početni unos menjaju stanje vlasnika samo kada nisu jednaki sa obe strane; tada stoje uz poravnanja.
            return new OwnerBalance(key.OwnerId, _dir.Name<Company>(key.OwnerId), key.MaterialId, _dir.Name<Material>(key.MaterialId), closing - inside.Sum(m => m.Quantity), Sum(StockMovementKind.Receipt, StockMovementKind.Opening), Sum(StockMovementKind.Return), Sum(StockMovementKind.Dispatch),
                Sum(StockMovementKind.OwnershipIn, StockMovementKind.OwnershipOut), Sum(StockMovementKind.Gain, StockMovementKind.Loss, StockMovementKind.Closing, StockMovementKind.TransferIn, StockMovementKind.TransferOut), closing);
        }).Where(b => b.Opening != 0 || b.Closing != 0 || byKey[(b.OwnerId, b.MaterialId)].Any(m => m.AtUtc < toUtc)).OrderBy(b => b.Owner).ThenBy(b => b.Material).ToList();
    }
}
