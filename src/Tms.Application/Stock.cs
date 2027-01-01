using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <param name="MeasurementError">Zašto merenja nema (merač ili veza sa automatikom); tada su izmerene vrednosti i razlika prazne, a knjiženo stanje i dalje važi.</param>
public record TankOverview(int TankId, string Name, int MaterialId, string Material, decimal CapacityL, bool InService,
    decimal BookedL, decimal UnassignedL, decimal? MeasuredL, decimal? LevelMm, decimal? TemperatureC, decimal? DifferenceL, int OpenSublots, string? MeasurementError = null);

/// <summary>Upravljanje zalihama: sublot-ovi, knjiženje, poravnanje (3.8).</summary>
public class StockService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly ITankGauging _gauging; private readonly Audit _audit;
    public StockService(ITmsStore store, Journal journal, ITankGauging gauging, Audit audit) { _store = store; _journal = journal; _gauging = gauging; _audit = audit; }

    /// <summary>Zašto rezervoar ne sme da primi robu tog vlasnika; null ako sme.</summary>
    public string? Refuses(Tank tank, int ownerId) => tank.Commingled || tank.OwnerId == ownerId ? null
        : $"Rezervoar {tank.Name} prima samo robu svog vlasnika ({_store.Find<Company>(tank.OwnerId)?.Name ?? "-"}). Za robu više vlasnika označite ga kao zajednički.";

    /// <param name="ownerId">Čija je roba; bez njega pripada vlasniku rezervoara.</param>
    public Sublot CreateSublot(Tank tank, decimal quantity, string origin, int? sourceTransactionId = null, int? ownerId = null, SublotKind kind = SublotKind.Opening, int? shipmentId = null)
    {
        Guard.Positive(quantity, "Količina");
        var seq = _store.Set<Sublot>().Count(s => s.TankId == tank.Id) + 1;
        var sublot = _store.Add(new Sublot
        {
            Number = $"{tank.Name}-{seq:000}", TankId = tank.Id, MaterialId = tank.MaterialId, OwnerId = ownerId ?? tank.OwnerId, CreatedUtc = _journal.Now,
            ReceivedQuantity = quantity, RemainingQuantity = quantity, Origin = origin, SourceTransactionId = sourceTransactionId, Kind = kind, ShipmentId = shipmentId
        });
        _journal.Write(LogCategory.Stock, $"Kreiran sublot {sublot.Number}: {quantity:0.#} L15 ({origin}).");
        return sublot;
    }

    /// <summary>Knjiži otpremu: po komponenti proizvoda skida količinu sa najstarijeg aktivnog sublot-a koji ima dovoljno.</summary>
    public void ApplyDispatch(Transaction tx, Product product, Arm arm, decimal? quantityL15 = null) => ApplyDispatch(tx, product, arm, new (int?, decimal)[] { (null, quantityL15 ?? tx.NetVolumeL15) });

    /// <summary>
    /// Ista otprema podeljena na vlasnike robe (kada su u istu komoru točeni nalozi za različite vlasnike). Vlasnik bez oznake je vlasnik rezervoara.
    /// Roba navedenog vlasnika skida se samo sa njegovih sublot-ova, po potrebi sa više njih; tuđa se nikada ne uzima umesto nje.
    /// </summary>
    public void ApplyDispatch(Transaction tx, Product product, Arm arm, IReadOnlyCollection<(int? OwnerId, decimal Quantity)> owners)
    {
        foreach (var share in owners.GroupBy(x => x.OwnerId).Select(g => (OwnerId: g.Key, Quantity: g.Sum(x => x.Quantity))).Where(x => x.Quantity > 0))
            ApplyDispatch(tx, product, arm, share.OwnerId, share.Quantity);
        tx.PendingAssignment = tx.Unassigned.Count > 0;
    }

    /// <summary>Skida količinu sa najstarijih aktivnih sublot-ova vlasnika; mora je biti dovoljno.</summary>
    public List<SublotDraw> DrawOldest(int tankId, int materialId, int ownerId, decimal quantity, int? forOwnerId)
    {
        var draws = new List<SublotDraw>(); var left = quantity;
        foreach (var s in _store.Set<Sublot>().Where(s => s.TankId == tankId && s.MaterialId == materialId && s.OwnerId == ownerId && s.Active && !s.Closed && s.RemainingQuantity > 0).OrderBy(s => s.CreatedUtc).ThenBy(s => s.Id).ToList())
        {
            if (left <= 0) break;
            var q = Math.Min(left, s.RemainingQuantity); SublotAllocator.Draw(s, q); left -= q;
            draws.Add(new SublotDraw { SublotId = s.Id, MaterialId = materialId, TankId = tankId, Quantity = q, ForOwnerId = forOwnerId });
        }
        if (left > 0) throw TmsException.Conflict("Vlasnik nema dovoljno robe u rezervoaru.");
        return draws;
    }

    private void ApplyDispatch(Transaction tx, Product product, Arm arm, int? owner, decimal total)
    {
        int? TankOf(ProductComponent c) => arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId)?.TankId;
        // Čije je gorivo: bez oznake na porudžbini to je vlasnik rezervoara iz kog se toči osnovni materijal.
        var forOwner = owner ?? _store.Find<Tank>(product.Components.Where(c => !c.IsAdditive).Select(TankOf).FirstOrDefault(t => t is not null))?.OwnerId;
        foreach (var c in product.Components)
        {
            var qty = c.IsAdditive ? Math.Round(total / 1000m * c.DosageMlPerM3 / 1000m, 3) : Math.Round(total * c.Percent / 100m, 1);
            if (qty <= 0) continue;
            var tankId = arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId)?.TankId;
            if (tankId is null) { tx.Unassigned.Add(new SublotDraw { MaterialId = c.MaterialId, Quantity = qty, ForOwnerId = forOwner }); continue; }
            var tank = _store.Get<Tank>(tankId.Value); var lots = _store.Set<Sublot>().Where(s => s.TankId == tankId).ToList();
            // U zajedničkom rezervoaru aditiva vlasnik koji ima svoj aditiv troši svoj, a ostali aditiv terminala (vlasnika rezervoara).
            int? from = !c.IsAdditive ? owner ?? (tank.Commingled ? tank.OwnerId : null)
                : !tank.Commingled ? null : forOwner is { } f && lots.Any(s => s.OwnerId == f && s.Active && !s.Closed && s.RemainingQuantity > 0) ? f : tank.OwnerId;
            if (from is { } only) lots = lots.Where(s => s.OwnerId == only).ToList();
            var sublot = SublotAllocator.Pick(lots, tankId.Value, c.MaterialId, qty);
            if (sublot is null && from is { } several && lots.Where(s => s.Active && !s.Closed && s.MaterialId == c.MaterialId).Sum(s => s.RemainingQuantity) >= qty)
            {
                tx.Draws.AddRange(DrawOldest(tankId.Value, c.MaterialId, several, qty, forOwner));
                continue;
            }
            if (sublot is null)
            {
                tx.Unassigned.Add(new SublotDraw { MaterialId = c.MaterialId, TankId = tankId.Value, Quantity = qty, ForOwnerId = forOwner });
                _journal.Write(LogCategory.Stock, $"Transakcija {tx.Reference}: nema aktivnog sublot-a sa dovoljno količine u rezervoaru; čeka ručnu dodelu.", tx.ShipmentId);
            }
            else
            {
                SublotAllocator.Draw(sublot, qty);
                tx.Draws.Add(new SublotDraw { SublotId = sublot.Id, MaterialId = c.MaterialId, TankId = tankId.Value, Quantity = qty, ForOwnerId = forOwner });
            }
        }
    }

    /// <summary>Poništava efekat transakcije na zalihe.</summary>
    public void Reverse(Transaction tx)
    {
        foreach (var d in tx.Draws) { var s = _store.Find<Sublot>(d.SublotId); if (s is not null) s.RemainingQuantity += d.Quantity; }
        tx.Draws.Clear(); tx.Unassigned.Clear(); tx.PendingAssignment = false;
        if (tx.CreatedSublotId is { } id && _store.Find<Sublot>(id) is { } created)
        {
            if (created.RemainingQuantity != created.ReceivedQuantity) throw TmsException.Conflict($"Sublot {created.Number} je već korišćen; transakcija se ne može poništiti.");
            _store.Remove(created); tx.CreatedSublotId = null;
        }
        tx.Reversed = true;
        _journal.Write(LogCategory.Stock, $"Poništena transakcija {tx.Reference}.", tx.ShipmentId);
    }

    /// <summary>Ručna dodela sublot-a transakciji koja je sačuvana bez njega.</summary>
    public Transaction AssignSublot(int transactionId, int materialId, int sublotId)
    {
        var tx = _store.Get<Transaction>(transactionId);
        var chosen = _store.Find<Sublot>(sublotId);
        // Kada na dodelu čeka roba više vlasnika, prvo se bira ona čiji je i sublot.
        var pending = tx.Unassigned.Where(u => u.MaterialId == materialId).OrderByDescending(u => u.ForOwnerId == chosen?.OwnerId).FirstOrDefault() ?? throw new TmsException("Transakcija nema nedodeljenu količinu za taj materijal.");
        var sublot = _store.Get<Sublot>(sublotId);
        if (sublot.MaterialId != materialId) throw new TmsException("Sublot sadrži drugi materijal.");
        Guard.Run(() => SublotAllocator.Draw(sublot, pending.Quantity));
        tx.Unassigned.Remove(pending); tx.PendingAssignment = tx.Unassigned.Count > 0;
        tx.Draws.Add(new SublotDraw { SublotId = sublot.Id, MaterialId = materialId, TankId = sublot.TankId, Quantity = pending.Quantity, ForOwnerId = pending.ForOwnerId });
        _journal.Write(LogCategory.Stock, $"Transakciji {tx.Reference} ručno dodeljen sublot {sublot.Number}.", tx.ShipmentId);
        return tx;
    }

    public Sublot SetActive(int id, bool active)
    {
        var s = _store.Get<Sublot>(id);
        if (s.Closed) throw TmsException.Conflict("Sublot je zatvoren.");
        var before = Audit.Copy(s);
        s.Active = active;
        _audit.Updated(before, s);
        _journal.Write(LogCategory.Stock, $"Sublot {s.Number} postavljen kao {(active ? "aktivan" : "neaktivan")}.");
        return s;
    }

    /// <summary>Zatvaranje sublot-a: ostatak se "prodaje" izabranom kupcu u izabranom proizvodu (3.8.2).</summary>
    public StockAdjustment Close(int id, int partnerId, int? productId, string? note)
    {
        var s = _store.Get<Sublot>(id);
        if (s.Closed) throw TmsException.Conflict("Sublot je već zatvoren.");
        _store.Get<Company>(partnerId);
        var adj = _store.Add(new StockAdjustment { Kind = AdjustmentKind.SublotClosing, AtUtc = _journal.Now, TankId = s.TankId, MaterialId = s.MaterialId, SublotId = s.Id,
            PartnerId = partnerId, ProductId = productId, Quantity = s.RemainingQuantity, Note = note, Operator = _journal.Operator });
        _journal.Write(LogCategory.Stock, $"Zatvoren sublot {s.Number}; ostatak {s.RemainingQuantity:0.#} L15.");
        var before = Audit.Copy(s);
        s.RemainingQuantity = 0; s.Closed = true; s.Active = false;
        _audit.Updated(before, s);
        return adj;
    }

    public decimal Booked(int tankId) => _store.Set<Sublot>().Where(s => s.TankId == tankId && !s.Closed).Sum(s => s.RemainingQuantity);
    public List<Transaction> PendingAssignment() => _store.Set<Transaction>().Where(t => !t.Reversed && t.PendingAssignment).ToList();
    public decimal Unassigned(int tankId) => PendingAssignment().SelectMany(t => t.Unassigned).Where(u => u.TankId == tankId).Sum(u => u.Quantity);

    public async Task<List<TankOverview>> OverviewAsync(CancellationToken ct = default)
    {
        var result = new List<TankOverview>();
        foreach (var tank in _store.Set<Tank>().OrderBy(t => t.Id).ToList())
        {
            // Merenje koje trenutno nije dostupno (neispravan merač, prekid veze sa automatikom) ne sakriva knjiženo stanje:
            // rezervoar ostaje u pregledu bez izmerenih vrednosti, sa razlogom.
            TankReading? reading = null; string? error = null;
            try { reading = await _gauging.ReadAsync(tank, ct); }
            catch (TmsException ex) when (ex.StatusCode == 503) { error = ex.Message; }
            var booked = Booked(tank.Id); var unassigned = Unassigned(tank.Id);
            result.Add(new TankOverview(tank.Id, tank.Name, tank.MaterialId, _store.Find<Material>(tank.MaterialId)?.Name ?? "-", tank.CapacityL, tank.InService,
                booked, unassigned, reading?.VolumeL, reading?.LevelMm, reading?.TemperatureC, reading is null ? null : reading.VolumeL - (booked - unassigned),
                _store.Set<Sublot>().Count(s => s.TankId == tank.Id && !s.Closed), error));
        }
        return result;
    }

    /// <summary>Poravnanje gubitka: knjižena količina je veća od izmerene (3.8.3).</summary>
    public StockAdjustment ReconcileLoss(int sublotId, decimal quantity, int partnerId, int? productId, string? note)
    {
        var s = _store.Get<Sublot>(sublotId);
        _store.Get<Company>(partnerId);
        Guard.Run(() => SublotAllocator.Draw(s, quantity));
        _journal.Write(LogCategory.Stock, $"Poravnanje gubitka: {quantity:0.#} L15 sa sublot-a {s.Number}.");
        return _store.Add(new StockAdjustment { Kind = AdjustmentKind.ReconciliationLoss, AtUtc = _journal.Now, TankId = s.TankId, MaterialId = s.MaterialId, SublotId = s.Id,
            PartnerId = partnerId, ProductId = productId, Quantity = quantity, Note = note, Operator = _journal.Operator });
    }

    /// <summary>Poravnanje dobitka: izmerena količina je veća od knjižene; kreira se novi sublot.</summary>
    public StockAdjustment ReconcileGain(int tankId, decimal quantity, string? note, int? ownerId = null)
    {
        var tank = _store.Get<Tank>(tankId);
        var sublot = CreateSublot(tank, quantity, "Poravnanje - dobitak", null, ownerId, SublotKind.Gain);
        return _store.Add(new StockAdjustment { Kind = AdjustmentKind.ReconciliationGain, AtUtc = _journal.Now, TankId = tankId, MaterialId = tank.MaterialId, SublotId = sublot.Id,
            Quantity = quantity, Note = note, Operator = _journal.Operator });
    }
}
