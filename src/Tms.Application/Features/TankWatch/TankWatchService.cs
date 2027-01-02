using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Otvorena operacija koja objašnjava zašto se rezervoar menja. <paramref name="Measured"/>: po njoj se količina sigurno pomera dok traje.</summary>
public record TankOperation(int TankId, string Name, TransactionDirection Direction, DateTime? SinceUtc, bool Measured);
public record TankLive(int TankId, string Tank, string Material, decimal CapacityL, decimal? VolumeL, decimal? LevelMm, decimal? TemperatureC, DateTime? MeasuredUtc, string? Unknown,
    decimal? FlowLph, string? FlowUnknown, TankAlarmKind? NextKind, decimal? NextLimitL, decimal? HoursToNext, decimal? HoursToFull, decimal? HoursToEmpty, bool HasLimits, AlarmPriority? Worst, List<string> Operations);
public record TankAlarmView(int Id, int TankId, string Tank, TankAlarmKind Kind, AlarmPriority Priority, string Text, DateTime RaisedUtc, DateTime? ClearedUtc, DateTime? AckUtc, string? AckBy, string? AckNote, DateTime? ShelvedUntilUtc, string? ShelvedBy, string? ShelveReason, int Repeats);
/// <summary>Više povezanih alarma kao jedan događaj. Uzrok je procena po pravilima, a dokazi su podaci iz kojih je izvedena.</summary>
public record TankEvent(string Key, string Title, AlarmPriority Priority, DateTime SinceUtc, bool Waiting, bool Shelved, string Cause, List<string> Evidence, List<string> Checks, List<TankAlarmView> Alarms);
public record TankFit(int? TankId, string? Tank, string Operation, DateTime? WhenUtc, decimal AmountL, decimal FreeL, decimal OverL, bool Together, bool Running, bool FromBooks);
public record TankWatchView(DateTime? ReadUtc, bool Simulated, int NewAlarms, bool Flood, List<TankEvent> Events, List<TankLive> Tanks, List<TankFit> Fits);

/// <summary>Poslednja merenja u memoriji (jedno stanje za ceo servis). Posle pokretanja se puni iz istorije merenja i novih čitanja.</summary>
public class TankWatchState
{
    internal sealed class Track
    {
        public readonly List<TankPoint> Recent = new(), Idle = new();
        public DateTime StartedUtc; public DateTime? LastOkUtc, LastChangeUtc, QuietFromUtc; public string? Error; public decimal Density15; public decimal? Booked; public string Busy = "";
        public readonly Dictionary<TankAlarmKind, DateTime> On = new(), Off = new();
        public TankMove? Move; public decimal? MoveTempFrom;
    }
    internal readonly Dictionary<int, Track> Tracks = new();
    internal DateTime? NextUtc, ReadUtc;
}

/// <summary>
/// Nadzor rezervoara: čita merače, pamti protok, poredi sa granicama i vodi alarme od nastanka do potvrde.
/// Samo upozorava. Opremom ne upravlja, a zaštita od prepunjavanja je u automatici i radi bez TMS-a.
/// </summary>
public class TankWatchService
{
    private readonly ITmsStore _store; private readonly ITankGauging _gauging; private readonly StockService _stock; private readonly Journal _journal; private readonly Directory _dir;
    private readonly TankWatchBook _book; private readonly TankWatchState _state; private readonly IPortModes _modes; private readonly OutboundService _outbound; private readonly Audit _audit;
    public TankWatchService(ITmsStore store, ITankGauging gauging, StockService stock, Journal journal, Directory dir, TankWatchBook book, TankWatchState state, IPortModes modes, OutboundService outbound, Audit audit)
    { _store = store; _gauging = gauging; _stock = stock; _journal = journal; _dir = dir; _book = book; _state = state; _modes = modes; _outbound = outbound; _audit = audit; }

    // ---------- Takt ----------
    public async Task TickAsync(CancellationToken ct = default)
    {
        var now = _journal.Now; if (now < (_state.NextUtc ?? now)) return;
        var settings = _book.Settings(); _state.NextUtc = now.AddSeconds(settings.SampleSeconds);
        var tanks = _store.Set<Tank>().Where(t => t.InService).OrderBy(t => t.Id).ToList(); var limits = _book.Limits().ToDictionary(l => l.TankId); var operations = Operations();
        // Knjiženo stanje svih rezervoara u jednom upitu, jer se ovo radi na svakih nekoliko sekundi.
        var booked = _store.Set<Sublot>().Where(x => !x.Closed).Select(x => new { x.TankId, x.RemainingQuantity }).ToList().GroupBy(x => x.TankId).ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQuantity));
        var open = _store.Set<TankAlarm>().Where(a => a.ClearedUtc == null || a.AckUtc == null).ToList(); var raised = new List<TankAlarm>();
        foreach (var tank in tanks)
        {
            var track = await ReadAsync(tank, booked.GetValueOrDefault(tank.Id), settings, now, ct);
            var mine = operations.Where(o => o.TankId == tank.Id).ToList(); var found = Evaluate(tank, track, limits.GetValueOrDefault(tank.Id), settings, mine, open.Where(a => a.TankId == tank.Id && a.Active).ToList(), now);
            Apply(tank, track, limits.GetValueOrDefault(tank.Id), settings, mine, found, open, raised, now);
        }
        // Rezervoar koji je izašao iz rada više se ne prati.
        foreach (var a in open.Where(a => a.Active && tanks.All(t => t.Id != a.TankId))) a.ClearedUtc = now;
        foreach (var gone in _state.Tracks.Keys.Where(id => tanks.All(t => t.Id != id)).ToList()) _state.Tracks.Remove(gone);
        _state.ReadUtc = now;
        Announce(settings, open, raised, now);
        foreach (var t in _book.TestStates().Where(t => t.State is OverfillTestState.DueSoon or OverfillTestState.Overdue))
            _outbound.Internal(NotificationKind.DeadlineDue, TankWatchText.Test(t).TrimEnd('.'), new[] { TankWatchText.Test(t) }, new { tank = t.Tank, due = t.Last!.NextDue, state = t.State.ToString() }, $"overfill-{t.Last.Id}-{t.State}");
    }

    private async Task<TankWatchState.Track> ReadAsync(Tank tank, decimal booked, TankWatchSettings s, DateTime now, CancellationToken ct)
    {
        if (!_state.Tracks.TryGetValue(tank.Id, out var track)) { _state.Tracks[tank.Id] = track = new() { StartedUtc = now, Booked = booked }; Restore(tank, track, s, now, booked); }
        // Proknjižena promena je objašnjena promena; mirovanje se od tada meri iznova.
        if (track.Booked != booked) { track.Booked = booked; track.Idle.Clear(); track.QuietFromUtc = now.AddMinutes(s.SettleMinutes); }
        try
        {
            var r = await _gauging.ReadAsync(tank, ct);
            if (r.AtUtc < now.AddMinutes(-s.StaleMinutes)) { track.Error = "Merač vraća staro merenje."; return track; }
            var p = new TankPoint(now, r.VolumeL, r.LevelMm, r.TemperatureC);
            if (track.Recent.Count == 0 || track.Recent[^1] is var q && (q.VolumeL != p.VolumeL || q.LevelMm != p.LevelMm || q.TemperatureC != p.TemperatureC)) track.LastChangeUtc = now;
            track.Recent.Add(p); track.Recent.RemoveAll(x => x.AtUtc < now.AddMinutes(-s.FlowMinutes - 1)); track.LastOkUtc = now; track.Error = null; track.Density15 = r.Density15;
        }
        catch (TmsException ex) { track.Error = ex.Message; }
        return track;
    }

    /// <summary>Posle ponovnog pokretanja mirovanje se nastavlja iz istorije merenja, pa polako curenje ne prođe neopaženo. Simulacija pri pokretanju kreće iznova, pa se tada istorija ne koristi.</summary>
    private void Restore(Tank tank, TankWatchState.Track track, TankWatchSettings s, DateTime now, decimal booked)
    {
        if (!_modes.Live("TankGauging")) return;
        var from = now.AddHours(-s.IdleHours);
        foreach (var x in _store.Set<TankSnapshot>().Where(x => x.TankId == tank.Id && x.AtUtc >= from && x.AtUtc <= now).OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).ToList())
        {
            if (x.Source == TankSnapshotSource.Operation || x.BookedL != booked) break;
            track.Idle.Insert(0, new(x.AtUtc, x.VolumeL, x.LevelMm, x.TemperatureC));
        }
    }

    /// <summary>Sve što sada sme da pomera rezervoare.</summary>
    public List<TankOperation> Operations()
    {
        var list = new List<TankOperation>();
        foreach (var a in _store.Set<MeterAuthorization>().Where(a => a.Open).ToList())
        {
            var number = _store.Find<Shipment>(a.ShipmentId)?.Number ?? a.Reference;
            if (a.Direction == TransactionDirection.Receipt) { if (a.TankId is { } id) list.Add(new(id, $"istovar po nalogu {number}", a.Direction, a.StartedUtc, false)); }
            else list.AddRange(a.TankIds.Distinct().Select(id => new TankOperation(id, $"utovar po nalogu {number}", a.Direction, a.StartedUtc, false)));
        }
        foreach (var t in _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.InProgress).ToList())
        {
            list.Add(new(t.SourceTankId, $"prepumpavanje {t.Number}", TransactionDirection.Dispatch, t.StartedUtc, true)); list.Add(new(t.DestinationTankId, $"prepumpavanje {t.Number}", TransactionDirection.Receipt, t.StartedUtc, true));
        }
        foreach (var m in _store.Set<BulkMovement>().Where(m => m.Status == BulkStatus.InProgress).ToList())
            list.Add(new(m.TankId, m.Source == BulkSource.Vessel ? $"pretovar broda {m.Number}" : $"pretovar cevovodom {m.Number}", m.Direction, m.StartedUtc, true));
        list.AddRange(_store.Set<AdditiveReceipt>().Where(r => r.Status == TransferStatus.InProgress).ToList().Select(r => new TankOperation(r.TankId, $"prijem aditiva po nalogu {r.Number}", TransactionDirection.Receipt, null, true)));
        return list;
    }

    // ---------- Procena jednog rezervoara ----------
    private sealed record Found(TankBreach Breach, bool Sudden = false, string? Detail = null);

    /// <returns>Prazno kada merenja nema: tada se o starim alarmima ništa ne zna, pa ostaju kakvi jesu.</returns>
    private static List<Found> Evaluate(Tank tank, TankWatchState.Track t, TankLimits? limits, TankWatchSettings s, List<TankOperation> operations, List<TankAlarm> active, DateTime now)
    {
        var found = new List<Found>(); var on = active.Select(a => a.Kind).ToHashSet();
        if (t.Error is not null)
        {
            var silent = now - (t.LastOkUtc ?? t.StartedUtc); if (silent >= TimeSpan.FromMinutes(s.StaleMinutes)) found.Add(new(new(TankAlarmKind.MeasurementLost, Math.Round((decimal)silent.TotalMinutes, 1), s.StaleMinutes, "min"), Detail: t.Error));
            else if (on.Contains(TankAlarmKind.MeasurementLost)) found.Add(new(new(TankAlarmKind.MeasurementLost, 0, s.StaleMinutes, "min")));
            return found;
        }
        var p = t.Recent[^1]; var flow = TankWatchRules.Flow(t.Recent, now, s.FlowMinutes);
        if (limits is not null) found.AddRange(TankWatchRules.Breaches(limits, p, flow, on.Contains).Select(b => new Found(b)));

        // Zamrznuto merenje
        var moving = operations.Where(o => o.Measured).Select(o => o.SinceUtc ?? t.StartedUtc).ToList(); var still = now - (t.LastChangeUtc ?? t.StartedUtc);
        var frozen = s.FrozenMinutes > 0 && moving.Count > 0 && now - Max(moving.Min(), t.LastChangeUtc ?? t.StartedUtc) >= TimeSpan.FromMinutes(s.FrozenMinutes) || s.FrozenIdleHours > 0 && still >= TimeSpan.FromHours(s.FrozenIdleHours)
            || active.FirstOrDefault(a => a.Kind == TankAlarmKind.MeasurementFrozen) is { } old && t.LastChangeUtc < old.RaisedUtc;
        if (frozen) found.Add(new(new(TankAlarmKind.MeasurementFrozen, Math.Round((decimal)still.TotalMinutes, 0), moving.Count > 0 && s.FrozenMinutes > 0 ? s.FrozenMinutes : s.FrozenIdleHours > 0 ? s.FrozenIdleHours * 60 : s.FrozenMinutes, "min")));

        // Neočekivano kretanje: bez operacije svako, uz operaciju samo suprotno od nje.
        var busy = string.Join('|', operations.Select(o => o.Name + o.Direction).Order());
        if (busy != t.Busy)
        {
            t.Busy = busy; t.Idle.Clear(); t.QuietFromUtc = now.AddMinutes(s.SettleMinutes);
        }
        t.Move = null; t.MoveTempFrom = null;
        var wanted = operations.Count == 0 ? 0 : operations.All(o => o.Direction == TransactionDirection.Receipt) ? -1 : operations.All(o => o.Direction == TransactionDirection.Dispatch) ? 1 : (int?)null;
        if (wanted is { } sign && !(now < t.QuietFromUtc))
        {
            t.Idle.RemoveAll(x => x.AtUtc < now.AddHours(-s.IdleHours));
            if (TankWatchRules.Moved(t.Idle.Append(p).ToList(), limits is { Active: true, IdleThresholdL: { } own } ? own : s.IdleThresholdL, sign) is { } move)
            {
                t.Move = move; t.MoveTempFrom = t.Idle.First(x => x.AtUtc == move.SinceUtc).TemperatureC;
                found.Add(new(new(TankAlarmKind.UnexpectedMove, move.Change, limits is { Active: true, IdleThresholdL: { } o } ? o : s.IdleThresholdL, "L"), move.Sudden));
            }
            if (t.Idle.Count == 0 || now - t.Idle[^1].AtUtc >= TimeSpan.FromMinutes(1)) t.Idle.Add(p);
        }
        return found;
    }
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private void Apply(Tank tank, TankWatchState.Track t, TankLimits? limits, TankWatchSettings s, List<TankOperation> operations, List<Found> found, List<TankAlarm> open, List<TankAlarm> raised, DateTime now)
    {
        var mine = open.Where(a => a.TankId == tank.Id).ToList(); var delay = TimeSpan.FromSeconds(limits?.DelaySeconds ?? 0);
        foreach (var f in found)
        {
            var kind = f.Breach.Kind; t.Off.Remove(kind); if (mine.Any(a => a.Active && a.Kind == kind)) continue;
            var since = t.On.TryGetValue(kind, out var x) ? x : t.On[kind] = now;
            if (!Instant(kind) && now - since < delay) continue;
            t.On.Remove(kind);
            // Alarm koji se vraća pre nego što je potvrđen, ili dok je utišan, ostaje isti zapis.
            if (mine.Where(a => a.Kind == kind && !a.Active && (a.AckUtc is null || a.ShelvedUntilUtc > now)).MaxBy(a => a.RaisedUtc) is { } same) { same.ClearedUtc = null; same.Repeats++; continue; }
            var operation = operations.FirstOrDefault(o => o.Direction == (TankWatchRules.IsLowSide(kind) || kind == TankAlarmKind.FallFast ? TransactionDirection.Dispatch : TransactionDirection.Receipt)) ?? operations.FirstOrDefault();
            var alarm = _store.Add(new TankAlarm
            {
                TankId = tank.Id, Kind = kind, Priority = s.Priorities.FirstOrDefault(p => p.Kind == kind)?.Priority ?? TankWatchRules.DefaultPriority(kind), RaisedUtc = now, Value = f.Breach.Value, Limit = f.Breach.Limit, Unit = f.Breach.Unit,
                Operation = operation?.Name, OperationDirection = operation?.Direction, Sudden = f.Sudden, Detail = f.Detail
            });
            open.Add(alarm); raised.Add(alarm); _journal.Write(LogCategory.Device, $"Alarm: {TankWatchText.Alarm(tank.Name, alarm)}");
        }
        foreach (var kind in t.On.Keys.Where(k => found.All(f => f.Breach.Kind != k)).ToList()) t.On.Remove(kind);
        foreach (var a in mine.Where(a => a.Active && found.All(f => f.Breach.Kind != a.Kind)))
        {
            // Bez merenja se ne zna da li je stanje prošlo.
            if (t.Error is not null && a.Kind != TankAlarmKind.MeasurementLost) continue;
            var since = t.Off.TryGetValue(a.Kind, out var x) ? x : t.Off[a.Kind] = now;
            if (!Instant(a.Kind) && now - since < delay) continue;
            t.Off.Remove(a.Kind); a.ClearedUtc = now; _journal.Write(LogCategory.Device, $"Prestao alarm: {TankWatchText.Alarm(tank.Name, a)}");
        }
    }
    /// <summary>Ovi alarmi ne čekaju kašnjenje: kritična granica zbog hitnosti, a ostali jer već imaju svoje vreme.</summary>
    private static bool Instant(TankAlarmKind k) => k is TankAlarmKind.Critical or TankAlarmKind.UnexpectedMove or TankAlarmKind.MeasurementLost or TankAlarmKind.MeasurementFrozen;

    // ---------- Obaveštenja ----------
    private bool Flood(TankWatchSettings s, DateTime now, out int count) { var from = now.AddMinutes(-s.FloodMinutes); count = _store.Set<TankAlarm>().Count(a => a.RaisedUtc >= from && a.RaisedUtc <= now); return count > s.FloodCount; }

    private void Announce(TankWatchSettings s, List<TankAlarm> open, List<TankAlarm> raised, DateTime now)
    {
        var due = raised.Where(a => a.Priority <= s.NotifyFrom).ToList();
        if (due.Count > 0)
        {
            // U poplavi stiže jedna zbirna poruka po razmaku, da pažnju ne odvuče sto pojedinačnih. Kritični se i tada šalju svaki za sebe.
            if (Flood(s, now, out var count)) { _outbound.Internal(NotificationKind.TankAlarm, "Mnogo alarma rezervoara odjednom", new[] { $"Novih alarma u poslednjih {s.FloodMinutes} min: {count}.", "Pogledajte ekran Nadzor rezervoara: povezani alarmi su tamo spojeni u događaje." }, new { count, minutes = s.FloodMinutes }, $"tank-flood-{now.Ticks / TimeSpan.FromMinutes(s.FloodMinutes).Ticks}"); due.RemoveAll(a => a.Priority != AlarmPriority.Critical); }
            foreach (var e in Events().Where(e => e.Alarms.Any(v => due.Any(a => a.Id == v.Id)))) Send(e, e.Title, $"tank-alarm-{e.Alarms.Where(v => due.Any(a => a.Id == v.Id)).Max(v => v.Id)}");
        }
        if (s.RemindMinutes > 0)
            foreach (var a in open.Where(a => a.Active && a.AckUtc is null && a.Priority <= s.NotifyFrom && !(a.ShelvedUntilUtc > now) && now >= Max(a.RaisedUtc, a.ShelvedUntilUtc ?? a.RaisedUtc).AddMinutes(s.RemindMinutes)).ToList())
                _outbound.Internal(NotificationKind.TankAlarm, $"Alarm čeka potvrdu: {TankWatchText.Alarm(Name(a.TankId), a)}", new[] { TankWatchText.Alarm(Name(a.TankId), a), $"Niko ga nije potvrdio {s.RemindMinutes} min." }, Data(a), $"tank-remind-{a.Id}-{a.ShelvedUntilUtc?.Ticks}");
    }
    private void Send(TankEvent e, string subject, string once) => _outbound.Internal(NotificationKind.TankAlarm, subject.TrimEnd('.'), e.Alarms.Select(a => a.Text).Append($"Verovatan uzrok: {e.Cause}").Concat(e.Checks.Take(1).Select(c => $"Prvo proverite: {c}")).ToList(),
        new { priority = e.Priority.ToString(), sinceUtc = e.SinceUtc, tanks = e.Alarms.Select(a => a.Tank).Distinct(), kinds = e.Alarms.Select(a => a.Kind.ToString()) }, once);
    private object Data(TankAlarm a) => new { tank = Name(a.TankId), kind = a.Kind.ToString(), priority = a.Priority.ToString(), raisedUtc = a.RaisedUtc, value = a.Value, limit = a.Limit, unit = a.Unit };
    private string Name(int tankId) => _store.Find<Tank>(tankId)?.Name ?? "?";

    // ---------- Radnje operatera ----------
    public TankAlarm Acknowledge(int id, string? note)
    {
        var a = _store.Get<TankAlarm>(id); if (a.AckUtc is not null) throw TmsException.Conflict($"Alarm je već potvrdio {a.AckBy ?? "?"}.");
        var before = Audit.Copy(a); a.AckUtc = _journal.Now; a.AckBy = _journal.Operator; a.AckNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim(); _audit.Updated(before, a);
        _journal.Write(LogCategory.Operator, $"Potvrđen alarm: {TankWatchText.Alarm(Name(a.TankId), a)}");
        return a;
    }
    public int AcknowledgeMany(IReadOnlyList<int> ids, string? note)
    {
        var waiting = ids.Distinct().Select(id => _store.Get<TankAlarm>(id)).Where(a => a.AckUtc is null).ToList(); if (waiting.Count == 0) throw TmsException.Conflict("Ti alarmi su već potvrđeni.");
        foreach (var a in waiting) Acknowledge(a.Id, note); return waiting.Count;
    }
    /// <summary>Utišan alarm ostaje na spisku i u istoriji; samo ne šalje obaveštenja i ne traži pažnju do isteka roka.</summary>
    public TankAlarm Shelve(int id, int minutes, string? reason)
    {
        var a = _store.Get<TankAlarm>(id); Guard.Required(reason, "Razlog utišavanja"); var max = _book.Settings().MaxShelveHours * 60;
        if (!a.Active) throw TmsException.Conflict("Alarm je prestao; nema šta da se utiša.");
        if (a.Kind == TankAlarmKind.Critical) throw TmsException.Conflict("Alarm za kritičnu količinu ne može da se utiša; potvrdite ga i rešite uzrok.");
        if (minutes < 1 || minutes > max) throw new TmsException($"Utišavanje može da traje od 1 do {max} minuta.");
        var before = Audit.Copy(a); a.ShelvedUtc = _journal.Now; a.ShelvedUntilUtc = _journal.Now.AddMinutes(minutes); a.ShelvedBy = _journal.Operator; a.ShelveReason = reason!.Trim(); _audit.Updated(before, a);
        _journal.Write(LogCategory.Operator, $"Utišan alarm na {minutes} min, razlog '{a.ShelveReason}': {TankWatchText.Alarm(Name(a.TankId), a)}");
        return a;
    }
    public TankAlarm Unshelve(int id)
    {
        var a = _store.Get<TankAlarm>(id); if (!(a.ShelvedUntilUtc > _journal.Now)) throw TmsException.Conflict("Alarm nije utišan.");
        var before = Audit.Copy(a); a.ShelvedUntilUtc = _journal.Now; _audit.Updated(before, a); _journal.Write(LogCategory.Operator, $"Vraćen utišan alarm: {TankWatchText.Alarm(Name(a.TankId), a)}");
        return a;
    }
    public TankAlarmView View(TankAlarm a) => new(a.Id, a.TankId, Name(a.TankId), a.Kind, a.Priority, TankWatchText.Alarm(Name(a.TankId), a), a.RaisedUtc, a.ClearedUtc, a.AckUtc, a.AckBy, a.AckNote, a.ShelvedUntilUtc, a.ShelvedBy, a.ShelveReason, a.Repeats);

    // ---------- Pregled ----------
    public TankWatchView Overview()
    {
        var s = _book.Settings(); var flood = Flood(s, _journal.Now, out var count);
        return new(_state.ReadUtc, !_modes.Live("TankGauging"), count, flood, Events(), Live(), Fits());
    }

    public List<TankLive> Live()
    {
        var s = _book.Settings(); var now = _journal.Now; var limits = _book.Limits().ToDictionary(l => l.TankId); var operations = Operations(); var active = _store.Set<TankAlarm>().Where(a => a.ClearedUtc == null).ToList();
        return _store.Set<Tank>().Where(t => t.InService).OrderBy(t => t.Id).ToList().Select(tank =>
        {
            var l = limits.GetValueOrDefault(tank.Id); var worst = active.Where(a => a.TankId == tank.Id).Select(a => (AlarmPriority?)a.Priority).Min(); var names = operations.Where(o => o.TankId == tank.Id).Select(o => o.Name).Distinct().ToList();
            var p = Current(tank.Id, s, now, out var unknown);
            TankLive Row(decimal? flow, string? why, TankAlarmKind? kind, decimal? limit, decimal? next, decimal? full, decimal? empty) => new(tank.Id, tank.Name, _dir.Name<Material>(tank.MaterialId), tank.CapacityL, p?.VolumeL, p?.LevelMm, p?.TemperatureC, p?.AtUtc ?? Last(tank.Id), unknown, flow, why, kind, limit, next, full, empty, l is { Active: true }, worst, names);
            if (p is not { } point) return Row(null, null, null, null, null, null, null);
            if (TankWatchRules.Flow(_state.Tracks[tank.Id].Recent, now, s.FlowMinutes) is not { } f) return Row(null, "Još nema dovoljno merenja za protok.", null, null, null, null, null);
            if (Math.Abs(f) < s.MinFlowLph) return Row(0, null, null, null, null, null, null);
            var ahead = TankWatchRules.Next(l is { Active: true } ? l : null, point.VolumeL, f);
            return Row(f, null, ahead?.Kind, ahead?.Limit, ahead is { } a ? TankWatchRules.Hours(point.VolumeL, a.Limit, f) : null, f > 0 ? TankWatchRules.Hours(point.VolumeL, tank.CapacityL, f) : null, f < 0 ? TankWatchRules.Hours(point.VolumeL, 0, f) : null);
        }).ToList();
    }
    private DateTime? Last(int tankId) => _state.Tracks.GetValueOrDefault(tankId)?.LastOkUtc;
    private TankPoint? Current(int tankId, TankWatchSettings s, DateTime now, out string? unknown)
    {
        unknown = null; var t = _state.Tracks.GetValueOrDefault(tankId);
        if (t is null || t.LastOkUtc is null && t.Error is null) { unknown = "Merenje još nije stiglo."; return null; }
        if (t.LastOkUtc is null) { unknown = t.Error; return null; }
        if (now - t.LastOkUtc >= TimeSpan.FromMinutes(s.StaleMinutes)) { unknown = t.Error ?? "Poslednje merenje je staro."; return null; }
        return t.Recent.Count > 0 ? t.Recent[^1] : null;
    }

    // ---------- Da li najavljeni prijem staje ----------
    /// <summary>
    /// Najavljeni i započeti prijemi prema slobodnom prostoru do gornje granice. Izdavanja u međuvremenu se ne predviđaju.
    /// Najave su uglavnom na 15 °C, a prostor je izmerena zapremina, pa je poređenje približno.
    /// </summary>
    public List<TankFit> Fits()
    {
        var s = _book.Settings(); var now = _journal.Now; var limits = _book.Limits().ToDictionary(l => l.TankId); var tanks = _store.Set<Tank>().ToList().ToDictionary(t => t.Id);
        var wanted = new List<(int? Tank, int? Material, string Name, DateTime? When, decimal Amount, bool Running)>();
        var free = new Dictionary<int, (decimal Free, decimal Volume, bool Books)>();
        foreach (var t in tanks.Values.Where(t => t.InService)) { var p = Current(t.Id, s, now, out _); var volume = p?.VolumeL ?? _stock.Booked(t.Id); free[t.Id] = (Math.Max(0, TankWatchRules.Ceiling(limits.GetValueOrDefault(t.Id), t.CapacityL) - volume), volume, p is null); }

        foreach (var x in _store.Set<Shipment>().Where(x => (x.Type == ShipmentType.TruckReceipt || x.Type == ShipmentType.Return || x.Type == ShipmentType.RailReceipt) && (x.Status == ShipmentStatus.Created || x.Status == ShipmentStatus.InProgress || x.Status == ShipmentStatus.PartiallyLoaded)).ToList())
            foreach (var g in x.Originals().Select(q => (Tank: q.TankId ?? x.Segments.FirstOrDefault(c => c.IsControl && c.Number == q.ControlNumber)?.TankId, Left: q.OrderedQuantity - q.LoadedQuantity, q.Status)).Where(q => q.Tank is not null && q.Left > 0 && q.Status != SegmentStatus.Done).GroupBy(q => q.Tank))
                wanted.Add((g.Key, null, $"istovar po nalogu {x.Number}", x.PlannedStart, g.Sum(q => q.Left), x.Status == ShipmentStatus.InProgress));
        var bulk = _store.Set<BulkMovement>().Where(m => m.Direction == TransactionDirection.Receipt && (m.Status == BulkStatus.InProgress || m.Status == BulkStatus.Completed)).ToList();
        (decimal Done, BulkMovement? Open) Received(BulkSource source, int id, int? line)
        {
            var of = bulk.Where(m => m.Source == source && m.SourceId == id && (line is null || m.Line == line)).ToList(); var open = of.FirstOrDefault(m => m.Status == BulkStatus.InProgress);
            return (of.Where(m => m.Status == BulkStatus.Completed).Sum(m => m.BookedL15 ?? 0) + (open?.Start is { } start && free.TryGetValue(open.TankId, out var f) && !f.Books ? Math.Max(0, f.Volume - start.VolumeL) : 0), open);
        }
        foreach (var c in _store.Set<VesselCall>().Where(c => c.Status == VesselCallStatus.Announced || c.Status == VesselCallStatus.Accepted || c.Status == VesselCallStatus.Berthed).ToList())
            foreach (var cargo in c.Cargo.Where(g => g.Direction == TransactionDirection.Receipt && !g.Closed))
            { var (done, open) = Received(BulkSource.Vessel, c.Id, cargo.Line); wanted.Add((open?.TankId, cargo.MaterialId, $"pretovar broda {c.Number}", c.EtaUtc, cargo.NominatedL15 - done, open is not null)); }
        foreach (var b in _store.Set<PipelineBatch>().Where(b => b.Direction == TransactionDirection.Receipt && (b.Status == BatchStatus.Planned || b.Status == BatchStatus.InProgress)).ToList())
        { var (done, open) = Received(BulkSource.Pipeline, b.Id, null); wanted.Add((open?.TankId ?? b.TankId, b.MaterialId, $"pretovar cevovodom {b.Number}", b.PlannedUtc, b.NominatedL15 - done, open is not null)); }
        foreach (var t in _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.Created || t.Status == TransferStatus.InProgress).ToList())
            wanted.Add((t.DestinationTankId, null, $"prepumpavanje {t.Number}", t.StartedUtc ?? t.CreatedUtc, t.OrderedQuantity - Since(t.DestinationTankId, t.DestinationStart), t.Status == TransferStatus.InProgress));
        foreach (var r in _store.Set<AdditiveReceipt>().Where(r => r.Status == TransferStatus.Created || r.Status == TransferStatus.InProgress).ToList())
            wanted.Add((r.TankId, null, $"prijem aditiva po nalogu {r.Number}", r.CreatedUtc, r.DeclaredVolumeL - Since(r.TankId, r.Start), r.Status == TransferStatus.InProgress));
        decimal Since(int tank, TankMeasurement? start) => start is not null && free.TryGetValue(tank, out var f) && !f.Books ? Math.Max(0, f.Volume - start.VolumeL) : 0;

        var used = new Dictionary<int, decimal>(); var result = new List<TankFit>();
        foreach (var w in wanted.Where(w => w.Amount > 0).OrderByDescending(w => w.Running).ThenBy(w => w.When ?? DateTime.MaxValue))
        {
            if (w.Tank is { } id)
            {
                if (!free.TryGetValue(id, out var f)) continue;
                var total = used[id] = used.GetValueOrDefault(id) + w.Amount;
                result.Add(new(id, tanks[id].Name, w.Name, w.When, Math.Round(w.Amount, 0), Math.Round(f.Free, 0), Math.Round(Math.Max(0, total - f.Free), 0), w.Amount <= f.Free, w.Running, f.Books));
            }
            else
            {
                var fits = free.Where(x => tanks[x.Key].MaterialId == w.Material).ToList(); var room = fits.Sum(x => x.Value.Free);
                result.Add(new(null, null, w.Name, w.When, Math.Round(w.Amount, 0), Math.Round(room, 0), Math.Round(Math.Max(0, w.Amount - room), 0), false, w.Running, fits.Any(x => x.Value.Books)));
            }
        }
        return result;
    }

    // ---------- Spajanje alarma u događaj ----------
    /// <summary>Alarmi koji traju ili čekaju potvrdu. Spajaju se isti rezervoar, ista operacija, istovremeni gubitak merenja i istovremeno suprotno kretanje iste robe.</summary>
    public List<TankEvent> Events()
    {
        var now = _journal.Now; var alarms = _store.Set<TankAlarm>().Where(a => a.ClearedUtc == null || a.AckUtc == null).OrderBy(a => a.RaisedUtc).ThenBy(a => a.Id).ToList(); if (alarms.Count == 0) return new();
        var tanks = _store.Set<Tank>().ToList().ToDictionary(t => t.Id); var group = Enumerable.Range(0, alarms.Count).ToArray();
        int Root(int i) => group[i] == i ? i : group[i] = Root(group[i]);
        for (var i = 0; i < alarms.Count; i++) for (var j = i + 1; j < alarms.Count; j++) if (Related(alarms[i], alarms[j], tanks)) group[Root(j)] = Root(i);
        return alarms.Select((a, i) => (a, root: Root(i))).GroupBy(x => x.root).Select(g => Event(g.Select(x => x.a).ToList(), tanks, now)).OrderBy(e => e.Shelved).ThenByDescending(e => e.Waiting).ThenBy(e => e.Priority).ThenByDescending(e => e.SinceUtc).ToList();
    }
    private static bool Related(TankAlarm a, TankAlarm b, Dictionary<int, Tank> tanks)
    {
        var near = (a.RaisedUtc - b.RaisedUtc).Duration();
        // Stari nepotvrđen alarm istog rezervoara ne pripada novom događaju ako je prestao pre nego što je ovaj nastao.
        if (a.TankId == b.TankId) return near <= TimeSpan.FromMinutes(30) || (a.ClearedUtc is null || a.ClearedUtc >= b.RaisedUtc) && (b.ClearedUtc is null || b.ClearedUtc >= a.RaisedUtc);
        if (a.Operation is not null && a.Operation == b.Operation) return true;
        if (a.Kind == TankAlarmKind.MeasurementLost && b.Kind == TankAlarmKind.MeasurementLost) return near <= TimeSpan.FromMinutes(5);
        return Opposite(a, b) && near <= TimeSpan.FromHours(2) && tanks.GetValueOrDefault(a.TankId)?.MaterialId == tanks.GetValueOrDefault(b.TankId)?.MaterialId;
    }
    private static bool Opposite(TankAlarm a, TankAlarm b) => a.Kind == TankAlarmKind.UnexpectedMove && b.Kind == TankAlarmKind.UnexpectedMove && Math.Sign(a.Value) != Math.Sign(b.Value);

    private TankEvent Event(List<TankAlarm> alarms, Dictionary<int, Tank> tanks, DateTime now)
    {
        string T(TankAlarm a) => tanks.GetValueOrDefault(a.TankId)?.Name ?? "?";
        var (cause, evidence, checks, title) = Explain(alarms, tanks, T, now);
        var loud = alarms.Where(a => !(a.ShelvedUntilUtc > now)).ToList(); var counted = loud.Any(a => a.Active) ? loud.Where(a => a.Active) : alarms;
        return new($"a{alarms.Min(a => a.Id)}", title, counted.Min(a => a.Priority), alarms.Min(a => a.RaisedUtc), loud.Any(a => a.AckUtc is null), loud.Count == 0, cause, evidence, checks, alarms.OrderBy(a => a.Priority).ThenBy(a => a.RaisedUtc).Select(View).ToList());
    }

    private (string Cause, List<string> Evidence, List<string> Checks, string Title) Explain(List<TankAlarm> alarms, Dictionary<int, Tank> tanks, Func<TankAlarm, string> T, DateTime now)
    {
        var evidence = new List<string>(); var checks = new List<string>(); var current = alarms.Any(a => a.Active) ? alarms.Where(a => a.Active).ToList() : alarms;
        var main = current.OrderBy(a => a.Priority).ThenBy(a => a.RaisedUtc).First(); var title = TankWatchText.Alarm(T(main), main); string cause;
        var lost = current.Where(a => a.Kind == TankAlarmKind.MeasurementLost).ToList(); var moves = current.Where(a => a.Kind == TankAlarmKind.UnexpectedMove).ToList();
        void Flow(TankAlarm a)
        {
            if (_state.Tracks.GetValueOrDefault(a.TankId) is not { Error: null } t || TankWatchRules.Flow(t.Recent, now, _book.Settings().FlowMinutes) is not { } f) return;
            evidence.Add($"Rezervoar {T(a)}: sadašnji protok je {TankWatchText.Signed(f)} L/h.");
        }
        if (lost.Count > 1 && lost.Count == current.Count)
        {
            var all = tanks.Values.Count(t => t.InService); title = $"Nema merenja za {lost.Count} rezervoara.";
            cause = "Verovatno je prekinuta veza sa sistemom merenja, a ne kvar pojedinačnih merača."; evidence.Add($"Merenje je nestalo za {lost.Count} od {all} rezervoara u roku od nekoliko minuta."); Detail(lost[0]);
            checks.Add("Proverite vezu sa sistemom merenja i njegovo napajanje."); checks.Add("Dok merenja nema, količine merite ručno pre svakog prijema.");
        }
        else if (moves.Count > 1 && moves.Any(a => moves.Any(b => Opposite(a, b))))
        {
            var down = moves.First(a => a.Value < 0); var up = moves.First(a => a.Value > 0); title = $"Roba verovatno prelazi iz rezervoara {T(down)} u rezervoar {T(up)}.";
            cause = "Jedan rezervoar opada, a drugi sa istom robom raste: verovatno je otvoren ventil između njih."; foreach (var m in moves) evidence.Add(TankWatchText.Alarm(T(m), m));
            checks.Add("Proverite ventile na vezi između ta dva rezervoara."); checks.Add("Ako je prepumpavanje namerno, upišite ga u TMS.");
        }
        else if (main.Kind == TankAlarmKind.MeasurementLost)
        {
            cause = "Verovatno je u kvaru merač ili njegova veza."; var others = tanks.Values.Count(t => t.InService && t.Id != main.TankId && _state.Tracks.GetValueOrDefault(t.Id) is { Error: null, LastOkUtc: not null }); if (others > 0) evidence.Add($"Ostali merači se javljaju: {others}."); Detail(main);
            checks.Add("Izmerite nivo ručno i proverite merač."); 
        }
        else if (main.Kind == TankAlarmKind.MeasurementFrozen)
        {
            cause = main.Operation is null ? "Merač verovatno ne osvežava vrednost." : "Merač verovatno ne osvežava vrednost ili pretovar stoji."; if (main.Operation is not null) evidence.Add($"Operacija u toku: {main.Operation}."); evidence.Add(TankWatchText.Alarm(T(main), main));
            checks.Add("Izmerite nivo ručno i uporedite sa pokazanim."); checks.Add("Dok se ne proveri, ne oslanjajte se na izračunato vreme do punog.");
        }
        else if (moves.Count > 0 && (main.Kind == TankAlarmKind.UnexpectedMove || main.Operation is null))
        {
            var m = moves[0]; var t = _state.Tracks.GetValueOrDefault(m.TankId); var thermal = Thermal(tanks.GetValueOrDefault(m.TankId), t);
            evidence.Add(TankWatchText.Alarm(T(m), m)); if (t?.Move is { } live) evidence.Add($"Od {live.SinceUtc:yyyy-MM-dd HH:mm} UTC promena je {TankWatchText.Signed(live.Change)} L.");
            if (m.Operation is not null) { evidence.Add($"Operacija u toku: {m.Operation}."); cause = "Rezervoar se menja suprotno od operacije: verovatno je otvoren pogrešan ventil ili je smer pogrešan."; checks.Add("Proverite koji su ventili otvoreni i smer pretakanja."); }
            else if (thermal is { } part && Math.Sign(part) == Math.Sign(m.Value) && Math.Abs(part) >= Math.Abs(t!.Move!.Value.Change) * 0.5m)
            { evidence.Add($"Promena temperature objašnjava oko {TankWatchText.Signed(part)} L."); cause = "Promena se uglavnom poklapa sa promenom temperature robe."; checks.Add("Uporedite količinu na 15 °C pre i posle promene."); }
            else if (m.Sudden) { evidence.Add("Gotovo cela promena je nastala između dva merenja."); cause = "Skok odjednom: verovatnija je greška merača ili neupisana operacija nego curenje."; checks.Add("Izmerite nivo ručno i proverite da li je neka operacija ostala neupisana."); }
            else if (m.Value < 0) { evidence.Add("Nema otvorenog utovara, prepumpavanja, broda ni cevovoda za ovaj rezervoar."); cause = "Količina opada bez operacije: sumnja na curenje ili otvoren ventil."; checks.Add("Pregledajte rezervoar, tankvanu i ventile."); checks.Add("Izmerite nivo ručno da potvrdite promenu."); }
            else { evidence.Add("Nema otvorenog prijema za ovaj rezervoar."); cause = "Količina raste bez operacije: sumnja na otvoren ventil ili neupisan prijem."; checks.Add("Proverite ventile i da li je neki prijem počeo bez unosa u TMS."); }
            foreach (var x in current.Where(x => x != m)) evidence.Add(TankWatchText.Alarm(T(x), x));
        }
        else if (main.Kind is TankAlarmKind.TempHigh or TankAlarmKind.TempLow)
        {
            cause = "Temperatura robe je van unetih granica; uzrok se iz podataka ne vidi."; evidence.Add(TankWatchText.Alarm(T(main), main)); checks.Add("Uporedite sa ručnim merenjem temperature i proverite grejanje, ako ga rezervoar ima.");
        }
        else
        {
            var high = TankWatchRules.IsHighSide(main.Kind) || main.Kind == TankAlarmKind.RiseFast; var linked = current.FirstOrDefault(a => a.Operation is not null && (a.OperationDirection == TransactionDirection.Receipt) == high);
            foreach (var x in current.Where(x => x != main || alarms.Count > 1)) evidence.Add(TankWatchText.Alarm(T(x), x)); if (linked is not null) evidence.Add($"Kada je alarm nastao, u toku je bila operacija: {linked.Operation}."); Flow(main);
            cause = main.Kind switch
            {
                TankAlarmKind.RiseFast or TankAlarmKind.FallFast => linked is null ? "Protok je veći od unete granice, a odgovarajuća operacija nije otvorena." : "Protok operacije je veći od unete granice.",
                _ when high => linked is null ? "Količina je iznad granice, a prijem nije otvoren: verovatno je ostala od ranijeg prijema ili je granica niska." : "Rezervoar se puni prijemom koji je u toku.",
                _ => linked is null ? "Zaliha je ispod granice, a otprema nije otvorena: verovatno je potrošena ranijim izdavanjem." : "Rezervoar se prazni otpremom koja je u toku."
            };
            if (main.Kind is TankAlarmKind.RiseFast or TankAlarmKind.FallFast) checks.Add("Proverite protok na pumpi i ventilima.");
            else if (high)
            {
                if (Fits().FirstOrDefault(f => f.TankId == main.TankId && f.OverL > 0) is { } over) evidence.Add(TankWatchText.Fit(over));
                checks.Add(linked is null ? "Proverite nivo na licu mesta i ne najavljujte nov prijem u ovaj rezervoar." : "Proverite nivo na licu mesta i po potrebi zaustavite prijem na opremi."); checks.Add("Pripremite drugi rezervoar za ostatak robe.");
            }
            else checks.Add("Proverite da li zaliha pokriva današnje utovare i da li je prijem najavljen.");
        }
        return (cause, evidence.Distinct().ToList(), checks, title);

        void Detail(TankAlarm a) { if (a.Detail is { Length: > 0 } d) evidence.Add($"Odgovor sistema merenja: {d}"); }
    }

    /// <summary>Koliko bi se količina promenila samo od temperature, iz gustine na 15 °C. Prazno kada podataka nema.</summary>
    private decimal? Thermal(Tank? tank, TankWatchState.Track? t)
    {
        if (tank is null || t?.Move is null || t.MoveTempFrom is not { } from || t.Recent.Count == 0 || t.Density15 <= 0 || _store.Find<Material>(tank.MaterialId) is not { } material) return null;
        var p = t.Recent[^1]; var alpha = Expansion.Alpha(material.Group, t.Density15); var change = p.VolumeL - p.VolumeL * Expansion.Factor(alpha, p.TemperatureC) / Expansion.Factor(alpha, from);
        return Math.Round(change, 0);
    }
}
