using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum WeaknessKind { Flow, Interruptions, Calibration, Balance, Device, RepeatedFaults, FailedCheck }
/// <summary>Upozorenje da oprema slabi, sa brojevima iz kojih je nastalo. Ništa ne menja dok čovek ne prihvati predlog naloga.</summary>
public record WeaknessSignal(string Key, WeaknessKind Kind, AssetKind AssetKind, int? TargetId, int? AssetId, string AssetName, string Title, List<string> Evidence, string Advice);
public record AcceptSignal(string Key, string? Title, string? AssignedTo, DateOnly? DueOn, bool OutOfService);
public record DismissSignal(string Key, string? Reason, int? Days);

/// <summary>Poslednji proračun, da „Traži pažnju“ ne čita točenja pri svakom pitanju.</summary>
public sealed class WeaknessCache { public (DateTime AtUtc, List<WeaknessSignal> Signals)? Last { get; set; } }

/// <summary>Traži znake slabljenja u podacima koji već postoje: točenja, baždarenja, bilans, uređaji i raniji nalozi. Računa po pravilima, bez AI modela.</summary>
public class WeaknessService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly MaintenanceService _maintenance; private readonly EquipmentService _equipment; private readonly TerminalService _terminal; private readonly WeaknessCache _cache;
    public WeaknessService(ITmsStore store, Journal journal, Audit audit, MaintenanceService maintenance, EquipmentService equipment, TerminalService terminal, WeaknessCache cache) { _store = store; _journal = journal; _audit = audit; _maintenance = maintenance; _equipment = equipment; _terminal = terminal; _cache = cache; }

    private const int MaxLoads = 2000;
    private static string N(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
    private string Day(DateTime utc) => _terminal.ToLocal(utc).ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture);

    /// <param name="cached">Dozvoljen je proračun star do pet minuta. Šta je već rešeno gleda se uvek iznova.</param>
    public List<WeaknessSignal> Signals(bool cached = false)
    {
        var now = _journal.Now; List<WeaknessSignal> all;
        if (cached && _cache.Last is { } last && now >= last.AtUtc && now - last.AtUtc < TimeSpan.FromMinutes(5)) all = last.Signals; else { all = Compute(now); _cache.Last = (now, all); }
        var open = _maintenance.OpenOrders().Where(o => o.SignalKey is not null).Select(o => o.SignalKey!).ToHashSet();
        var quiet = _store.Set<WeaknessDecision>().Where(d => !d.Accepted && d.QuietUntilUtc > now).Select(d => d.SignalKey).ToList().ToHashSet();
        return all.Where(s => !open.Contains(s.Key) && !quiet.Contains(s.Key)).ToList();
    }

    private List<WeaknessSignal> Compute(DateTime now)
    {
        var set = _maintenance.Settings(); var list = new List<WeaknessSignal>(); var assets = _store.Set<MaintenanceAsset>().ToList(); var byId = assets.ToDictionary(a => a.Id);
        var closed = _store.Set<WorkOrder>().Where(o => o.Status == WorkOrderStatus.Closed && o.ClosedUtc > now.AddDays(-400)).ToList();
        int? Asset(AssetKind k, int id) => assets.FirstOrDefault(a => a.Kind == k && a.TargetId == id)?.Id;
        // Posle zatvorenog naloga za tu opremu gledaju se samo novi podaci.
        DateTime? Since(string key, AssetKind k, int id) => closed.Where(o => o.SignalKey == key || byId.GetValueOrDefault(o.AssetId) is { } a && a.Kind == k && a.TargetId == id).Max(o => o.ClosedUtc);

        foreach (var arm in _store.Set<Arm>().OrderBy(a => a.Id).ToList())
        {
            var from = now.AddDays(-120);
            var loads = _store.Set<Transaction>().Where(t => t.ArmId == arm.Id && !t.Manual && !t.Reversed && t.EndedUtc > from).OrderByDescending(t => t.EndedUtc).Take(MaxLoads).Select(t => new { t.StartedUtc, t.EndedUtc, t.GrossVolumeL, t.CompletedNormally, t.FaultText }).ToList()
                .Select(t => new LoadSample(t.EndedUtc, t.GrossVolumeL, (decimal)(t.EndedUtc - t.StartedUtc).TotalMinutes, t.CompletedNormally, t.FaultText)).ToList(); if (loads.Count == 0) continue;
            var key = $"flow:{arm.Id}";
            if (WeaknessRules.Flow(loads, set.FlowLoads, set.FlowDropPercent, Since(key, AssetKind.Arm, arm.Id)) is { } f)
                list.Add(new(key, WeaknessKind.Flow, AssetKind.Arm, arm.Id, Asset(AssetKind.Arm, arm.Id), arm.Name, $"{arm.Name}: protok je pao za {N(f.DropPercent)} %",
                    new() { $"Poslednjih {f.RecentLoads} točenja: {N(f.RecentLpm)} L/min; prethodnih {f.EarlierLoads}: {N(f.EarlierLpm)} L/min (srednja vrednost)." }, "Čest uzrok je zaprljan filter, slaba pumpa ili ventil koji se ne otvara do kraja. Pregledajte ruku i filter."));
            key = $"stop:{arm.Id}"; var since = Since(key, AssetKind.Arm, arm.Id); var month = now.AddDays(-30);
            if (WeaknessRules.Interrupted(loads, set.Interruptions, since > month ? since.Value : month) is { } i)
            {
                var evidence = new List<string> { $"Prekinuto je {i.Count} od {i.Loads} točenja u poslednjih 30 dana." }; if (i.Fault is not null) evidence.Add($"Najčešći razlog, {i.FaultCount} puta: {i.Fault}");
                list.Add(new(key, WeaknessKind.Interruptions, AssetKind.Arm, arm.Id, Asset(AssetKind.Arm, arm.Id), arm.Name, $"{arm.Name}: točenja se često prekidaju", evidence, "Pregledajte ruku, uzemljenje i vezu sa računarom protoka prema razlogu koji se ponavlja."));
            }
        }
        foreach (var m in _store.Set<Meter>().Where(m => m.Active).ToList())
        {
            var last = _store.Set<MeterCalibration>().Where(c => c.MeterId == m.Id).OrderByDescending(c => c.AtUtc).Take(2).ToList(); var key = $"meter:{m.Id}"; if (last.Count == 0 || Since(key, AssetKind.Meter, m.Id) > last[0].AtUtc) continue;
            if (!WeaknessRules.Drifts(last.Count > 1 ? last[1].ErrorPercent : 0, last[0].ErrorPercent, m.AllowedErrorPercent, last[0].Passed)) continue;
            var evidence = new List<string> { $"Baždarenje {Day(last[0].AtUtc)}: greška {N(last[0].ErrorPercent)} %, dozvoljeno {N(m.AllowedErrorPercent)} %." }; if (last.Count > 1) evidence.Add($"Prethodno baždarenje {Day(last[1].AtUtc)}: greška {N(last[1].ErrorPercent)} %.");
            list.Add(new(key, WeaknessKind.Calibration, AssetKind.Meter, m.Id, Asset(AssetKind.Meter, m.Id), m.Name, last[0].Passed ? $"{m.Name}: greška merila raste" : $"{m.Name}: poslednje baždarenje nije uspelo", evidence, "Pregledajte merilo i razmislite o ranijem baždarenju."));
        }
        var days = DateOnly.FromDateTime(_terminal.ToLocal(now)).AddDays(-14);
        foreach (var g in _store.Set<DailyBalance>().Where(b => b.Day >= days && b.Status == BalanceStatus.Exceeded).ToList().GroupBy(b => b.TankId))
        {
            var key = $"tank:{g.Key}"; var since = Since(key, AssetKind.Tank, g.Key); var bad = g.Where(b => since is null || b.Day > DateOnly.FromDateTime(_terminal.ToLocal(since.Value))).OrderBy(b => b.Day).ToList(); if (bad.Count < set.BalanceDays || _store.Find<Tank>(g.Key) is not { } tank) continue;
            list.Add(new(key, WeaknessKind.Balance, AssetKind.Tank, tank.Id, Asset(AssetKind.Tank, tank.Id), tank.Name, $"{tank.Name}: razlika u bilansu se ponavlja",
                bad.TakeLast(5).Select(b => $"{b.Day:dd.MM.yyyy.}: razlika {N(b.Difference ?? 0)} L, dozvoljeno {N(b.Allowed)} L.").ToList(), "Proverite merenje nivoa, ventile i spojeve. Ako je stalno manjak, najpre isključite curenje."));
        }
        foreach (var v in _equipment.Overview().Where(v => v.Equipment.Active && v.State is { Online: false, SinceUtc: { } since } && now - since > TimeSpan.FromMinutes(30)))
        {
            var key = $"device:{v.Equipment.Id}"; var evidence = new List<string> { $"Ne javlja se od {_terminal.ToLocal(v.State!.SinceUtc!.Value).ToString("dd.MM.yyyy. HH:mm", CultureInfo.InvariantCulture)}." }; if (v.State.Error is { Length: > 0 } error) evidence.Add(error);
            list.Add(new(key, WeaknessKind.Device, AssetKind.Device, v.Equipment.Id, Asset(AssetKind.Device, v.Equipment.Id), v.Equipment.Name, $"{v.Equipment.Name}: uređaj se ne javlja", evidence, "Proverite napajanje, mrežu i adresu uređaja."));
        }
        var quarter = now.AddDays(-90);
        foreach (var g in _store.Set<WorkOrder>().Where(o => o.Kind == WorkOrderKind.Fault && o.Status != WorkOrderStatus.Cancelled && o.ReportedUtc > quarter).ToList().GroupBy(o => o.AssetId))
        {
            var key = $"faults:{g.Key}"; var since = closed.Where(o => o.SignalKey == key).Max(o => o.ClosedUtc); var bad = g.Where(o => (since is null || o.ReportedUtc > since) && o.SignalKey != key).OrderBy(o => o.Id).ToList();
            if (bad.Count < set.RepeatedFaults || !byId.TryGetValue(g.Key, out var a) || !a.Active) continue;
            list.Add(new(key, WeaknessKind.RepeatedFaults, a.Kind, a.TargetId, a.Id, a.Name, $"{a.Name}: {bad.Count} kvarova za 90 dana", bad.TakeLast(5).Select(o => $"{o.Number}, {Day(o.ReportedUtc)}: {o.Title}").ToList(), "Ista oprema se vraća na popravku. Potražite zajednički uzrok ili planirajte zamenu."));
        }
        var half = now.AddDays(-180); var resolved = _store.Set<WorkOrder>().Where(o => o.SignalKey != null && o.Status != WorkOrderStatus.Cancelled).Select(o => o.SignalKey!).ToList().ToHashSet();
        foreach (var o in closed.Where(o => o.Kind == WorkOrderKind.Inspection && o.ClosedUtc > half && o.Checks.Any(c => c.Ok == false)))
        {
            var key = $"check:{o.Id}"; if (resolved.Contains(key) || !byId.TryGetValue(o.AssetId, out var a) || !a.Active) continue;
            list.Add(new(key, WeaknessKind.FailedCheck, a.Kind, a.TargetId, a.Id, a.Name, $"{a.Name}: pregled {o.Number} je našao neispravnosti", o.Checks.Where(c => c.Ok == false).Select(c => c.Note is null ? $"Neispravno: {c.Text}" : $"Neispravno: {c.Text} ({c.Note})").ToList(), "Otvorite nalog za popravku onoga što je na pregledu nađeno."));
        }
        return list;
    }

    private WeaknessSignal Get(string? key) => Signals().FirstOrDefault(s => s.Key == key) ?? throw TmsException.Conflict("Ovo upozorenje više ne važi ili je već rešeno.");
    /// <summary>Čovek je prihvatio predlog: nalog nastaje kroz istu službu i iste provere kao ručno otvoren.</summary>
    public WorkOrderResult Accept(AcceptSignal input)
    {
        var s = Get(input.Key); var r = _maintenance.Open(new(s.AssetId, s.AssetKind, s.TargetId, s.Kind is WeaknessKind.Device ? WorkOrderKind.Fault : WorkOrderKind.Repair, string.IsNullOrWhiteSpace(input.Title) ? s.Title : input.Title, null, input.AssignedTo, input.DueOn, input.OutOfService, s.Key), s.Evidence);
        _store.Add(new WeaknessDecision { SignalKey = s.Key, Accepted = true, WorkOrderId = r.Order.Id, AtUtc = _journal.Now, DecidedBy = _journal.Operator }); return r;
    }
    public void Dismiss(DismissSignal input)
    {
        var s = Get(input.Key); Guard.Required(input.Reason, "Razlog"); if (input.Days is < 1 or > 365) throw new TmsException("Upozorenje može da miruje od 1 do 365 dana.");
        var d = _store.Add(new WeaknessDecision { SignalKey = s.Key, Reason = input.Reason!.Trim(), QuietUntilUtc = _journal.Now.AddDays(input.Days ?? 30), AtUtc = _journal.Now, DecidedBy = _journal.Operator }); _audit.Created(d);
        _journal.Write(LogCategory.Operator, $"Odbijeno upozorenje „{s.Title}“. Razlog: {d.Reason}");
    }
}
