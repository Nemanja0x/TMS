using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum OverfillTestState { None, Valid, DueSoon, Overdue, Failed }
public record OverfillTestStatus(int TankId, string Tank, OverfillTest? Last, OverfillTestState State, int? DaysLeft);
public record AlarmRepeat(int TankId, string Tank, TankAlarmKind Kind, int Count);
public record AlarmMonth(DateTime FromUtc, DateTime ToUtc, int Count, int Repeats, int Acknowledged, int Waiting, decimal? AverageAckMinutes, decimal? LongestAckMinutes, decimal? AverageActiveMinutes, int Shelved,
    Dictionary<AlarmPriority, int> ByPriority, List<AlarmRepeat> MostFrequent);

/// <summary>Kada rezervoar u kritičnom stanju ne sme da dobije novo odobrenje. Podrazumevano isključeno.</summary>
public static class TankGuard
{
    /// <summary>TMS uskraćuje samo svoje odobrenje. Ventile i pumpe zaustavlja automatika, i to bez TMS-a.</summary>
    public static void EnsureAllowed(ITmsStore store, Tank tank)
    {
        if (store.Set<TankWatchSettings>().OrderBy(x => x.Id).FirstOrDefault() is not { BlockCritical: true }) return;
        if (store.Set<TankAlarm>().Any(a => a.TankId == tank.Id && a.ClearedUtc == null && a.Kind == TankAlarmKind.Critical))
            throw TmsException.Conflict($"Rezervoar {tank.Name} je u kritičnom stanju. TMS ne odobrava nova točenja dok alarm traje.");
    }
}

/// <summary>Ono što ljudi unose i čitaju: granice, podešavanja, probe zaštite, istorija alarma i mesečni pregled.</summary>
public class TankWatchBook
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly TerminalService _terminal;
    public TankWatchBook(ITmsStore store, Journal journal, Audit audit, TerminalService terminal) { _store = store; _journal = journal; _audit = audit; _terminal = terminal; }

    // ----- Podešavanja -----
    public TankWatchSettings Settings() => _store.Set<TankWatchSettings>().OrderBy(x => x.Id).FirstOrDefault() ?? new();
    /// <summary>Provera bez čuvanja; koristi je i predlog koji čeka odobrenje, da neispravna izmena ne bi čekala.</summary>
    public void Check(TankWatchSettings x)
    {
        Range(x.SampleSeconds, 5, 300, "Čitanje merača (s)"); Range(x.StaleMinutes, 1, 120, "Merenje zastareva posle (min)"); Range(x.FlowMinutes, 1, 60, "Protok iz poslednjih (min)");
        Range(x.IdleHours, 1, 48, "Vreme za neočekivano kretanje (h)"); Range(x.SettleMinutes, 0, 240, "Smirivanje posle operacije (min)"); Range(x.FrozenMinutes, 0, 240, "Zamrznuto merenje tokom operacije (min)");
        Range(x.FrozenIdleHours, 0, 168, "Zamrznuto merenje u miru (h)"); Range(x.MaxShelveHours, 1, 72, "Najduže utišavanje (h)"); Range(x.FloodCount, 1, 200, "Poplava alarma (broj)"); Range(x.FloodMinutes, 1, 120, "Poplava alarma (min)");
        Range(x.RemindMinutes, 0, 1440, "Ponovno obaveštenje (min)"); Range(x.TestWarnDays, 0, 365, "Najava roka probe (dana)");
        if (x.FlowMinutes * 60 < x.SampleSeconds * 2) throw new TmsException("U vreme za računanje protoka moraju da stanu bar dva čitanja merača.");
        if (x.StaleMinutes * 60 < x.SampleSeconds * 2) throw new TmsException("Merenje ne može da zastari pre drugog čitanja merača.");
        Guard.Positive(x.MinFlowLph, "Najmanji protok (L/h)"); Guard.Positive(x.IdleThresholdL, "Prag za neočekivano kretanje (L)");
        x.Priorities = x.Priorities.GroupBy(p => p.Kind).Select(g => g.Last()).Where(p => p.Priority != TankWatchRules.DefaultPriority(p.Kind)).ToList();
        if (x.Priorities.Any(p => p.Kind == TankAlarmKind.Critical)) throw new TmsException("Kritičan alarm ostaje kritičan; njegov prioritet se ne menja.");
        Fresh(_store.Set<TankWatchSettings>().OrderBy(s => s.Id).FirstOrDefault(), x);
    }
    public TankWatchSettings SaveSettings(TankWatchSettings x)
    {
        Check(x);
        Put(_store.Set<TankWatchSettings>().OrderBy(s => s.Id).FirstOrDefault(), x);
        _journal.Write(LogCategory.Operator, "Izmenjena podešavanja nadzora rezervoara.");
        return Settings();
    }
    private static void Range(int value, int min, int max, string field) { if (value < min || value > max) throw new TmsException($"Polje '{field}' mora biti od {min} do {max}."); }
    private static void Fresh<T>(T? old, T x) where T : Entity { if (old is null) return; Concurrency.Require(x.Version); Concurrency.Check(old, x.Version); }
    private void Put<T>(T? old, T x) where T : Entity
    {
        if (old is null) { x.Id = 0; _store.Add(x); _audit.Created(x); return; }
        Fresh(old, x); x.Id = old.Id;
        var changes = Audit.Diff(old, x); _store.Update(x); _audit.Updated(_store.Get<T>(old.Id), changes);
    }

    // ----- Granice -----
    public List<TankLimits> Limits() => _store.Set<TankLimits>().ToList();
    public Tank Check(TankLimits x)
    {
        var tank = _store.Get<Tank>(x.TankId); x.Note = string.IsNullOrWhiteSpace(x.Note) ? null : x.Note.Trim();
        var problems = TankWatchRules.Problems(x, tank.CapacityL); if (problems.Count > 0) throw new TmsException("Granice nisu ispravne.", 400, problems);
        Fresh(_store.Set<TankLimits>().FirstOrDefault(l => l.TankId == tank.Id), x); return tank;
    }
    public TankLimits SaveLimits(int tankId, TankLimits x)
    {
        x.TankId = tankId; var tank = Check(x);
        Put(_store.Set<TankLimits>().FirstOrDefault(l => l.TankId == tankId), x);
        _journal.Write(LogCategory.Operator, $"Izmenjene granice za alarme, rezervoar {tank.Name}.");
        return _store.Set<TankLimits>().First(l => l.TankId == tankId);
    }

    // ----- Probe zaštite od prepunjavanja -----
    private DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));
    public List<OverfillTest> Tests() => _store.Set<OverfillTest>().ToList().OrderByDescending(t => t.DoneOn).ThenByDescending(t => t.Id).ToList();
    public OverfillTest AddTest(OverfillTest x)
    {
        var tank = _store.Get<Tank>(x.TankId); Guard.Required(x.DoneBy, "Ko je probao");
        if (x.DoneOn == default) throw new TmsException("Datum probe je obavezan."); if (x.DoneOn > Today) throw new TmsException("Datum probe ne može biti u budućnosti.");
        if (x.NextDue is { } due && due <= x.DoneOn) throw new TmsException("Sledeći rok mora biti posle datuma probe.");
        if (x.Result == OverfillTestResult.Failed && string.IsNullOrWhiteSpace(x.Note)) throw new TmsException("Za probu koja nije prošla upišite šta je nađeno.");
        x.DoneBy = x.DoneBy.Trim(); x.Device = string.IsNullOrWhiteSpace(x.Device) ? null : x.Device.Trim(); x.Note = string.IsNullOrWhiteSpace(x.Note) ? null : x.Note.Trim();
        x.Id = 0; _store.Add(x); _audit.Created(x);
        _journal.Write(LogCategory.Operator, x.Result == OverfillTestResult.Passed ? $"Upisana proba zaštite od prepunjavanja, rezervoar {tank.Name}: prošla." : $"Upisana proba zaštite od prepunjavanja, rezervoar {tank.Name}: nije prošla.");
        return x;
    }
    /// <summary>Samo pogrešno upisana proba; brisanje ostaje u istoriji izmena.</summary>
    public void DeleteTest(int id)
    {
        var x = _store.Get<OverfillTest>(id); _audit.Deleted(x); _store.Remove(x);
        _journal.Write(LogCategory.Operator, $"Obrisan zapis o probi zaštite od prepunjavanja, rezervoar {_store.Find<Tank>(x.TankId)?.Name ?? "?"}.");
    }
    public List<OverfillTestStatus> TestStates()
    {
        var last = Tests().GroupBy(t => t.TankId).ToDictionary(g => g.Key, g => g.First()); var today = Today; var warn = Settings().TestWarnDays;
        return _store.Set<Tank>().Where(t => t.InService).OrderBy(t => t.Id).ToList().Select(t =>
        {
            var x = last.GetValueOrDefault(t.Id); var left = x?.NextDue is { } due ? due.DayNumber - today.DayNumber : (int?)null;
            var state = x is null ? OverfillTestState.None : x.Result == OverfillTestResult.Failed ? OverfillTestState.Failed : left < 0 ? OverfillTestState.Overdue : left <= warn ? OverfillTestState.DueSoon : OverfillTestState.Valid;
            return new OverfillTestStatus(t.Id, t.Name, x, state, left);
        }).ToList();
    }

    // ----- Istorija -----
    public List<TankAlarm> History(int? tankId, TankAlarmKind? kind, DateTime? from, DateTime? to, int take = 200)
    {
        var q = _store.Set<TankAlarm>().AsQueryable();
        if (tankId is { } t) q = q.Where(a => a.TankId == t); if (kind is { } k) q = q.Where(a => a.Kind == k); if (from is { } f) q = q.Where(a => a.RaisedUtc >= f); if (to is { } u) q = q.Where(a => a.RaisedUtc < u);
        return q.OrderByDescending(a => a.RaisedUtc).ThenByDescending(a => a.Id).Take(Math.Clamp(take, 1, 1000)).ToList();
    }
    /// <param name="month">Oblik YYYY-MM po vremenu terminala; prazno: tekući mesec.</param>
    public AlarmMonth Month(string? month)
    {
        var now = _journal.Now; var local = _terminal.ToLocal(now); var first = new DateTime(local.Year, local.Month, 1);
        if (!string.IsNullOrWhiteSpace(month) && !DateTime.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out first)) throw new TmsException("Mesec se zadaje u obliku GGGG-MM.");
        DateTime from = _terminal.ToUtc(first), to = _terminal.ToUtc(first.AddMonths(1));
        var list = _store.Set<TankAlarm>().Where(a => a.RaisedUtc >= from && a.RaisedUtc < to).ToList(); var names = _store.Set<Tank>().ToList().ToDictionary(t => t.Id, t => t.Name);
        // Alarm bez potvrde ulazi u prosek onim što je do sada čekao; inače bi zanemareni alarmi popravljali prosek.
        var waits = list.Select(a => (decimal)((a.AckUtc ?? now) - a.RaisedUtc).TotalMinutes).ToList(); var lasted = list.Select(a => (decimal)((a.ClearedUtc ?? now) - a.RaisedUtc).TotalMinutes).ToList();
        return new(from, to, list.Count, list.Sum(a => a.Repeats), list.Count(a => a.AckUtc is not null), list.Count(a => a.AckUtc is null), waits.Count == 0 ? null : Math.Round(waits.Average(), 1), waits.Count == 0 ? null : Math.Round(waits.Max(), 1),
            lasted.Count == 0 ? null : Math.Round(lasted.Average(), 1), list.Count(a => a.ShelvedUtc is not null), list.GroupBy(a => a.Priority).ToDictionary(g => g.Key, g => g.Count()),
            list.GroupBy(a => (a.TankId, a.Kind)).Select(g => new AlarmRepeat(g.Key.TankId, names.GetValueOrDefault(g.Key.TankId, "?"), g.Key.Kind, g.Sum(a => 1 + a.Repeats))).OrderByDescending(r => r.Count).ThenBy(r => r.TankId).ThenBy(r => r.Kind).Take(10).ToList());
    }
}
