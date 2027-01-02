using Microsoft.Extensions.Options;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Dodavanje, izmena i brisanje zapisa sa verzijom, istorijom izmena i dnevnikom; isto za sve nove matične podatke.</summary>
public class Records
{
    private readonly ITmsStore _store; private readonly Audit _audit; private readonly Journal _journal;
    public Records(ITmsStore store, Audit audit, Journal journal) { _store = store; _audit = audit; _journal = journal; }
    public T Save<T>(T e) where T : Entity
    {
        if (e.Id == 0) { _store.Add(e); _audit.Created(e); _journal.Write(LogCategory.Operator, $"Dodato: {Names.Of<T>()} '{Audit.Label(e)}'."); return e; }
        var old = _store.Get<T>(e.Id); Concurrency.Check(old, e.Version);
        var changes = Audit.Diff(old, e); _store.Update(e); var saved = _store.Get<T>(e.Id); _audit.Updated(saved, changes);
        _journal.Write(LogCategory.Operator, $"Izmenjeno: {Names.Of<T>()} '{Audit.Label(saved)}'.");
        return saved;
    }
    /// <summary>Izmena na licu mesta: trag u istoriji i, ako je zadat, red u dnevniku.</summary>
    public void Changed<T>(T before, T after, string? log) where T : Entity { _audit.Updated(before, after); if (log is not null) _journal.Write(LogCategory.Workflow, log); }
    public void Delete<T>(int id) where T : Entity { var e = _store.Get<T>(id); _audit.Deleted(e); _store.Remove(e); _journal.Write(LogCategory.Operator, $"Obrisano: {Names.Of<T>()} '{Audit.Label(e)}'."); }
}

/// <param name="Blocking">Radnja ne počinje bez premošćenja sa razlogom; ostalo je upozorenje.</param>
public record BulkFinding(bool Blocking, string Text);
public record BulkStart(int TankId, bool Interface, decimal? MeterOpenL, string? OverrideReason);
public record BulkStop(BulkBasis Basis, decimal? MeterCloseL, decimal? MeterFactor, decimal? ManualL15, decimal? Density15, string? TicketNumber, string? Note);
/// <summary>Kome radnja pripada: pristajanje i stavka tereta, ili serija u cevovodu.</summary>
public record BulkJob(BulkSource Source, int SourceId, int Line, string Label, TransactionDirection Direction, int MaterialId, int OwnerId, decimal RemainingL15);
public record BulkProgress(BulkMovement Movement, decimal? MovedL15, decimal? RateM3h, DateTime? FinishUtc);

/// <summary>Zapremina iz merača svedena na 15 °C, ako je merač sam ne svodi.</summary>
public static class TankVolume
{
    public static decimal At15(TmsOptions options, Material? m, decimal volume, decimal temperature) =>
        !options.TankVolumeObserved || m is null ? volume : Math.Round(volume * Expansion.Factor(Expansion.Alpha(m.Group, m.Density15), temperature), 1);
}

/// <summary>
/// Prijem i otprema u velikim količinama, zajedničko za brod i cevovod: mere rezervoara ili merilo na početku i kraju,
/// pa knjiženje kroz iste transakcije i sublot-ove kao i sve ostalo. Zato se vidi u bilansu, prometu vlasnika i obračunu.
/// Pumpe i ventile vodi automatika; ovde se počinje i završava evidencija.
/// </summary>
public class BulkService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly TankHistoryService _history; private readonly ITankGauging _gauging; private readonly StockService _stock;
    private readonly QualityService _quality; private readonly OwnershipService _ownership; private readonly ErpOutbox _erp; private readonly Directory _dir; private readonly ISimulationHooks _hooks; private readonly TmsOptions _options;
    private readonly CenterOutbox _center;
    public BulkService(ITmsStore store, Journal journal, Audit audit, TankHistoryService history, ITankGauging gauging, StockService stock, QualityService quality, OwnershipService ownership, ErpOutbox erp, Directory dir, ISimulationHooks hooks, IOptions<TmsOptions> options, CenterOutbox center)
    { _center = center; _store = store; _journal = journal; _audit = audit; _history = history; _gauging = gauging; _stock = stock; _quality = quality; _ownership = ownership; _erp = erp; _dir = dir; _hooks = hooks; _options = options.Value; }

    public List<BulkMovement> Of(BulkSource source, int id) => _store.Set<BulkMovement>().Where(m => m.Source == source && m.SourceId == id).OrderBy(m => m.Id).ToList();
    /// <summary>Utovar iz rezervoara u koji upravo stiže roba nije dozvoljen, isto kao i kod istovara cisterni.</summary>
    public static void EnsureNoReceipt(ITmsStore store, Tank tank)
    {
        if (store.Set<BulkMovement>().Any(m => m.TankId == tank.Id && m.Status == BulkStatus.InProgress && m.Direction == TransactionDirection.Receipt)) throw TmsException.Conflict($"U rezervoar {tank.Name} je u toku prijem; istovremena otprema nije dozvoljena.");
    }

    /// <summary>Šta bi zaustavilo pretovar kroz zadati rezervoar.</summary>
    public async Task<List<BulkFinding>> CheckTankAsync(BulkJob job, Tank tank, CancellationToken ct = default)
    {
        var list = new List<BulkFinding>(); void Add(bool blocking, string text) => list.Add(new BulkFinding(blocking, text));
        if (!tank.InService) Add(true, $"Rezervoar {tank.Name} nije u radu.");
        if (job.Direction == TransactionDirection.Receipt)
        {
            var free = tank.CapacityL - (await _gauging.ReadAsync(tank, ct)).VolumeL;
            if (free < job.RemainingL15) Add(false, $"U rezervoaru {tank.Name} ima mesta za {Math.Max(0, free):0} L, a treba {job.RemainingL15:0} L; biće potreban još jedan rezervoar.");
        }
        else
        {
            if (_quality.TankState(tank) is { CanLoad: false } state) Add(true, state.Reason!);
            var stock = Stock(tank.Id, job.OwnerId);
            if (stock < job.RemainingL15) Add(false, $"{_dir.Name<Company>(job.OwnerId)} u rezervoaru {tank.Name} ima {stock:0} L, a treba {job.RemainingL15:0} L.");
        }
        return list;
    }
    private decimal Stock(int tankId, int ownerId) => _store.Set<Sublot>().Where(s => s.TankId == tankId && s.OwnerId == ownerId && s.Active && !s.Closed).Sum(s => s.RemainingQuantity);

    public async Task<BulkMovement> StartAsync(BulkJob job, BulkStart input, CancellationToken ct = default)
    {
        var tank = _store.Get<Tank>(input.TankId); var reason = input.OverrideReason?.Trim();
        if (!tank.InService) throw TmsException.Conflict($"Rezervoar {tank.Name} nije u radu."); TankGuard.EnsureAllowed(_store, tank);
        if (input.Interface && (job.Direction != TransactionDirection.Receipt || tank.MaterialId == job.MaterialId)) throw new TmsException("Mešavina se prima u rezervoar sa drugom robom; za istu robu počnite običan prijem.");
        if (!input.Interface && tank.MaterialId != job.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži drugu robu ({_dir.Name<Material>(tank.MaterialId)}).");
        if (job.Direction == TransactionDirection.Receipt && _stock.Refuses(tank, job.OwnerId) is { } refusal) throw TmsException.Conflict(refusal);
        if (job.Direction == TransactionDirection.Dispatch) { _quality.EnsureReleased(tank); EnsureNoReceipt(_store, tank); if (Stock(tank.Id, job.OwnerId) <= 0) throw TmsException.Conflict("Vlasnik nema dovoljno robe u rezervoaru."); }
        if (_store.Set<BulkMovement>().Any(m => m.Status == BulkStatus.InProgress && m.TankId == tank.Id)) throw TmsException.Conflict($"Kroz rezervoar {tank.Name} je već u toku pretovar; po merama rezervoara dva se ne bi mogla razdvojiti.");
        var busy = _store.Set<MeterAuthorization>().Where(a => a.Open).ToList().Any(a => a.Direction == TransactionDirection.Receipt ? a.TankId == tank.Id : job.Direction == TransactionDirection.Receipt && a.TankIds.Contains(tank.Id))
            || _store.Set<TankTransfer>().Any(t => t.Status == TransferStatus.InProgress && (t.SourceTankId == tank.Id || t.DestinationTankId == tank.Id));
        if (busy && string.IsNullOrEmpty(reason)) throw new TmsException($"Kroz rezervoar {tank.Name} je u toku druga operacija. Operater može premostiti blokadu uz navođenje razloga.", 409, new[] { "OVERRIDE_REQUIRED" });
        if (busy) _journal.Write(LogCategory.Override, $"Premošćena blokada za pretovar {job.Label}, rezervoar {tank.Name}. Razlog: {reason}");
        var m = new BulkMovement
        {
            Number = $"{job.Label}-{Of(job.Source, job.SourceId).Count + 1:00}", Source = job.Source, SourceId = job.SourceId, Line = job.Line, Direction = job.Direction, TankId = tank.Id, MaterialId = tank.MaterialId, OwnerId = job.OwnerId,
            Interface = input.Interface, StartedUtc = _journal.Now, MeterOpenL = input.MeterOpenL, Operator = _journal.Operator
        };
        m.Start = Measure(await _history.MeasureAsync(tank, $"Početne mere, {m.Number}", ct));
        _store.Add(m);
        _hooks.PumpStarted(job.Direction == TransactionDirection.Dispatch ? tank.Id : null, job.Direction == TransactionDirection.Receipt ? tank.Id : null, input.Interface ? 5_000 : Math.Max(job.RemainingL15, 1_000), m.Number);
        _journal.Write(LogCategory.Workflow, $"{m.Number}: počeo je pretovar, rezervoar {tank.Name}.");
        return m;
    }
    private static TankMeasurement Measure(TankReading r) => new() { AtUtc = r.AtUtc, LevelMm = r.LevelMm, TemperatureC = r.TemperatureC, Density15 = r.Density15, VolumeL = r.VolumeL };

    /// <summary>Šta je kroz rezervoar prošlo mimo ovog pretovara: kamioni, vagoni i prepumpavanja proknjiženi u međuvremenu.</summary>
    private decimal Other(BulkMovement m, DateTime to) => _ownership.Movements(m.StartedUtc, to.AddTicks(1)).Where(x => x.TankId == m.TankId && x.Reference != m.Number
        && x.Kind is StockMovementKind.Receipt or StockMovementKind.Return or StockMovementKind.Dispatch or StockMovementKind.TransferIn or StockMovementKind.TransferOut && x.TankId == m.TankId).Sum(x => x.Quantity);
    private decimal Moved(BulkMovement m, TankMeasurement end, DateTime at)
    {
        var material = _store.Find<Material>(m.MaterialId); decimal V(TankMeasurement x) => TankVolume.At15(_options, material, x.VolumeL, x.TemperatureC);
        var change = V(end) - V(m.Start!) - Other(m, at);
        return Math.Round(m.Direction == TransactionDirection.Receipt ? change : -change, 1);
    }

    public async Task<BulkProgress> ProgressAsync(BulkMovement m, decimal remainingL15, CancellationToken ct = default)
    {
        if (m.Status != BulkStatus.InProgress) return new BulkProgress(m, m.BookedL15, m.EndedUtc is { } e && e > m.StartedUtc && m.BookedL15 is { } q ? Math.Round(q / 1000m / (decimal)(e - m.StartedUtc).TotalHours, 1) : null, null);
        var moved = Moved(m, Measure(await _gauging.ReadAsync(_store.Get<Tank>(m.TankId), ct)), _journal.Now); var hours = (decimal)(_journal.Now - m.StartedUtc).TotalHours;
        var rate = hours > 0 && moved > 0 ? Math.Round(moved / 1000m / hours, 1) : (decimal?)null; var left = Math.Max(0, remainingL15 - moved) / 1000m;
        return new BulkProgress(m, moved, rate, rate is > 0 && left / rate < 24 * 60 ? _journal.Now.AddHours((double)(left / rate.Value)) : null);
    }

    /// <summary>Završne mere i knjiženje. Količina je po rezervoaru, po merilu ili ručna, a sve što je izmereno ostaje zapisano.</summary>
    public async Task<BulkMovement> StopAsync(int id, BulkStop input, CancellationToken ct = default)
    {
        var m = _store.Get<BulkMovement>(id);
        if (m.Status != BulkStatus.InProgress) throw TmsException.Conflict("Pretovar nije u toku.");
        var tank = _store.Get<Tank>(m.TankId); var now = _journal.Now;
        if (input.MeterFactor is <= 0) throw new TmsException("Faktor merila mora biti veći od nule.");
        if (input.MeterCloseL is { } c && m.MeterOpenL is { } o && c < o) throw new TmsException("Završno stanje merila je manje od početnog.");
        if (input.Density15 is <= 0 or > 2000) throw new TmsException("Gustina nije u očekivanom opsegu (kg/m3).");
        if (input.Basis == BulkBasis.Manual && string.IsNullOrWhiteSpace(input.Note)) throw new TmsException("Uz ručnu količinu napišite odakle je.");
        var end = Measure(await _history.MeasureAsync(tank, $"Završne mere, {m.Number}", ct));
        var byTank = Moved(m, end, now); decimal? byMeter = input.MeterCloseL is { } close && m.MeterOpenL is { } open ? Math.Round((close - open) * (input.MeterFactor ?? 1m), 1) : null;
        var quantity = input.Basis switch { BulkBasis.Tank => byTank, BulkBasis.Meter => byMeter ?? throw new TmsException("Za knjiženje po merilu unesite početno i završno stanje merila."), _ => input.ManualL15 ?? 0 };
        if (quantity <= 0) throw TmsException.Conflict("Količina nije veća od nule; proverite mere ili unesite količinu ručno.");
        if (m.Direction == TransactionDirection.Dispatch && Stock(tank.Id, m.OwnerId) is var stock && stock < quantity) throw TmsException.Conflict($"Otpremljeno je {quantity:0} L, a {_dir.Name<Company>(m.OwnerId)} u rezervoaru {tank.Name} ima proknjiženo {stock:0} L. Prvo uskladite zalihe.");
        var density = input.Density15 ?? (end.Density15 > 0 ? end.Density15 : _store.Get<Material>(m.MaterialId).Density15); var mass = Math.Round(quantity * density / 1000m, 0);
        var tx = _store.Add(new Transaction
        {
            Reference = m.Number, ShipmentId = 0, Direction = m.Direction, TankId = tank.Id, MaterialId = m.MaterialId, PresetQuantity = quantity, GrossVolumeL = quantity, NetVolumeL15 = quantity, MassKg = mass, DensityKgM3 = density,
            TemperatureC = end.TemperatureC, StartedUtc = m.StartedUtc, EndedUtc = now, CompletedNormally = true, Manual = input.Basis == BulkBasis.Manual
        });
        if (m.Direction == TransactionDirection.Dispatch) tx.Draws.AddRange(_stock.DrawOldest(tank.Id, m.MaterialId, m.OwnerId, quantity, m.OwnerId));
        else { var lot = _stock.CreateSublot(tank, quantity, $"Prijem {m.Number}", tx.Id, m.OwnerId, SublotKind.Receipt); lot.Reference = m.Number; tx.CreatedSublotId = lot.Id; }
        m.Status = BulkStatus.Completed; m.EndedUtc = now; m.End = end; m.TankL15 = byTank; m.MeterCloseL = input.MeterCloseL; m.MeterFactor = input.MeterFactor ?? 1m; m.MeterL15 = byMeter; m.TicketNumber = input.TicketNumber?.Trim();
        m.Density15 = density; m.Basis = input.Basis; m.BookedL15 = quantity; m.BookedKg = mass; m.TransactionId = tx.Id; m.Note = input.Note?.Trim(); m.Operator = _journal.Operator ?? m.Operator;
        _hooks.PumpStopped(m.Number);
        _journal.Write(LogCategory.Stock, $"{m.Number}: proknjiženo {quantity:0} L15, rezervoar {tank.Name}.");
        await Post(m, false, ct);
        return m;
    }
    private Task Post(BulkMovement m, bool reversed, CancellationToken ct) { _center.Completed(m, reversed); return _erp.PostAsync("BulkMovement", null, new
    {
        m.Number, Source = m.Source.ToString(), Direction = m.Direction.ToString(), Reversed = reversed, Material = _store.Find<Material>(m.MaterialId)?.Code, Owner = _store.Find<Company>(m.OwnerId)?.ExternalId, Tank = _dir.Name<Tank>(m.TankId),
        QuantityL15 = m.BookedL15, MassKg = m.BookedKg, m.Density15, Basis = m.Basis.ToString(), m.TicketNumber, m.StartedUtc, m.EndedUtc
    }, ct); }

    public BulkMovement Cancel(int id)
    {
        var m = _store.Get<BulkMovement>(id);
        if (m.Status != BulkStatus.InProgress) throw TmsException.Conflict("Pretovar nije u toku.");
        m.Status = BulkStatus.Cancelled; m.EndedUtc = _journal.Now; _hooks.PumpStopped(m.Number);
        _journal.Write(LogCategory.Operator, $"{m.Number}: pretovar je otkazan, ništa nije proknjiženo.");
        return m;
    }
    /// <summary>Vraća pogrešno proknjižen pretovar. Primljena roba koja je već korišćena ne može se vratiti.</summary>
    public async Task<BulkMovement> ReverseAsync(int id, string? reason, CancellationToken ct = default)
    {
        var m = _store.Get<BulkMovement>(id); Guard.Required(reason, "Razlog");
        if (m.Status != BulkStatus.Completed) throw TmsException.Conflict("Poništiti se može samo proknjižen pretovar.");
        var before = Audit.Copy(m); _stock.Reverse(_store.Get<Transaction>(m.TransactionId!.Value));
        m.Status = BulkStatus.Reversed; m.Note = reason!.Trim(); _audit.Updated(before, m);
        _journal.Write(LogCategory.Operator, $"{m.Number}: knjiženje je poništeno. Razlog: {m.Note}");
        await Post(m, true, ct);
        return m;
    }
}
