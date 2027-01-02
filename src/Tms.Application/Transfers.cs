using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Transfer materijala iz rezervoara u rezervoar (3.3.3): skida se sa izvornog sublot-a i pravi se novi sublot u odredišnom rezervoaru.</summary>
public class TransferService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly ITankGauging _gauging; private readonly StockService _stock;
    private readonly TankHistoryService _history; private readonly Audit _audit;
    public TransferService(ITmsStore store, Journal journal, Directory dir, ITankGauging gauging, StockService stock, TankHistoryService history, Audit audit)
    { _store = store; _journal = journal; _dir = dir; _gauging = gauging; _stock = stock; _history = history; _audit = audit; }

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
            if (owner is not null && material.OwnerId != owner.Id && sublot?.OwnerId != owner.Id) errors.Add($"Materijal {material.Name} ne pripada izabranom dobavljaču.");
        }
        if (sublot is not null && destination is not null && _stock.Refuses(destination, sublot.OwnerId) is { } refusal) errors.Add(refusal);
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
            _store.Add(t); _audit.Created(t);
            _journal.Write(LogCategory.Operator, $"Kreiran transfer {t.Number}: {source!.Name} -> {destination!.Name}, {t.OrderedQuantity:0} L15.");
            return t;
        }
        var old = _store.Get<TankTransfer>(t.Id);
        Concurrency.Check(old, t.Version);
        if (old.Status != TransferStatus.Created) throw TmsException.Conflict("Transfer se može menjati samo u statusu Kreirano.");
        t.Number = old.Number; t.Status = old.Status; t.CreatedUtc = old.CreatedUtc;
        var changes = Audit.Diff(old, t);
        _store.Update(t);
        var saved = _store.Get<TankTransfer>(t.Id);
        _audit.Updated(saved, changes);
        return saved;
    }

    public void Delete(int id)
    {
        var t = _store.Get<TankTransfer>(id);
        if (t.Status != TransferStatus.Created) throw TmsException.Conflict("Transfer se može obrisati samo u statusu Kreirano.");
        _audit.Deleted(t);
        _store.Remove(t);
    }

    private void EnsureTanksFree(TankTransfer t, string? overrideReason)
    {
        var busy = _store.Set<MeterAuthorization>().Where(a => a.Open).ToList().Where(a => (a.TankId == t.SourceTankId || a.TankId == t.DestinationTankId || a.TankIds.Contains(t.SourceTankId) || a.TankIds.Contains(t.DestinationTankId))).ToList();
        var other = _store.Set<TankTransfer>().ToList().Any(x => x.Id != t.Id && x.Status == TransferStatus.InProgress &&
            (x.SourceTankId == t.SourceTankId || x.SourceTankId == t.DestinationTankId || x.DestinationTankId == t.SourceTankId || x.DestinationTankId == t.DestinationTankId));
        var bulk = _store.Set<BulkMovement>().Any(m => m.Status == BulkStatus.InProgress && (m.TankId == t.SourceTankId || m.TankId == t.DestinationTankId));
        if (busy.Count == 0 && !other && !bulk) return;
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
        var source = _store.Get<Tank>(t.SourceTankId); var destination = _store.Get<Tank>(t.DestinationTankId); TankGuard.EnsureAllowed(_store, destination);
        ClosureService.EnsureNoPermit(_store, source, destination);
        t.SourceStart = M(await _history.MeasureAsync(source, $"Početne mere, transfer {t.Number} (izvor)", ct)); t.DestinationStart = M(await _history.MeasureAsync(destination, $"Početne mere, transfer {t.Number} (odredište)", ct));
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
        var sourceEnd = M(await _history.MeasureAsync(source, $"Završne mere, transfer {t.Number} (izvor)", ct)); var destinationEnd = M(await _history.MeasureAsync(destination, $"Završne mere, transfer {t.Number} (odredište)", ct));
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
        t.CreatedSublotId = _stock.CreateSublot(destination, quantity, $"Transfer {t.Number} iz {_dir.Name<Tank>(t.SourceTankId)} ({sublot.Number})", null, sublot.OwnerId, SublotKind.Transfer).Id;
        t.TransferredQuantity = quantity; t.Manual = manual; t.Status = TransferStatus.Completed; t.EndedUtc = _journal.Now; t.StartedUtc ??= t.EndedUtc; t.Operator = _journal.Operator ?? t.Operator;
        _journal.Write(LogCategory.Stock, $"Transfer {t.Number} zaključen: {quantity:0.#} L15{(manual ? " (ručni unos)" : $" (po merenju {(t.Reference == ReferenceTank.Source ? "izvornog" : "odredišnog")} rezervoara)")}.");
    }
}

/// <summary>
/// Prijem aditiva iz IBC kontejnera u komoru rezervoara za aditive (procedura Aditiviranje, koraci 01-02).
/// Start i stop pumpe radi operater skladišta ručno; TMS evidentira mere rezervoara, primljenu količinu i stanje.
/// </summary>
public class AdditiveReceiptService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly ITankGauging _gauging; private readonly StockService _stock; private readonly DocumentService _documents; private readonly TankHistoryService _history;
    public AdditiveReceiptService(ITmsStore store, Journal journal, ITankGauging gauging, StockService stock, DocumentService documents, TankHistoryService history)
    { _store = store; _journal = journal; _gauging = gauging; _stock = stock; _documents = documents; _history = history; }
    private static TankMeasurement M(TankReading r) => new() { AtUtc = r.AtUtc, LevelMm = r.LevelMm, TemperatureC = r.TemperatureC, Density15 = r.Density15, VolumeL = r.VolumeL };

    public async Task<AdditiveReceipt> CreateAsync(AdditiveReceipt r, CancellationToken ct = default)
    {
        var material = _store.Find<Material>(r.MaterialId) ?? throw new TmsException("Polje 'Aditiv' je obavezno.");
        if (material.Group is not (MaterialGroup.Additive or MaterialGroup.Marker)) throw new TmsException($"{material.Name} nije aditiv ni marker.");
        Guard.Positive(r.DeclaredVolumeL, "Deklarisana zapremina");
        if (r.OwnerId is { } ownerId) _store.Get<Company>(ownerId);
        // Rezervoar se dodeljuje automatski po vezi aditiv - rezervoar, ako ga operater nije izabrao.
        var candidates = _store.Set<Tank>().Where(t => t.MaterialId == material.Id && t.InService).ToList().Where(t => r.OwnerId is not { } o || _stock.Refuses(t, o) is null).ToList();
        var tank = _store.Find<Tank>(r.TankId == 0 ? null : r.TankId);
        if (tank is not null && r.OwnerId is { } wanted && _stock.Refuses(tank, wanted) is { } refusal) throw TmsException.Conflict(refusal);
        if (tank is not null && tank.MaterialId != material.Id) throw TmsException.Conflict($"Rezervoar {tank.Name} nije predviđen za {material.Name}.");
        if (tank is null)
        {
            if (candidates.Count == 0) throw TmsException.Conflict($"Nijedan rezervoar nije predviđen za {material.Name}.");
            var free = new List<(Tank Tank, decimal Free)>();
            foreach (var c in candidates) free.Add((c, c.CapacityL - (await _gauging.ReadAsync(c, ct)).VolumeL));
            tank = free.OrderByDescending(x => x.Free).First().Tank;
        }
        var current = (await _gauging.ReadAsync(tank, ct)).VolumeL;
        var room = tank.CapacityL - current;
        if (r.DeclaredVolumeL > room)
            throw new TmsException($"U rezervoaru {tank.Name} ima mesta za {Math.Max(0, room):0} L, a deklarisano je {r.DeclaredVolumeL:0} L. Smanjite zapreminu za istovar.", 409, new[] { $"MAX:{Math.Max(0, Math.Floor(room))}" });
        r.Id = 0; r.TankId = tank.Id; r.Status = TransferStatus.Created; r.CreatedUtc = _journal.Now; r.Start = r.End = null; r.ReceivedVolumeL = null; r.CreatedSublotId = null; r.DocumentId = null;
        r.Number = $"PA-{_store.Set<AdditiveReceipt>().Count() + 1:000000}";
        _store.Add(r);
        _journal.Write(LogCategory.Operator, $"Kreiran prijem aditiva {r.Number}: {material.Name}, {r.DeclaredVolumeL:0} L u {tank.Name}.");
        return r;
    }

    public async Task<AdditiveReceipt> StartAsync(int id, CancellationToken ct = default)
    {
        var r = _store.Get<AdditiveReceipt>(id);
        if (r.Status != TransferStatus.Created) throw TmsException.Conflict($"Prijem je u statusu {r.Status}."); TankGuard.EnsureAllowed(_store, _store.Get<Tank>(r.TankId));
        r.Start = M(await _history.MeasureAsync(_store.Get<Tank>(r.TankId), $"Početne mere, prijem aditiva {r.Number}", ct));
        r.Status = TransferStatus.InProgress; r.Operator = _journal.Operator;
        _journal.Write(LogCategory.Workflow, $"Prijem aditiva {r.Number}: preuzete početne mere rezervoara.");
        return r;
    }

    public async Task<AdditiveReceipt> StopAsync(int id, CancellationToken ct = default)
    {
        var r = _store.Get<AdditiveReceipt>(id);
        if (r.Status != TransferStatus.InProgress) throw TmsException.Conflict("Prijem nije u toku.");
        var tank = _store.Get<Tank>(r.TankId);
        var end = M(await _history.MeasureAsync(tank, $"Završne mere, prijem aditiva {r.Number}", ct));
        var received = end.VolumeL - r.Start!.VolumeL;      // primljeno = završna - početna zapremina
        if (received <= 0) throw TmsException.Conflict("Mere rezervoara ne pokazuju primljenu količinu; prijem se ne može zaključiti.");
        r.End = end; r.ReceivedVolumeL = received; r.Status = TransferStatus.Completed;
        r.CreatedSublotId = _stock.CreateSublot(tank, received, $"Prijem aditiva {r.Number}", null, r.OwnerId, SublotKind.Receipt).Id;
        var doc = _documents.AdditiveReceiptReport(r);
        r.DocumentId = doc.Id;
        _documents.Print(new[] { doc });
        _journal.Write(LogCategory.Stock, $"Prijem aditiva {r.Number} zaključen: primljeno {received:0.#} L (deklarisano {r.DeclaredVolumeL:0.#}). Knjiženje u ERP se radi ručno.");
        return r;
    }

    public AdditiveReceipt Cancel(int id)
    {
        var r = _store.Get<AdditiveReceipt>(id);
        if (r.Status is not (TransferStatus.Created or TransferStatus.InProgress)) throw TmsException.Conflict($"Prijem je u statusu {r.Status}.");
        r.Status = TransferStatus.Cancelled;
        _journal.Write(LogCategory.Operator, $"Prijem aditiva {r.Number} otkazan.");
        return r;
    }
}
