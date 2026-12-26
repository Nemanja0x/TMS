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

    public Sublot CreateSublot(Tank tank, decimal quantity, string origin, int? sourceTransactionId = null)
    {
        Guard.Positive(quantity, "Količina");
        var seq = _store.Set<Sublot>().Count(s => s.TankId == tank.Id) + 1;
        var sublot = _store.Add(new Sublot
        {
            Number = $"{tank.Name}-{seq:000}", TankId = tank.Id, MaterialId = tank.MaterialId, OwnerId = tank.OwnerId, CreatedUtc = _journal.Now,
            ReceivedQuantity = quantity, RemainingQuantity = quantity, Origin = origin, SourceTransactionId = sourceTransactionId
        });
        _journal.Write(LogCategory.Stock, $"Kreiran sublot {sublot.Number}: {quantity:0.#} L15 ({origin}).");
        return sublot;
    }

    /// <summary>Knjiži otpremu: po komponenti proizvoda skida količinu sa najstarijeg aktivnog sublot-a koji ima dovoljno.</summary>
    public void ApplyDispatch(Transaction tx, Product product, Arm arm, decimal? quantityL15 = null)
    {
        var total = quantityL15 ?? tx.NetVolumeL15;
        foreach (var c in product.Components)
        {
            var qty = c.IsAdditive ? Math.Round(total / 1000m * c.DosageMlPerM3 / 1000m, 3) : Math.Round(total * c.Percent / 100m, 1);
            if (qty <= 0) continue;
            var tankId = arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId)?.TankId;
            if (tankId is null) { tx.Unassigned.Add(new SublotDraw { MaterialId = c.MaterialId, Quantity = qty }); continue; }
            var sublot = SublotAllocator.Pick(_store.Set<Sublot>().Where(s => s.TankId == tankId).ToList(), tankId.Value, c.MaterialId, qty);
            if (sublot is null)
            {
                tx.Unassigned.Add(new SublotDraw { MaterialId = c.MaterialId, TankId = tankId.Value, Quantity = qty });
                _journal.Write(LogCategory.Stock, $"Transakcija {tx.Reference}: nema aktivnog sublot-a sa dovoljno količine u rezervoaru; čeka ručnu dodelu.", tx.ShipmentId);
            }
            else
            {
                SublotAllocator.Draw(sublot, qty);
                tx.Draws.Add(new SublotDraw { SublotId = sublot.Id, MaterialId = c.MaterialId, TankId = tankId.Value, Quantity = qty });
            }
        }
        tx.PendingAssignment = tx.Unassigned.Count > 0;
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
        var pending = tx.Unassigned.FirstOrDefault(u => u.MaterialId == materialId) ?? throw new TmsException("Transakcija nema nedodeljenu količinu za taj materijal.");
        var sublot = _store.Get<Sublot>(sublotId);
        if (sublot.MaterialId != materialId) throw new TmsException("Sublot sadrži drugi materijal.");
        Guard.Run(() => SublotAllocator.Draw(sublot, pending.Quantity));
        tx.Unassigned.Remove(pending); tx.PendingAssignment = tx.Unassigned.Count > 0;
        tx.Draws.Add(new SublotDraw { SublotId = sublot.Id, MaterialId = materialId, TankId = sublot.TankId, Quantity = pending.Quantity });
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
    public StockAdjustment ReconcileGain(int tankId, decimal quantity, string? note)
    {
        var tank = _store.Get<Tank>(tankId);
        var sublot = CreateSublot(tank, quantity, "Poravnanje - dobitak");
        return _store.Add(new StockAdjustment { Kind = AdjustmentKind.ReconciliationGain, AtUtc = _journal.Now, TankId = tankId, MaterialId = tank.MaterialId, SublotId = sublot.Id,
            Quantity = quantity, Note = note, Operator = _journal.Operator });
    }
}
