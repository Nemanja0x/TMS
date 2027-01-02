using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tms.Domain;
using Tms.Domain.Planning;

namespace Tms.Application;

public record PlanDelay(PlanSource Source, int SourceId, decimal Hours);
/// <param name="DemandPercent">Promena potražnje u %, npr. 15 ili -10.</param>
public record WhatIfInput(List<PlanDelay>? Delays, List<int>? TanksOut, List<int>? ArmsOut, List<int>? BaysOut, decimal DemandPercent);
public record WhatIfView(PlanComparison Difference, PlanResult Plan);
/// <param name="AverageErrorL">Prosečno odstupanje prognoze od stvarne otpreme, u litrima.</param>
/// <param name="ErrorPercent">Isto, u % stvarne otpreme.</param>
/// <param name="BiasPercent">Da li prognoza stalno preteruje (plus) ili potcenjuje (minus).</param>
/// <param name="InRangePercent">Koliko često je stvarna otprema bila u rasponu.</param>
/// <param name="Trials">Koliko od tih poređenja je proba unazad.</param>
public record PlanAccuracy(int MaterialId, string Name, int DaysAhead, int Count, int Trials, decimal AverageErrorL, decimal? ErrorPercent, decimal? BiasPercent, decimal InRangePercent);
public record PlanAccuracyDay(DateOnly Day, decimal ActualL, decimal ExpectedL, decimal LowL, decimal HighL, bool Trial);
public record PlanAccuracyView(List<PlanAccuracy> Goods, Dictionary<int, List<PlanAccuracyDay>> Days);
public record PlanTaskDecision(int Version, string Key, string? Note);

/// <summary>Stanje ponavljanja računa; živi koliko i servis.</summary>
public class PlanningClock { public DateTime NextUtc { get; set; } public string? LastError { get; set; } }

/// <summary>
/// Planiranje unapred: skuplja istoriju, računa prognozu i plan, čuva ih i prati koliko su prognoze bile tačne.
/// Ekran i „Traži pažnju“ čitaju sačuvan plan. „Šta ako“ računa nad kopijom i ništa ne upisuje.
/// </summary>
public class PlanningService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly PlanBuilder _builder; private readonly DayPlanner _planner; private readonly PlanningClock _clock;
    private readonly IOperatorContext _op; private readonly TransferService _transfers; private readonly AppointmentService _appointments; private readonly PipelineService _pipelines;
    public PlanningService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, PlanBuilder builder, DayPlanner planner, PlanningClock clock, IOperatorContext op, TransferService transfers, AppointmentService appointments, PipelineService pipelines)
    { _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; _builder = builder; _planner = planner; _clock = clock; _op = op; _transfers = transfers; _appointments = appointments; _pipelines = pipelines; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };
    public const int RecheckDays = 7, TrialDays = 42; public static readonly int[] Leads = { 1, 7, 14 };

    // ----- Podešavanja -----
    public PlanningSettings Settings() => _builder.Settings();
    public PlanningSettings Save(PlanningSettings s)
    {
        void Range(decimal v, decimal min, decimal max, string field) { if (v < min || v > max) throw new TmsException($"Polje '{field}' mora biti od {min:0} do {max:0}."); }
        Range(s.HorizonDays, 14, PlanBuilder.MaxHorizon, "Dana unapred"); Range(s.HistoryDays, 28, 1100, "Dana istorije"); Range(s.RecalculateMinutes, 5, 1440, "Ponovni račun, min"); Range(s.SafetyDays, 0, 60, "Sigurnosna zaliha, dana"); Range(s.CoverDays, 1, 90, "Porudžbina pokriva, dana");
        Range(s.ServiceMinutes, 5, 480, "Vozilo na ostrvu, min"); Range(s.RailHours, 1, 96, "Pretakanje kompozicije, h"); Range(s.TransferM3h, 1, 5000, "Protok prepumpavanja, m3/h"); if (s.PeoplePerDay is { } p) Range(p, 1, 500, "Ljudi na dan"); if (s.VehiclesPerPerson is { } v) Range(v, 1, 500, "Vozila po čoveku");
        var old = _store.Set<PlanningSettings>().OrderBy(x => x.Id).FirstOrDefault(); PlanningSettings saved;
        if (old is null) { s.Id = 0; saved = _store.Add(s); _audit.Created(saved); } else { Concurrency.Check(old, s.Version); s.Id = old.Id; var changes = Audit.Diff(old, s); _store.Update(s); saved = _store.Get<PlanningSettings>(old.Id); _audit.Updated(saved, changes); }
        _journal.Write(LogCategory.Operator, "Izmenjena su podešavanja plana."); Recalculate(); return saved;
    }
    public List<PlanningSupplyRule> Rules() => _store.Set<PlanningSupplyRule>().OrderBy(r => r.MaterialId).ToList();
    public PlanningSupplyRule Save(PlanningSupplyRule r)
    {
        var material = _store.Get<Material>(r.MaterialId); if (r.LeadDays is < 0 or > 50) throw new TmsException("Rok isporuke mora biti od 0 do 50 dana."); if (r.SafetyStockL < 0) throw new TmsException("Sigurnosna zaliha ne može biti negativna."); if (r.LotL is <= 0) throw new TmsException("Količina jedne isporuke mora biti veća od nule.");
        var old = _store.Set<PlanningSupplyRule>().FirstOrDefault(x => x.MaterialId == r.MaterialId); PlanningSupplyRule saved;
        if (old is null) { r.Id = 0; saved = _store.Add(r); _audit.Created(saved); } else { if (r.Version != old.Version) throw Concurrency.Stale(old); r.Id = old.Id; var changes = Audit.Diff(old, r); _store.Update(r); saved = _store.Get<PlanningSupplyRule>(old.Id); _audit.Updated(saved, changes); }
        _journal.Write(LogCategory.Operator, $"Izmenjena je nabavka robe {material.Name}."); Recalculate(); return saved;
    }

    // ----- Račun -----
    /// <summary>Poslednji sačuvan plan; prazno dok nije izračunat nijednom.</summary>
    public PlanResult? Current() => _store.Set<PlanningRun>().OrderBy(r => r.Id).FirstOrDefault() is { Payload.Length: > 0 } run ? JsonSerializer.Deserialize<PlanResult>(run.Payload, Json) : null;
    public PlanningDayPlan? Today() { var day = _builder.Today; return _store.Set<PlanningDayPlan>().FirstOrDefault(p => p.Day == day); }

    public void Recalculate()
    {
        Collect(); var input = _builder.Build(); Remember(input); var plan = PlanEngine.Run(input); Suggest(input, plan);
        var payload = JsonSerializer.Serialize(plan, Json); var run = _store.Set<PlanningRun>().OrderBy(r => r.Id).FirstOrDefault() ?? _store.Add(new PlanningRun());
        run.ComputedUtc = input.NowUtc; run.Day = _builder.Today; run.Payload = payload; _clock.NextUtc = input.NowUtc.AddMinutes(Settings().RecalculateMinutes); _clock.LastError = null;
    }

    public void Tick()
    {
        var now = _journal.Now; if (now < _clock.NextUtc) return;
        var minutes = Math.Max(5, Settings().RecalculateMinutes);
        if (_clock.NextUtc == default && _store.Set<PlanningRun>().OrderBy(r => r.Id).FirstOrDefault() is { } last && last.Day == _builder.Today && last.ComputedUtc.AddMinutes(minutes) > now) { _clock.NextUtc = last.ComputedUtc.AddMinutes(minutes); return; }
        // Greška u planu ne sme da zaustavi red čekanja i točenje, koji rade u istom taktu.
        _clock.NextUtc = now.AddMinutes(minutes);
        try { Recalculate(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { if (_clock.LastError != ex.Message) _journal.Write(LogCategory.System, $"Plan nije izračunat: {ex.Message}"); _clock.LastError = ex.Message; }
    }

    /// <summary>Dodaje u istoriju dane kojih nema i ponovo sabira poslednju nedelju, jer se točenje može naknadno poništiti ili uneti.</summary>
    private void Collect()
    {
        var today = _builder.Today; var oldest = today.AddDays(-Settings().HistoryDays); var have = _store.Set<PlanningDemandDay>().Where(d => d.Day >= oldest).ToList().GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.First()); var own = have.Values.Where(d => !d.External).Select(d => d.Day).ToList();
        var from = own.Count == 0 ? oldest : own.Max().AddDays(-RecheckDays + 1); if (from < oldest) from = oldest; DateTime U(DateOnly d) => _terminal.ToUtc(d.ToDateTime(TimeOnly.MinValue)); var zone = _terminal.Zone; var end = U(today); var begin = U(from);
        var days = new Dictionary<DateOnly, (HashSet<int> Trips, Dictionary<int, decimal> Parts)>(); var earlier = begin.AddDays(-60); var trains = _store.Set<Shipment>().Where(s => s.Type == ShipmentType.RailLoading && s.CreatedUtc >= earlier).Select(s => s.Id).ToList().ToHashSet();
        foreach (var (utc, shipment, parts) in _builder.Dispatched(begin, end.AddTicks(-1)))
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)); if (!days.TryGetValue(day, out var d)) days[day] = d = (new(), new());
            if (!trains.Contains(shipment)) d.Trips.Add(shipment); foreach (var (m, q) in parts) d.Parts[m] = d.Parts.GetValueOrDefault(m) + q;
        }
        // Dan bez otpreme je podatak, ali tek od prvog dana kada je servis nešto zabeležio.
        if (own.Count == 0) { if (days.Count == 0) return; from = days.Keys.Min(); }
        for (var day = from; day < today; day = day.AddDays(1))
        {
            days.TryGetValue(day, out var d); var lines = (d.Parts ?? new()).Where(p => p.Value > 0).OrderBy(p => p.Key).Select(p => new PlanningDemandLine { MaterialId = p.Key, QuantityL = Math.Round(p.Value, 1) }).ToList(); var trips = d.Trips?.Count ?? 0;
            if (!have.TryGetValue(day, out var row)) _store.Add(new PlanningDemandDay { Day = day, Vehicles = trips, Lines = lines });
            else if (!row.External && (row.Vehicles != trips || !row.Lines.Select(l => (l.MaterialId, l.QuantityL)).SequenceEqual(lines.Select(l => (l.MaterialId, l.QuantityL))))) { row.Vehicles = trips; row.Lines = lines; }
        }
    }

    /// <summary>Svaka prognoza ostaje zapisana uz dan na koji se odnosi, a kada dan prođe, dopisuje se stvarna otprema.</summary>
    private void Remember(PlanInput input)
    {
        var today = _builder.Today; var since = today.AddDays(-TrialDays - 1); var rows = _store.Set<PlanningForecastDay>().Where(f => f.Day >= since).ToList().GroupBy(f => (f.MaterialId, f.Day)).ToDictionary(g => g.Key, g => g.First()); var fresh = rows.Count == 0;
        var history = _store.Set<PlanningDemandDay>().Where(d => d.Day < today).OrderBy(d => d.Day).ToList(); var days = history.GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.First());
        foreach (var g in input.Goods.Where(g => g.Forecast.Basis != DemandBasis.None))
        {
            var made = new Dictionary<DateOnly, List<PlanningForecastMade>>(); void Put(DateOnly on, DemandPoint p, bool trial) => (made.TryGetValue(p.Day, out var list) ? list : made[p.Day] = new()).Add(new() { MadeOn = on, ExpectedL = p.Expected, LowL = p.Low, HighL = p.High, Trial = trial });
            if (fresh && history.Count >= DemandForecaster.WeeklyDays)
            {
                // Prvi put: isti račun se pušta nad prošlošću, da se odmah vidi koliko greši. Ti redovi su označeni kao proba.
                var start = history[0].Day; var series = Enumerable.Range(0, today.DayNumber - start.DayNumber).Select(i => days.GetValueOrDefault(start.AddDays(i))?.Lines.Where(l => l.MaterialId == g.MaterialId).Sum(l => l.QuantityL) ?? 0).ToList();
                for (var back = TrialDays; back >= 1; back--) { var cut = series.Count - back; if (cut < DemandForecaster.WeeklyDays) continue; var on = today.AddDays(-back); foreach (var p in DemandForecaster.Run(series.Take(cut).ToList(), on, Math.Min(Leads.Max(), back)).Points.Where((_, i) => Leads.Contains(i + 1) || i == 0)) Put(on, p, true); }
            }
            foreach (var p in g.Forecast.Points) Put(today, p, false);
            foreach (var (day, list) in made)
            {
                if (!rows.TryGetValue((g.MaterialId, day), out var row)) { rows[(g.MaterialId, day)] = _store.Add(new PlanningForecastDay { MaterialId = g.MaterialId, Day = day, Made = list }); continue; }
                if (!row.Made.Any(m => m.MadeOn == today)) row.Made = row.Made.Concat(list.Where(m => m.MadeOn == today)).ToList();
            }
        }
        foreach (var ((material, day), row) in rows) if (day < today && days.TryGetValue(day, out var d)) { var actual = d.Lines.Where(l => l.MaterialId == material).Sum(l => l.QuantityL); if (row.ActualL != actual) row.ActualL = actual; }
    }

    public PlanAccuracyView Accuracy(int days = 60)
    {
        var today = _builder.Today; var since = today.AddDays(-Math.Clamp(days, 7, 365)); var rows = _store.Set<PlanningForecastDay>().Where(f => f.Day >= since && f.Day < today).OrderBy(f => f.Day).ToList().Where(f => f.ActualL is not null).ToList(); var list = new List<PlanAccuracy>(); var chart = new Dictionary<int, List<PlanAccuracyDay>>();
        foreach (var g in rows.GroupBy(r => r.MaterialId).OrderBy(g => g.Key))
        {
            foreach (var lead in Leads)
            {
                // „Jedan dan unapred“ je prognoza napravljena dan ranije: ona od istog jutra već zna deo odgovora.
                var pairs = g.Select(r => (Actual: r.ActualL!.Value, Made: r.Made.FirstOrDefault(m => r.Day.DayNumber - m.MadeOn.DayNumber == (m.Trial ? lead - 1 : lead)))).Where(p => p.Made is not null).ToList(); if (pairs.Count == 0) continue;
                var total = pairs.Sum(p => p.Actual); var error = pairs.Sum(p => Math.Abs(p.Actual - p.Made!.ExpectedL)); var bias = pairs.Sum(p => p.Made!.ExpectedL - p.Actual);
                list.Add(new(g.Key, _dir.Name<Material>(g.Key), lead, pairs.Count, pairs.Count(p => p.Made!.Trial), Math.Round(error / pairs.Count), total > 0 ? Math.Round(error / total * 100, 1) : null, total > 0 ? Math.Round(bias / total * 100, 1) : null, Math.Round(100m * pairs.Count(p => p.Actual >= p.Made!.LowL && p.Actual <= p.Made.HighL) / pairs.Count)));
            }
            chart[g.Key] = g.Select(r => (Row: r, Made: r.Made.FirstOrDefault(m => r.Day.DayNumber - m.MadeOn.DayNumber == (m.Trial ? 0 : 1)))).Where(p => p.Made is not null).Select(p => new PlanAccuracyDay(p.Row.Day, p.Row.ActualL!.Value, p.Made!.ExpectedL, p.Made.LowL, p.Made.HighL, p.Made.Trial)).ToList();
        }
        return new(list, chart);
    }

    // ----- Šta ako -----
    /// <summary>Račun nad kopijom. Ne upisuje ništa, ni zapis o tome da je pokušano.</summary>
    public WhatIfView WhatIf(WhatIfInput r)
    {
        if (r.DemandPercent is < -90 or > 300) throw new TmsException("Promena potražnje mora biti od -90 do 300 %.");
        var input = _builder.Build(); var moves = input.Moves.ToList(); var closures = input.Closures.ToList(); var delays = r.Delays ?? new();
        foreach (var d in delays)
        {
            if (Math.Abs(d.Hours) > 24 * 60) throw new TmsException("Pomeranje može biti najviše 60 dana."); if (!moves.Any(m => m.Source == d.Source && m.SourceId == d.SourceId)) throw new TmsException("Izabrani pretovar nije u planu."); var hours = TimeSpan.FromHours((double)d.Hours);
            moves = moves.Select(m => m.Source != d.Source || m.SourceId != d.SourceId ? m : Shift(m, m.StartUtc + hours)).ToList();
            if (d.Source == PlanSource.Blend) closures = closures.Select(c => c.Kind != PlanClosureKind.Blend || c.SourceId != d.SourceId ? c : c with { FromUtc = Start(c.FromUtc + hours), ToUtc = Start(c.FromUtc + hours) + (c.ToUtc - c.FromUtc) }).ToList();
            // Serije idu istim cevovodom jedna za drugom, pa kašnjenje jedne pomera i one iza nje.
            if (d.Source == PlanSource.Pipeline) { DateTime? free = null; foreach (var m in moves.Where(m => m.Source == PlanSource.Pipeline && m.Lane == moves.First(x => x.Source == d.Source && x.SourceId == d.SourceId).Lane).ToList()) { var next = free is { } f && f > m.StartUtc ? Shift(m, f) : m; moves[moves.IndexOf(m)] = next; free = next.EndUtc; } }
        }
        DateTime Start(DateTime at) => at < input.NowUtc ? input.NowUtc : at;
        PlanMove Shift(PlanMove m, DateTime start) { if (start < input.NowUtc) start = input.NowUtc; return m with { StartUtc = start, EndUtc = start + (m.EndUtc - m.StartUtc) }; }
        var changed = input with
        {
            Moves = moves, Closures = closures, DemandFactor = 1 + r.DemandPercent / 100m, Tanks = input.Tanks.Select(t => r.TanksOut?.Contains(t.Id) == true ? t with { InService = false } : t).ToList(),
            Arms = input.Arms.Select(a => r.ArmsOut?.Contains(a.Id) == true ? a with { Working = false } : a).ToList(), Bays = input.Bays.Select(b => r.BaysOut?.Contains(b.Id) == true ? b with { Working = false } : b).ToList()
        };
        var plan = PlanEngine.Run(changed); return new(PlanComparison.Of(PlanEngine.Run(input), plan), plan);
    }

    // ----- Plan dana -----
    /// <summary>Nov spisak se sastavlja od kopija: stavka koju skladište već prati ne sme da promeni mesto u spisku.</summary>
    private static List<PlanTask> Copy(List<PlanTask> tasks) => JsonSerializer.Deserialize<List<PlanTask>>(JsonSerializer.Serialize(tasks, Json), Json)!;
    private void Suggest(PlanInput input, PlanResult plan)
    {
        var day = _builder.Today; var tasks = _planner.Tasks(input, plan, Settings()); var saved = Today(); var decided = saved is null ? new() : Copy(saved.Tasks).Where(t => t.Status != PlanTaskStatus.Open).ToList(); var keys = decided.Select(t => t.Key).ToHashSet(); var next = tasks.Where(t => !keys.Contains(t.Key)).Concat(decided).ToList();
        if (saved is null) { _store.Add(new PlanningDayPlan { Day = day, ComputedUtc = input.NowUtc, Tasks = next }); return; }
        if (JsonSerializer.Serialize(saved.Tasks, Json) == JsonSerializer.Serialize(next, Json)) return;      // bez promene plan zadržava verziju, pa se otvoren ekran ne odbija
        saved.Tasks = next; saved.ComputedUtc = input.NowUtc;
    }

    /// <summary>Pravo koje radnja traži i kada se radi ručno; savet nema svoje pravo jer ništa ne menja.</summary>
    public static string? Needs(PlanTaskKind kind) => kind switch { PlanTaskKind.Transfer => Permissions.ReceiptsOperate, PlanTaskKind.Appointment => Permissions.AppointmentsManage, PlanTaskKind.BatchOrder => Permissions.BulkOperate, _ => null };
    private (PlanningDayPlan Plan, List<PlanTask> Tasks, PlanTask Task) Open(PlanTaskDecision d)
    {
        var plan = Today() ?? throw new TmsException("Plan još nije izračunat.", 404); Concurrency.Check(plan, d.Version); var tasks = Copy(plan.Tasks); var task = tasks.FirstOrDefault(t => t.Key == d.Key) ?? throw new TmsException("Stavka plana ne postoji.", 404);
        return task.Status == PlanTaskStatus.Open ? (plan, tasks, task) : throw TmsException.Conflict("O ovoj stavci je već odlučeno.");
    }
    /// <summary>Jedna stavka, jedna odluka. Upis rade postojeće službe, sa istim proverama kao ručni unos; pumpu i dalje pokreće rukovalac.</summary>
    public PlanningDayPlan Accept(PlanTaskDecision d)
    {
        var (plan, tasks, task) = Open(d); if (Needs(task.Kind) is { } need && !_op.Has(need)) throw new TmsException($"Nemate pravo za ovu radnju: {Permissions.All.First(p => p.Key == need).Description}.", 403);
        task.Result = task.Kind switch { PlanTaskKind.Transfer => Transfer(task), PlanTaskKind.Appointment => Rebook(task), PlanTaskKind.BatchOrder => Earlier(task), _ => null }; return Decide(plan, tasks, task, PlanTaskStatus.Accepted, d.Note);
    }
    public PlanningDayPlan Reject(PlanTaskDecision d) { var (plan, tasks, task) = Open(d); return Decide(plan, tasks, task, PlanTaskStatus.Rejected, d.Note); }
    private PlanningDayPlan Decide(PlanningDayPlan plan, List<PlanTask> tasks, PlanTask task, PlanTaskStatus status, string? note)
    {
        task.Status = status; task.DecidedBy = _op.Name; task.DecidedUtc = _journal.Now; task.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(); plan.Tasks = tasks;
        _journal.Write(LogCategory.Operator, status == PlanTaskStatus.Accepted ? $"Prihvaćena stavka plana dana: {task.Text}" : $"Odbijena stavka plana dana: {task.Text}"); Recalculate(); return plan;
    }
    private string Transfer(PlanTask t)
    {
        var lot = _store.Get<Sublot>(t.SublotId ?? 0); return _transfers.Save(new TankTransfer { OwnerId = lot.OwnerId, MaterialId = lot.MaterialId, OrderedQuantity = t.QuantityL ?? 0, SourceTankId = t.FromTankId ?? 0, SourceSublotId = lot.Id, DestinationTankId = t.ToTankId ?? 0, Note = "Iz plana dana" }).Number;
    }
    private string Rebook(PlanTask t)
    {
        var old = _store.Get<Appointment>(t.AppointmentId ?? 0); if (old.Status != AppointmentStatus.Booked) throw TmsException.Conflict("Termin je u međuvremenu iskorišćen ili otkazan."); var start = DateTime.SpecifyKind(t.SlotUtc ?? default, DateTimeKind.Utc);
        // Nov termin se proverava pre otkazivanja starog, da vozilo ni u jednom trenutku ne ostane bez termina.
        if (!_appointments.Slots(DateOnly.FromDateTime(_terminal.ToLocal(start))).Any(s => s.ScheduleId == t.ScheduleId && s.StartUtc == start && s.Open)) throw TmsException.Conflict("Predloženi termin više nije slobodan. Ponovo izračunajte plan.");
        if (old.VehicleId is { } v && _store.Set<Appointment>().Any(a => a.Id != old.Id && a.VehicleId == v && a.Status == AppointmentStatus.Booked && a.StartUtc == start)) throw TmsException.Conflict("Vozilo u to vreme već ima zakazan termin.");
        _appointments.Cancel(old.Id);
        try { return _appointments.Book(new(t.ScheduleId ?? 0, start, old.CarrierId, old.VehicleId, old.ShipmentId, old.Note)).Number; }
        catch (TmsException) { old.Status = AppointmentStatus.Booked; throw; }
    }
    private string Earlier(PlanTask t) { var b = _store.Get<PipelineBatch>(t.BatchId ?? 0); _pipelines.Move(b.Id, true); return b.Number; }
}
