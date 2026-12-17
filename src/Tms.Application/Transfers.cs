using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Transfer materijala iz rezervoara u rezervoar (3.3.3): skida se sa izvornog sublot-a i pravi se novi sublot u odredišnom rezervoaru.</summary>
public class TransferService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly ITankGauging _gauging; private readonly StockService _stock;
    public TransferService(ITmsStore store, Journal journal, Directory dir, ITankGauging gauging, StockService stock) { _store = store; _journal = journal; _dir = dir; _gauging = gauging; _stock = stock; }

    private static TankMeasurement M(TankReading r) => new() { AtUtc = r.AtUtc, LevelMm = r.LevelMm, TemperatureC = r.TemperatureC, Density15 = r.Density15, VolumeL = r.VolumeL };

    public TankTransfer Save(TankTransfer t)
    {
        var errors = new List<string>();
        var owner = _store.Find<Company>(t.OwnerId); if (owner is null) errors.Add("Polje 'Dobavljač' je obavezno.");
        var material = _store.Find<Material>(t.MaterialId); if (material is null) errors.Add("Polje 'Materijal' je obavezno.");
        if (t.OrderedQuantity <= 0) errors.Add("Polje 'Naručena količina' mora biti veće od nule.");
        var source = _store.Find<Tank>(t.SourceTankId); if (source is null) errors.Add("Polje 'Izvorni rezervoar' je obavezno.");
        var destination = _store.Find<Tank>(t.DestinationTankId); if (destination is null) errors.Add("Polje 'Odredišni rezervoar' je obavezno.");
        var sublot = _store.Find<Sublot>(t.SourceSublotId); if (sublot is null) errors.Add("Polje 'Izvorni sublot' je obavezno.");
        if (source is not null && destination is not null && source.Id == destination.Id) errors.Add("Izvorni i odredišni rezervoar moraju biti različiti.");
        if (material is not null)
        {
            if (source is not null && source.MaterialId != material.Id) errors.Add($"Rezervoar {source.Name} ne sadrži materijal {material.Name}.");
            // Blokada mešanja robe: u odredišni rezervoar sme samo ista roba.
            if (destination is not null && destination.MaterialId != material.Id) errors.Add($"Rezervoar {destination.Name} sadrži drugu robu ({_dir.Name<Material>(destination.MaterialId)}); transfer nije dozvoljen.");
            if (owner is not null && material.OwnerId != owner.Id) errors.Add($"Materijal {material.Name} ne pripada izabranom dobavljaču.");
        }
        if (sublot is not null && source is not null)
        {
            if (sublot.TankId != source.Id) errors.Add($"Sublot {sublot.Number} nije u rezervoaru {source.Name}.");
            else if (sublot.Closed || !sublot.Active) errors.Add($"Sublot {sublot.Number} nije aktivan.");
            else if (sublot.RemainingQuantity < t.OrderedQuantity) errors.Add($"Sublot {sublot.Number} ima {sublot.RemainingQuantity:0.#} L15, a traži se {t.OrderedQuantity:0.#}.");
        }
        if (errors.Count > 0) throw new TmsException("Transfer nije ispravan.", 400, errors);
        if (t.Id == 0)
        {
            t.Status = TransferStatus.Created; t.CreatedUtc = _journal.Now; t.TransferredQuantity = null; t.CreatedSublotId = null; t.StartedUtc = t.EndedUtc = null;
            t.SourceStart = t.SourceEnd = t.DestinationStart = t.DestinationEnd = null;
            t.Number = $"T-{_store.Set<TankTransfer>().Count() + 1:000000}";
            _store.Add(t);
            _journal.Write(LogCategory.Operator, $"Kreiran transfer {t.Number}: {source!.Name} -> {destination!.Name}, {t.OrderedQuantity:0} L15.");
        }
        else
        {
            var old = _store.Get<TankTransfer>(t.Id);
            if (old.Status != TransferStatus.Created) throw TmsException.Conflict("Transfer se može menjati samo u statusu Kreirano.");
            t.Number = old.Number; t.Status = old.Status; t.CreatedUtc = old.CreatedUtc;
            _store.Update(t);
        }
        return t;
    }

    public void Delete(int id)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status != TransferStatus.Created) throw TmsException.Conflict("Transfer se može obrisati samo u statusu Kreirano.");
        _store.Remove(t);
    }

    private void EnsureTanksFree(TankTransfer t, string? overrideReason)
    {
        var busy = _store.Set<MeterAuthorization>().ToList().Where(a => a.Open && (a.TankId == t.SourceTankId || a.TankId == t.DestinationTankId || a.TankIds.Contains(t.SourceTankId) || a.TankIds.Contains(t.DestinationTankId))).ToList();
        var other = _store.Set<TankTransfer>().ToList().Any(x => x.Id != t.Id && x.Status == TransferStatus.InProgress &&
            (x.SourceTankId == t.SourceTankId || x.SourceTankId == t.DestinationTankId || x.DestinationTankId == t.SourceTankId || x.DestinationTankId == t.DestinationTankId));
        if (busy.Count == 0 && !other) return;
        if (string.IsNullOrWhiteSpace(overrideReason))
            throw new TmsException("Na jednom od rezervoara je u toku prijem, otprema ili drugi transfer. Operater može premostiti blokadu uz navođenje razloga.", 409, new[] { "OVERRIDE_REQUIRED" });
        _journal.Write(LogCategory.Override, $"Premošćena blokada za transfer {t.Number}. Razlog: {overrideReason}");
    }

    /// <summary>Start: preuzimaju se početna merenja oba rezervoara.</summary>
    public async Task<TankTransfer> StartAsync(int id, string? overrideReason, CancellationToken ct = default)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status != TransferStatus.Created) throw TmsException.Conflict($"Transfer je u statusu {t.Status}.");
        EnsureTanksFree(t, overrideReason);
        var source = _store.Get<Tank>(t.SourceTankId); var destination = _store.Get<Tank>(t.DestinationTankId);
        t.SourceStart = M(await _gauging.ReadAsync(source, ct)); t.DestinationStart = M(await _gauging.ReadAsync(destination, ct));
        t.Status = TransferStatus.InProgress; t.StartedUtc = _journal.Now; t.Operator = _journal.Operator;
        _journal.Write(LogCategory.Workflow, $"Transfer {t.Number} pokrenut: preuzeta početna merenja rezervoara {source.Name} i {destination.Name}.");
        return t;
    }

    /// <summary>Stop: preuzimaju se završna merenja; preneta količina je razlika zapremine na referentnom rezervoaru.</summary>
    public async Task<TankTransfer> StopAsync(int id, CancellationToken ct = default)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status != TransferStatus.InProgress) throw TmsException.Conflict("Transfer nije u toku.");
        var source = _store.Get<Tank>(t.SourceTankId); var destination = _store.Get<Tank>(t.DestinationTankId);
        var sourceEnd = M(await _gauging.ReadAsync(source, ct)); var destinationEnd = M(await _gauging.ReadAsync(destination, ct));
        var quantity = t.Reference == ReferenceTank.Source ? t.SourceStart!.VolumeL - sourceEnd.VolumeL : destinationEnd.VolumeL - t.DestinationStart!.VolumeL;
        if (quantity <= 0) throw TmsException.Conflict("Merenja ne pokazuju prenetu količinu; transfer se ne može zaključiti. Proverite merenja ili unesite količinu ručno.");
        Book(t, quantity, false);
        t.SourceEnd = sourceEnd; t.DestinationEnd = destinationEnd;
        return t;
    }

    /// <summary>Ručni unos prenete količine.</summary>
    public TankTransfer Manual(int id, decimal quantity)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status is not (TransferStatus.Created or TransferStatus.InProgress)) throw TmsException.Conflict($"Transfer je u statusu {t.Status}.");
        Guard.Positive(quantity, "Preneta količina");
        Book(t, quantity, true);
        return t;
    }

    public TankTransfer Cancel(int id)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status is not (TransferStatus.Created or TransferStatus.InProgress)) throw TmsException.Conflict($"Transfer je u statusu {t.Status}.");
        t.Status = TransferStatus.Cancelled; t.EndedUtc = _journal.Now;
        _journal.Write(LogCategory.Operator, $"Transfer {t.Number} otkazan.");
        return t;
    }

    private void Book(TankTransfer t, decimal quantity, bool manual)
    {
        var sublot = _store.Get<Sublot>(t.SourceSublotId);
        if (sublot.RemainingQuantity < quantity) throw TmsException.Conflict($"Preneto je {quantity:0.#} L15, a sublot {sublot.Number} ima samo {sublot.RemainingQuantity:0.#}. Izaberite drugi sublot ili uskladite stanje.");
        Guard.Run(() => SublotAllocator.Draw(sublot, quantity));
        var destination = _store.Get<Tank>(t.DestinationTankId);
        t.CreatedSublotId = _stock.CreateSublot(destination, quantity, $"Transfer {t.Number} iz {_dir.Name<Tank>(t.SourceTankId)} ({sublot.Number})").Id;
        t.TransferredQuantity = quantity; t.Manual = manual; t.Status = TransferStatus.Completed; t.EndedUtc = _journal.Now; t.StartedUtc ??= t.EndedUtc; t.Operator = _journal.Operator ?? t.Operator;
        _journal.Write(LogCategory.Stock, $"Transfer {t.Number} zaključen: {quantity:0.#} L15{(manual ? " (ručni unos)" : $" (po merenju {(t.Reference == ReferenceTank.Source ? "izvornog" : "odredišnog")} rezervoara)")}.");
    }
}
