using System.Globalization;
using Tms.Domain;
using Tms.Domain.Planning;

namespace Tms.Application;

/// <summary>
/// Predlog plana dana po pravilima: šta uraditi danas da bi danas, sutra i porudžbine prošli bez sudara. Svaka stavka ima razlog i uštedu iz računa.
/// Ono što servis već ume (transfer, termin, redosled serija) može da se prihvati; ostalo je savet.
/// </summary>
public class DayPlanner
{
    private readonly ITmsStore _store; private readonly AppointmentService _appointments; private readonly StockService _stock;
    public DayPlanner(ITmsStore store, AppointmentService appointments, StockService stock) { _store = store; _appointments = appointments; _stock = stock; }
    private static string N(decimal v) => Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture);
    private static string D(DateOnly d) => d.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture);

    public List<PlanTask> Tasks(PlanInput x, PlanResult plan, PlanningSettings settings)
    {
        var list = new List<PlanTask>(); string T(DateTime utc) => x.Local(utc).ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture); var until = x.Days[Math.Min(1, x.Days.Count - 1)].EndUtc; var near = plan.Issues.Where(i => i.AtUtc < until).ToList(); var handled = new HashSet<string>();
        void Add(PlanTask t, PlanIssue? issue = null) { if (issue is not null) handled.Add(issue.Key); if (!list.Any(o => o.Key == t.Key)) list.Add(t); }

        // ----- Prepumpavanje: rezervoar iz kog se toči ostaje prazan, ili prijem ne staje u zadati rezervoar -----
        foreach (var i in near.Where(i => i.Kind == PlanIssueKind.ActiveTankEmpty && i.MaterialId is not null))
        {
            var tanks = plan.Tanks.Where(t => t.MaterialId == i.MaterialId && t.InService).ToList(); var to = tanks.Where(t => t.Active).OrderBy(t => Stock(x, t.TankId)).FirstOrDefault(); if (to is null) continue;
            var goods = plan.Goods.First(g => g.MaterialId == i.MaterialId); var outside = goods.Days.Take(3).Sum(d => d.Expected); var task = Transfer(x, tanks.Where(t => !t.Active).Select(t => t.TankId), to.TankId, Math.Max(i.QuantityL ?? 0, outside)); if (task is null) continue;
            Fill(task, i, goods.Name, $"Rezervoar {to.Name} ostaje prazan {T(i.AtUtc)}", $"Utovar ne staje: bez toga {N(Math.Min(task.QuantityL!.Value, outside))} L ne bi moglo da se utoči."); Add(task, i);
        }
        foreach (var i in near.Where(i => i.Kind == PlanIssueKind.WrongTank))
        {
            var move = x.Moves.First(m => m.Key == i.Moves[0]); if (move.TankId is not { } from) continue;
            foreach (var to in plan.Tanks.Where(t => t.MaterialId == move.MaterialId && t.InService && t.TankId != from).OrderBy(t => t.Active).ThenByDescending(t => t.CapacityL - Stock(x, t.TankId)))
                if (Transfer(x, new[] { from }, to.TankId, i.QuantityL ?? 0) is { } task) { Fill(task, i, plan.Goods.First(g => g.MaterialId == move.MaterialId).Name, i.Text, "Prijem ne mora da se prekida zbog promene rezervoara."); Add(task, i); break; }
        }
        void Fill(PlanTask t, PlanIssue i, string goods, string reason, string saving)
        {
            t.DueUtc = i.AtUtc; t.Text = $"Prepumpajte {N(t.QuantityL!.Value)} L robe {goods} iz rezervoara {Name(x, t.FromTankId)} u rezervoar {Name(x, t.ToTankId)}"; t.Reason = reason; t.Saving = saving; t.Route = "/zalihe";
        }

        // ----- Termini: previše vozila, nema robe, ili je utovar zaustavljen -----
        var taken = new Dictionary<(int, DateTime), int>(); var days = new Dictionary<DateOnly, List<Slot>>();
        foreach (var i in plan.Issues.Where(i => i.AtUtc < until.AddDays(1) && i.Kind is PlanIssueKind.SlotOverload or PlanIssueKind.VisitWithoutGoods or PlanIssueKind.LoadingStopped && i.Visits.Count > 0))
            foreach (var id in i.Visits)
            {
                var v = x.Visits.First(v => v.AppointmentId == id); var free = Better(x, plan, v, i, taken, days); if (free is not { } s) continue; taken[(s.ScheduleId, s.StartUtc)] = taken.GetValueOrDefault((s.ScheduleId, s.StartUtc)) + 1;
                var wait = i.Kind switch { PlanIssueKind.SlotOverload => (decimal)x.ServiceMinutes, PlanIssueKind.LoadingStopped => (decimal)Math.Max(0, ((i.UntilUtc ?? v.StartUtc) - v.StartUtc).TotalMinutes), _ => 0 };
                Add(new PlanTask { Key = $"termin:{id}", Kind = PlanTaskKind.Appointment, DueUtc = v.StartUtc, AppointmentId = id, ScheduleId = s.ScheduleId, SlotUtc = s.StartUtc, Route = "/termini", Text = $"Pomerite termin {v.Number} (vozilo {v.Vehicle}) sa {T(v.StartUtc)} na {T(s.StartUtc)}, pa javite prevozniku.", Reason = i.Text, Saving = wait > 0 ? $"Vozilo ne čeka oko {N(wait)} min." : "Vozilo ne dolazi uzalud." }, i);
            }

        // ----- Redosled serija u cevovodu: zamena se predlaže samo ako ceo plan posle nje ima manje sudara -----
        foreach (var line in x.Moves.Where(m => m.Source == PlanSource.Pipeline).GroupBy(m => m.Lane))
        {
            var batches = line.OrderBy(m => m.StartUtc).ToList();
            for (var i = 0; i + 1 < batches.Count; i++)
            {
                PlanMove a = batches[i], b = batches[i + 1]; if (a.PlannedUtc is null || b.PlannedUtc is null || a.StartUtc >= until.AddDays(5)) continue; if (!plan.Issues.Any(p => p.Moves.Contains(a.Key) || p.Moves.Contains(b.Key) || p.MaterialId == b.MaterialId)) continue;
                var start = a.StartUtc > b.PlannedUtc ? a.StartUtc : b.PlannedUtc.Value; var first = b with { StartUtc = start, EndUtc = start + (b.EndUtc - b.StartUtc) }; var second = a with { StartUtc = first.EndUtc, EndUtc = first.EndUtc + (a.EndUtc - a.StartUtc) };
                var other = PlanEngine.Run(x with { Moves = x.Moves.Select(m => m.Key == a.Key ? second : m.Key == b.Key ? first : m).ToList() }); if (other.Issues.Count >= plan.Issues.Count) continue; var gone = plan.Issues.First(p => other.Issues.All(o => o.Key != p.Key));
                Add(new PlanTask { Key = $"serija:{b.SourceId}", Kind = PlanTaskKind.BatchOrder, DueUtc = a.StartUtc, BatchId = b.SourceId, Route = "/cevovod", Text = $"Pustite prvo {b.Label}, pa onda {a.Label}", Reason = gone.Text, Saving = $"Sudara u planu je manje za {plan.Issues.Count - other.Issues.Count}." }, gone); break;
            }
        }

        // ----- Porudžbine kojima rok ističe danas ili sutra, ili je već prošao -----
        foreach (var g in plan.Goods.Where(g => g.Order is { LatestDay: { } latest, QuantityL: > 0 } && latest <= x.Days[0].Day.AddDays(1)))
        {
            foreach (var i in plan.Issues.Where(i => i.Kind is PlanIssueKind.StockOut or PlanIssueKind.StockLow && i.MaterialId == g.MaterialId)) handled.Add(i.Key); var due = g.Order!.LatestDay!.Value;
            Add(new PlanTask { Key = $"nabavka:{g.MaterialId}", Kind = PlanTaskKind.Purchase, DueUtc = due <= x.Days[0].Day ? x.Days[0].EndUtc : x.Days[1].EndUtc, QuantityL = g.Order.QuantityL, Route = "/porudzbine", Text = $"Naručite {N(g.Order.QuantityL)} L robe {g.Name}", Reason = g.Order.Reasons[g.Order.Reasons.Count > 1 && g.Order.Reasons[1].StartsWith("Od najavljenih", StringComparison.Ordinal) ? 2 : 1], Saving = g.OutUtc is { } gone ? $"Bez porudžbine robe nestaje {T(gone)}" : $"Bez porudžbine zaliha pada ispod sigurnosne {T(g.LowUtc!.Value)}" });
        }

        // ----- Ljudi -----
        if (settings is { PeoplePerDay: { } people, VehiclesPerPerson: { } each }) foreach (var (l, d) in plan.Load.Zip(x.Days).Take(3))
        {
            var booked = x.Visits.Count(v => v.StartUtc >= d.StartUtc && v.StartUtc < d.EndUtc); var vehicles = Math.Max(Math.Ceiling(l.Vehicles), booked); var more = Math.Ceiling(vehicles / each) - people; if (more <= 0) continue;
            Add(new PlanTask { Key = $"ljudi:{l.Day:yyyyMMdd}", Kind = PlanTaskKind.People, DueUtc = d.WorkFromUtc > x.NowUtc ? d.WorkFromUtc : x.NowUtc, Route = "/termini", Text = $"Za {D(l.Day)} pozovite još ljudi: {more:0}.", Reason = $"Očekuje se {vehicles:0} vozila, a {people} ljudi može da opsluži {people * each}.", Saving = $"Vozila koja inače ne bi stigla na red: {vehicles - people * each:0}." });
        }

        // ----- Ostali sudari: nema radnje koju bi servis uradio sam, pa je stavka savet -----
        foreach (var i in near.Where(i => !handled.Contains(i.Key)))
            Add(new PlanTask { Key = $"savet:{i.Key}", Kind = PlanTaskKind.Advice, DueUtc = i.AtUtc, Route = i.Route, Text = i.Advice, Reason = i.Text, Saving = i is { Kind: PlanIssueKind.BerthOverlap, UntilUtc: { } end } ? $"Brod ne čeka vez oko {N((decimal)(end - i.AtUtc).TotalHours)} h." : "Taj sudar nestaje iz plana." });
        return list.OrderBy(t => t.DueUtc).ThenBy(t => t.Kind).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
    }

    private static decimal Stock(PlanInput x, int tank) => x.Tanks.First(t => t.Id == tank).StockL;
    private static string Name(PlanInput x, int? tank) => x.Tanks.First(t => t.Id == tank).Name;

    /// <summary>Transfer skida robu iz jednog sublot-a, pa je predlog najviše onoliko koliko on ima i koliko staje u odredište.</summary>
    private PlanTask? Transfer(PlanInput x, IEnumerable<int> sources, int to, decimal wanted)
    {
        var target = _store.Get<Tank>(to); var room = target.CapacityL - Stock(x, to); var ids = sources.ToList(); PlanTask? best = null;
        foreach (var lot in _store.Set<Sublot>().Where(s => ids.Contains(s.TankId) && s.Active && !s.Closed && s.RemainingQuantity > 0).OrderBy(s => s.Id).ToList())
        {
            if (_stock.Refuses(target, lot.OwnerId) is not null || x.Tanks.First(t => t.Id == lot.TankId) is not { Released: true }) continue; var q = Math.Floor(Math.Min(Math.Min(wanted, room), lot.RemainingQuantity) / 1000) * 1000;
            if (q >= 1000 && q > (best?.QuantityL ?? 0)) best = new PlanTask { Key = $"transfer:{lot.TankId}:{to}", Kind = PlanTaskKind.Transfer, FromTankId = lot.TankId, ToTankId = to, SublotId = lot.Id, QuantityL = q };
        }
        return best;
    }

    /// <summary>Najbliži slobodan termin istog rasporeda u kome robe ima, ostrva stižu i utovar nije zaustavljen; do tri dana kasnije.</summary>
    private Slot? Better(PlanInput x, PlanResult plan, PlanVisit v, PlanIssue issue, Dictionary<(int, DateTime), int> taken, Dictionary<DateOnly, List<Slot>> days)
    {
        var a = _store.Find<Appointment>(v.AppointmentId); if (a is null) return null; var day = DateOnly.FromDateTime(x.Local(v.StartUtc)); var valid = _store.Find<Shipment>(a.ShipmentId)?.ValidTo; var stops = plan.Issues.Where(i => i.Kind == PlanIssueKind.LoadingStopped && i.MaterialId is { } m && v.MaterialIds.Contains(m)).ToList();
        var goods = v.MaterialIds.Select(m => plan.Goods.FirstOrDefault(g => g.MaterialId == m)).Where(g => g is not null).ToList(); var capacity = plan.Slots.ToDictionary(s => s.StartUtc); var others = _store.Set<Appointment>().Where(o => o.Status == AppointmentStatus.Booked && o.Id != v.AppointmentId && o.VehicleId != null && o.VehicleId == a.VehicleId).ToList();
        for (var d = 0; d <= 3; d++)
        {
            var date = day.AddDays(d); if (!days.TryGetValue(date, out var slots)) days[date] = slots = _appointments.Slots(date); var index = plan.Days.IndexOf(date); if (index < 0) break;
            if (issue.Kind == PlanIssueKind.VisitWithoutGoods && goods.Any(g => g!.Days[index].CloseL <= 0)) continue;
            var fit = slots.Where(s => s.ScheduleId == a.ScheduleId && s.Open && s.StartUtc > x.NowUtc && s.StartUtc != v.StartUtc && (valid is null || s.EndUtc <= valid) && (issue.Kind == PlanIssueKind.SlotOverload || s.StartUtc > v.StartUtc) && !stops.Any(i => s.StartUtc < i.UntilUtc && s.EndUtc > i.AtUtc) && !others.Any(o => o.StartUtc < s.EndUtc && o.EndUtc > s.StartUtc))
                .Where(s => { var n = s.Booked + taken.GetValueOrDefault((s.ScheduleId, s.StartUtc)); var room = capacity.TryGetValue(s.StartUtc, out var c) ? c.Capacity : x.Bays.Where(b => b.Working).Sum(b => b.Vehicles) * (decimal)(s.EndUtc - s.StartUtc).TotalMinutes / x.ServiceMinutes; return n < s.Capacity && n + 1 <= room; }).ToList();
            if (fit.Count > 0) return fit.MinBy(s => Math.Abs((s.StartUtc - v.StartUtc).TotalMinutes));
        }
        return null;
    }
}
