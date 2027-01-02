using System.Globalization;

namespace Tms.Domain.Planning;

/// <summary>
/// Račun plana: stanje rezervoara sat po sat do kraja horizonta, iz prognoze otpreme i najavljenih pretovara, pa iz toga rokovi i sudari.
/// Ne zna za skladište i ništa ne menja; isti ulaz uvek daje isti plan.
/// </summary>
public static class PlanEngine
{
    private const decimal Crumb = 0.5m;     // manje od pola litra je zaokruživanje, a ne manjak
    private static string N(decimal v) => Math.Round(v, 0).ToString("#,0", CultureInfo.InvariantCulture);

    public static PlanResult Run(PlanInput x)
    {
        string T(DateTime utc) => x.Local(utc).ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture); static string D(DateOnly d) => d.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture);
        var goods = x.Goods.ToDictionary(g => g.MaterialId); var active = x.Arms.Where(a => a.Working && x.Bays.Any(b => b.Id == a.BayId && b.Working)).SelectMany(a => a.TankIds).ToHashSet();
        var tanks = x.Tanks.ToDictionary(t => t.Id); var sim = new Simulation(x, active, false); var high = new Simulation(x, active, true); var issues = new List<PlanIssue>();
        void Add(string key, PlanIssueKind kind, DateTime at, DateTime? until, string text, string advice, string route, decimal? quantity = null, int? material = null, IEnumerable<string>? moves = null, IEnumerable<int>? visits = null)
            => issues.Add(new($"{kind}:{key}", kind, at, until, text, advice, route, quantity, material, moves?.Distinct().ToList() ?? new(), visits?.Distinct().ToList() ?? new()));

        // ----- Roba: kada ponestaje i do kada naručiti -----
        var results = new List<PlanGoodsResult>();
        foreach (var g in x.Goods)
        {
            var mine = x.Tanks.Where(t => t.MaterialId == g.MaterialId).ToList(); var s = sim.Goods[g.MaterialId]; var h = high.Goods[g.MaterialId]; var order = Order(x, g, s, mine);
            PlanArrival? next = x.Moves.Where(m => m.MaterialId == g.MaterialId && m.Direction == TransactionDirection.Receipt && m.Source != PlanSource.Transfer).MinBy(m => m.StartUtc) is { } a ? new(a.Label, a.StartUtc, a.QuantityL, Math.Round(sim.Lost.GetValueOrDefault(a.Key)), null) : null;
            if (s.OutUtc is { } gone) Add($"{g.MaterialId}", PlanIssueKind.StockOut, gone, null, $"Robe {g.Name} nestaje {T(gone)}.", order is { LatestDay: { } day, Late: false, QuantityL: > 0 } ? $"Naručite najkasnije {D(day)}" : "Ubrzajte prijem ili pomerite otpremu.", "/plan?strana=roba", null, g.MaterialId);
            else if (s.LowUtc is { } low) Add($"{g.MaterialId}", PlanIssueKind.StockLow, low, null, $"Robe {g.Name} od {T(low)} ima manje od sigurnosne zalihe ({N(g.SafetyL)} L).", order is { LatestDay: { } day2, Late: false, QuantityL: > 0 } ? $"Naručite najkasnije {D(day2)}" : "Ubrzajte prijem ili pomerite otpremu.", "/plan?strana=roba", null, g.MaterialId);
            if (s.ActiveEmptyUtc is { } empty && (s.OutUtc is null || empty < s.OutUtc.Value.AddHours(-1))) Add($"{g.MaterialId}", PlanIssueKind.ActiveTankEmpty, empty, null, $"Rezervoar iz kog se toči {g.Name} ostaje prazan {T(empty)}, a robe ima u drugom.", "Prepumpajte robu ili dodelite rukama drugi rezervoar.", "/zalihe", Math.Round(s.Outside.Sum()), g.MaterialId);
            if (s.HeldUtc is { } held) Add($"{g.MaterialId}", PlanIssueKind.StockHeld, held, null, $"Od {T(held)} nedostaje {N(s.Held)} L robe {g.Name} za otpremu, jer je ostatak u zatvorenom rezervoaru.", "Pomerite radove ili mešanje, ili pre njih prepumpajte robu.", "/plan?strana=linija", Math.Round(s.Held), g.MaterialId);
            if (next is not null && next.MissingRoomL > Crumb) next = next with { RoomFromUtc = RoomFrom(x, active, x.Moves.First(m => m.Label == next.Label && m.MaterialId == g.MaterialId && m.StartUtc == next.AtUtc)) };
            results.Add(new(g.MaterialId, g.Name, mine.Where(t => t.InService).Sum(t => t.StockL), mine.Where(t => t.InService && !t.Released).Sum(t => t.StockL), mine.Where(t => t.InService).Sum(t => t.CapacityL), g.SafetyL, g.UndatedInL, g.LeadDays, g.Forecast.Basis, g.Forecast.HistoryDays, g.Forecast.DailyL, g.Forecast.TrendPercent, g.Forecast.Weekdays, g.Forecast.Checks,
                x.Days.Select((d, i) => { var p = g.Forecast.Points[i]; return new PlanGoodsDay(d.Day, Math.Round(p.Expected * x.DemandFactor), Math.Round(p.Low * x.DemandFactor), Math.Round(p.High * x.DemandFactor), p.Known, Math.Round(s.In[i]), Math.Round(s.Out[i]), Math.Round(s.Close[i]), Math.Round(h.Close[i])); }).ToList(), s.LowUtc, s.OutUtc, h.OutUtc, order, next, Explain(g.Forecast)));
        }

        // ----- Prijem i otprema u većim količinama -----
        foreach (var m in x.Moves.Where(m => !m.InDemand))
        {
            var clash = x.Closures.FirstOrDefault(c => Hits(c, m)); if (clash is not null) Add($"{m.Key}:{clash.Key}", PlanIssueKind.TankClosed, Later(m.StartUtc, clash.FromUtc), Min(m.EndUtc, clash.ToUtc), $"{m.Label}: rezervoar {tanks.GetValueOrDefault(clash.PlaceId)?.Name} je tada zatvoren ({clash.Label}).", "Pomerite jedno od njih ili izaberite drugi rezervoar.", m.Route, null, m.MaterialId, new[] { m.Key });
            var name = goods.GetValueOrDefault(m.MaterialId)?.Name ?? "-"; var lost = sim.Lost.GetValueOrDefault(m.Key); var spill = sim.Spill.GetValueOrDefault(m.Key) - lost; var lacking = sim.Short.GetValueOrDefault(m.Key);
            if (lost > Crumb && m.Source == PlanSource.Blend) Add(m.Key, PlanIssueKind.NoRoom, m.StartUtc, m.EndUtc, $"{m.Label}: nema mesta za {N(lost)} L robe {name}.", "Smanjite količine ili izaberite drugi rezervoar.", m.Route, Math.Round(lost), m.MaterialId, new[] { m.Key });
            else if (lost > Crumb) Add(m.Key, PlanIssueKind.NoRoom, m.StartUtc, m.EndUtc, $"{m.Label}: nema mesta za {N(lost)} L robe {name}.", RoomFrom(x, active, m) is { } from ? $"Mesta za celu količinu ima od {T(from)}." : "Mesta za celu količinu nema do kraja plana.", m.Route, Math.Round(lost), m.MaterialId, new[] { m.Key });
            else if (clash is null && spill > Crumb && m.TankId is { } wrong && tanks.TryGetValue(wrong, out var w)) Add(m.Key, PlanIssueKind.WrongTank, m.StartUtc, m.EndUtc, $"{m.Label}: u rezervoar {w.Name} ne staje {N(spill)} L, a mesta ima u drugom.", "Promenite rezervoar ili prepumpajte robu pre prijema.", m.Route, Math.Round(spill), m.MaterialId, new[] { m.Key });
            if (lacking > Crumb) Add(m.Key, PlanIssueKind.ShortForDispatch, m.StartUtc, m.EndUtc, $"{m.Label}: nedostaje {N(lacking)} L robe {name}.", m.Source == PlanSource.Blend ? "Smanjite količine ili obezbedite robu pre mešanja." : "Pomerite utovar ili obezbedite robu.", m.Route, Math.Round(lacking), m.MaterialId, new[] { m.Key });
            if (m.PlannedUtc is { } planned && m.StartUtc > planned.AddHours(1) && m.StartUtc > x.NowUtc) Add(m.Key, PlanIssueKind.BatchLate, planned, m.StartUtc, $"{m.Label} počinje {N((decimal)(m.StartUtc - planned).TotalHours)} h posle planiranog vremena.", "Javite prevozniku ili promenite redosled serija.", m.Route, null, m.MaterialId, new[] { m.Key });
        }
        static bool Cross(DateTime a1, DateTime a2, DateTime b1, DateTime b2) => a1 < b2 && b1 < a2;
        var calls = x.Moves.Where(m => m.Source == PlanSource.Vessel && m.BerthId is not null).GroupBy(m => m.SourceId).Select(g => g.First()).OrderBy(m => m.StartUtc).ThenBy(m => m.SourceId).ToList();
        for (var i = 0; i < calls.Count; i++) for (var j = i + 1; j < calls.Count; j++)
            if (calls[i].BerthId == calls[j].BerthId && Cross(calls[i].StartUtc, calls[i].EndUtc, calls[j].StartUtc, calls[j].EndUtc))
                Add(Pair(calls[i].SourceId, calls[j].SourceId), PlanIssueKind.BerthOverlap, calls[j].StartUtc, Min(calls[i].EndUtc, calls[j].EndUtc), $"Na istom vezu ({calls[i].Lane}) su u isto vreme {calls[i].Label} i {calls[j].Label}, od {T(calls[j].StartUtc)}.", $"Pomerite dolazak drugog broda na {T(calls[i].EndUtc)} ili ga primite na drugi vez.", calls[j].Route, null, null, x.Moves.Where(m => m.Source == PlanSource.Vessel && (m.SourceId == calls[i].SourceId || m.SourceId == calls[j].SourceId)).Select(m => m.Key));
        var busy = x.Moves.Where(m => !m.InDemand).SelectMany(m => sim.Used(m.Key).Select(u => (Move: m, Tank: u))).ToList();
        foreach (var group in busy.GroupBy(b => b.Tank))
        {
            if (!tanks.TryGetValue(group.Key, out var tank)) continue; var list = group.Select(g => g.Move).OrderBy(m => m.StartUtc).ThenBy(m => m.Key, StringComparer.Ordinal).ToList();
            for (var i = 0; i < list.Count; i++) for (var j = i + 1; j < list.Count; j++)
                if (!Blends(list[i], tank.Id) && !Blends(list[j], tank.Id) && !(list[i].Source == list[j].Source && list[i].SourceId == list[j].SourceId) && (Fills(list[i], tank.Id) || Fills(list[j], tank.Id)) && Cross(list[i].StartUtc, list[i].EndUtc, list[j].StartUtc, list[j].EndUtc))
                    Add($"{tank.Id}:{list[i].Key}:{list[j].Key}", PlanIssueKind.TankBusy, list[j].StartUtc, Min(list[i].EndUtc, list[j].EndUtc), $"Rezervoar {tank.Name} u isto vreme koriste {list[i].Label} i {list[j].Label}, od {T(list[j].StartUtc)}.", "Dodelite jednom od njih drugi rezervoar ili pomerite početak.", list[j].Route, null, tank.MaterialId, new[] { list[i].Key, list[j].Key });
            if (!active.Contains(tank.Id)) continue;
            foreach (var m in list.Where(m => Fills(m, tank.Id) && m.Source != PlanSource.Blend && x.Days.Any(d => Cross(m.StartUtc, m.EndUtc, d.WorkFromUtc, d.WorkToUtc))))
            {
                var hit = x.Visits.Where(v => v.Loading && v.MaterialIds.Contains(tank.MaterialId) && Cross(m.StartUtc, m.EndUtc, v.StartUtc, v.EndUtc)).ToList();
                Add($"{tank.Id}:{m.Key}", PlanIssueKind.LoadingStopped, m.StartUtc, m.EndUtc, $"Dok traje {m.Label}, utovar iz rezervoara {tank.Name} nije dozvoljen. Termina u to vreme: {hit.Count}.", "Dodelite rukama drugi rezervoar ili pomerite termine.", m.Route, null, tank.MaterialId, new[] { m.Key }, hit.Select(v => v.AppointmentId));
            }
        }
        foreach (var c in x.Closures.Where(c => c.Place == PlaceKind.Tank && active.Contains(c.PlaceId)))
        {
            if (!tanks.TryGetValue(c.PlaceId, out var tank) || !x.Days.Any(d => Cross(c.FromUtc, c.ToUtc, d.WorkFromUtc, d.WorkToUtc))) continue;
            // Dok se ista roba toči iz drugog rezervoara koji je otvoren sve vreme, utovar ne staje.
            if (x.Tanks.Any(t => t.Id != tank.Id && t.MaterialId == tank.MaterialId && t.InService && active.Contains(t.Id) && !x.Closures.Any(o => Shuts(o, t.Id, c.FromUtc, c.ToUtc)))) continue;
            var hit = x.Visits.Where(v => v.Loading && v.MaterialIds.Contains(tank.MaterialId) && Cross(c.FromUtc, c.ToUtc, v.StartUtc, v.EndUtc)).ToList(); var movable = c.Kind == PlanClosureKind.Blend && !c.Started;
            Add($"{tank.Id}:{c.Key}", PlanIssueKind.LoadingStopped, c.FromUtc, c.ToUtc, $"Dok traje {c.Label}, utovar iz rezervoara {tank.Name} nije dozvoljen. Termina u to vreme: {hit.Count}.", movable ? "Počnite mešanje kada nema termina ili dodelite rukama drugi rezervoar." : "Dodelite rukama drugi rezervoar ili pomerite termine.", c.Route, null, tank.MaterialId, null, movable ? null : hit.Select(v => v.AppointmentId));
        }
        if (x.RailPlaces > 0)
        {
            var trains = x.Moves.Where(m => m.Source == PlanSource.Rail).GroupBy(m => m.SourceId).Select(g => (First: g.First(), Wagons: g.Max(m => m.Wagons), Keys: g.Select(m => m.Key).ToList())).ToList();
            foreach (var t in trains)
            {
                var together = trains.Where(o => o.First.StartUtc <= t.First.StartUtc && o.First.EndUtc > t.First.StartUtc).ToList(); var count = together.Sum(o => o.Wagons);
                if (count > x.RailPlaces && together.Count > 1 && !issues.Any(i => i.Kind == PlanIssueKind.RailPlaces && i.AtUtc == t.First.StartUtc)) Add(string.Join("+", together.Select(o => o.First.SourceId).Order()), PlanIssueKind.RailPlaces, t.First.StartUtc, together.Min(o => o.First.EndUtc), $"Od {T(t.First.StartUtc)} na pretakalištu treba da stoji {count} vagona, a mesta ima {x.RailPlaces}.", "Pomerite jednu kompoziciju.", "/vagoni", null, null, together.SelectMany(o => o.Keys));
            }
        }

        // ----- Kamioni: termini, ruke i ostrva -----
        // Ostrvo ili ruka zatvoreni deo vremena primaju srazmerno manje vozila.
        decimal ArmMinutes(IEnumerable<PlanArm> arms, DateTime from, DateTime to) => arms.Sum(a => Minutes(from, to) - Shut(x, from, to, c => OnArm(c, a)));
        var working = x.Arms.Where(a => a.Working && x.Bays.Any(b => b.Id == a.BayId && b.Working)).ToList(); var slots = new List<PlanSlotResult>();
        foreach (var slot in x.Visits.Where(v => v.Loading).GroupBy(v => (v.StartUtc, v.EndUtc)).OrderBy(g => g.Key.StartUtc))
        {
            var capacity = BayCapacity(x, slot.Key.StartUtc, slot.Key.EndUtc); var n = slot.Count(); var over = n > capacity; slots.Add(new(slot.Key.StartUtc, slot.Key.EndUtc, n, capacity, over));
            if (over) Add($"{slot.Key.StartUtc:yyyyMMddHHmm}", PlanIssueKind.SlotOverload, slot.Key.StartUtc, slot.Key.EndUtc, $"U terminu {T(slot.Key.StartUtc)} je zakazano {n} vozila, a ostrva mogu da prime {Math.Floor(capacity):0}.", "Pomerite deo termina.", "/termini", null, null, null, slot.OrderByDescending(v => v.AppointmentId).Take(n - (int)Math.Floor(capacity)).Select(v => v.AppointmentId));
        }
        foreach (var v in x.Visits.Where(v => v.Loading)) foreach (var material in v.MaterialIds)
        {
            if (!goods.TryGetValue(material, out var g)) continue;
            if (working.All(a => !a.MaterialIds.Contains(material) || x.Closures.Any(c => OnArm(c, a) && Cross(c.FromUtc, c.ToUtc, v.StartUtc, v.EndUtc)))) Add($"{v.AppointmentId}:{material}", PlanIssueKind.NoArm, v.StartUtc, null, $"Vozilo {v.Vehicle} ima termin {T(v.StartUtc)}, a robu {g.Name} tada ne toči nijedna ruka.", "Pomerite termin ili osposobite ruku.", "/termini", null, material, null, new[] { v.AppointmentId });
            else if (sim.Goods[material].At(v.StartUtc) <= Crumb) Add($"{v.AppointmentId}:{material}", PlanIssueKind.VisitWithoutGoods, v.StartUtc, null, $"Vozilo {v.Vehicle} ima termin {T(v.StartUtc)}, a robe {g.Name} tada neće biti.", "Pomerite termin za posle prijema.", "/termini", null, material, null, new[] { v.AppointmentId });
        }
        var load = x.Days.Select((d, i) => new PlanLoad(d.Day, Math.Round((i < x.Vehicles.Count ? x.Vehicles[i] : 0) * x.DemandFactor, 1), BayCapacity(x, d.WorkFromUtc, d.WorkToUtc))).ToList();
        foreach (var (l, d) in load.Zip(x.Days).Where(p => p.First.Vehicles > p.First.Capacity).Take(3)) Add($"{l.Day:yyyyMMdd}", PlanIssueKind.DayOverload, d.WorkFromUtc, d.WorkToUtc, $"Dana {D(l.Day)} se očekuje {N(l.Vehicles)} vozila, a ostrva mogu da prime {Math.Floor(l.Capacity):0}.", "Produžite rad ili deo otpreme pomerite na drugi dan.", "/termini");
        if (x.LitersPerVehicle is > 0) foreach (var g in x.Goods)
        {
            var arms = working.Where(a => a.MaterialIds.Contains(g.MaterialId)).ToList(); if (x.Arms.All(a => !a.MaterialIds.Contains(g.MaterialId))) continue;
            for (var i = 0; i < x.Days.Count; i++)
            {
                var vehicles = g.Forecast.Points[i].Expected * x.DemandFactor / x.LitersPerVehicle.Value; var capacity = Math.Round(ArmMinutes(arms, x.Days[i].WorkFromUtc, x.Days[i].WorkToUtc) / x.ServiceMinutes, 1); if (vehicles < 1 || vehicles <= capacity) continue;
                Add($"{g.MaterialId}", PlanIssueKind.ArmOverload, x.Days[i].WorkFromUtc, null, $"Ruke za robu {g.Name} mogu da prime {Math.Floor(capacity):0} vozila na dan, a {D(x.Days[i].Day)} se očekuje {N(Math.Ceiling(vehicles))}.", "Osposobite ruku ili deo otpreme pomerite na drugi dan.", "/plan?strana=linija", null, g.MaterialId); break;
            }
        }

        var hitMoves = issues.Where(i => i.Kind is not (PlanIssueKind.StockOut or PlanIssueKind.StockLow)).SelectMany(i => i.Moves).ToHashSet();
        return new(x.NowUtc, x.Days.Select(d => d.Day).ToList(), results, x.Tanks.Select(t => new PlanTankResult(t.Id, t.Name, t.MaterialId, t.CapacityL, t.InService, active.Contains(t.Id), sim.TankClose(t.Id))).ToList(),
            x.Moves.OrderBy(m => m.StartUtc).Select(m => new PlanMoveResult(m.Key, m.Source, m.SourceId, m.Label, m.Lane, m.Direction, m.MaterialId, Math.Round(m.QuantityL), m.StartUtc, m.EndUtc, m.Route, sim.Uses(m.Key), hitMoves.Contains(m.Key))).ToList(), slots, load, issues.OrderBy(i => i.AtUtc).ThenBy(i => i.Key, StringComparer.Ordinal).ToList())
        {
            Closures = x.Closures.OrderBy(c => c.FromUtc).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => new PlanClosureResult(c.Key, c.Kind, c.Place switch { PlaceKind.Tank => tanks.GetValueOrDefault(c.PlaceId)?.Name, PlaceKind.Arm => x.Arms.FirstOrDefault(a => a.Id == c.PlaceId)?.Name, _ => x.Bays.FirstOrDefault(b => b.Id == c.PlaceId)?.Name } ?? "-", c.Label, c.FromUtc, c.ToUtc, c.Route, issues.Any(i => i.Key.EndsWith(":" + c.Key, StringComparison.Ordinal)))).ToList()
        };
        static string Pair(int a, int b) => a < b ? $"{a}:{b}" : $"{b}:{a}";
        static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
        static bool Blends(PlanMove m, int tank) => m.Source == PlanSource.Blend && m.TankId == tank;
        static bool Fills(PlanMove m, int tank) => m.Source is PlanSource.Transfer or PlanSource.Blend ? m.TankId == tank : m.Direction == TransactionDirection.Receipt;
    }

    /// <summary>Koliko vozila ostrva mogu da prime u periodu, bez vremena u kome su zatvorena.</summary>
    public static decimal BayCapacity(PlanInput x, DateTime from, DateTime to) => Math.Round(x.Bays.Where(b => b.Working).Sum(b => b.Vehicles * (Minutes(from, to) - Shut(x, from, to, c => c.Place == PlaceKind.Bay && c.PlaceId == b.Id))) / x.ServiceMinutes, 1);
    private static decimal Minutes(DateTime from, DateTime to) => (decimal)Math.Max(0, (to - from).TotalMinutes);
    private static bool OnArm(PlanClosure c, PlanArm a) => c.Place == PlaceKind.Arm && c.PlaceId == a.Id || c.Place == PlaceKind.Bay && c.PlaceId == a.BayId;
    private static bool Shuts(PlanClosure c, int tank, DateTime from, DateTime to) => c.Place == PlaceKind.Tank && c.PlaceId == tank && c.FromUtc < to && from < c.ToUtc;
    /// <summary>Pretovar u određen rezervoar, ili iz njega, dok je taj zatvoren. Mešanje ne smeta samo sebi.</summary>
    private static bool Hits(PlanClosure c, PlanMove m) => !Own(c, m) && (m.TankId is { } a && Shuts(c, a, m.StartUtc, m.EndUtc) || m.FromTankId is { } b && Shuts(c, b, m.StartUtc, m.EndUtc));
    private static bool Own(PlanClosure c, PlanMove m) => c.Kind == PlanClosureKind.Blend && m.Source == PlanSource.Blend && c.SourceId == m.SourceId;
    /// <summary>Koliko minuta perioda je mesto zatvoreno; dve dozvole na istom mestu u isto vreme broje se jednom.</summary>
    private static decimal Shut(PlanInput x, DateTime from, DateTime to, Func<PlanClosure, bool> which)
    {
        decimal sum = 0; var at = from;
        foreach (var c in x.Closures.Where(c => which(c) && c.FromUtc < to && c.ToUtc > from).OrderBy(c => c.FromUtc)) { var a = Later(at, c.FromUtc); var b = c.ToUtc < to ? c.ToUtc : to; if (b <= a) continue; sum += Minutes(a, b); at = b; }
        return sum;
    }

    /// <summary>Kada bi ceo prijem stao, ako bi se njime sačekalo. Računa se plan bez njega; prvo slobodno mesto posle najave je odgovor.</summary>
    private static DateTime? RoomFrom(PlanInput x, HashSet<int> active, PlanMove m)
    {
        var without = new Simulation(x with { Moves = x.Moves.Where(o => o.Key != m.Key).ToList() }, active, false); var tanks = x.Tanks.Where(t => t.MaterialId == m.MaterialId && t.InService && (t.Commingled || t.OwnerId == m.OwnerId)).ToList();
        for (var i = 0; i < without.Steps; i++) { var at = Later(Base(x).AddHours(i), x.NowUtc); if (at >= m.StartUtc && tanks.Where(t => !x.Closures.Any(c => Shuts(c, t.Id, at, at.AddHours(1)))).Sum(t => t.CapacityL - without.Level(t.Id, i)) >= m.QuantityL) return at; }
        return null;
    }

    /// <summary>Računa se po punim satima od ponoći po vremenu terminala, da se sat nikad ne deli na dva dana.</summary>
    private static DateTime Base(PlanInput x) => x.Days[0].StartUtc.AddHours(Math.Max(0, Math.Floor((x.NowUtc - x.Days[0].StartUtc).TotalHours)));
    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    private static PlanOrder? Order(PlanInput x, PlanGoods g, GoodsLine s, List<PlanTank> tanks)
    {
        if (s.LowUtc is not { } low) return null;
        var at = Math.Max(0, x.Days.ToList().FindIndex(d => low < d.EndUtc)); var need = x.Days[at].Day; var today = x.Days[0].Day; var reasons = new List<string>(); DateOnly? latest = g.LeadDays is { } lead ? need.AddDays(-lead) : null; var late = latest < today;
        // Posle kraja horizonta se uzima prosečan dan, da predlog ne zavisi od toga koliko daleko se gleda.
        decimal demand = 0; for (var i = 0; i < x.CoverDays; i++) demand += at + i < x.Days.Count ? g.Forecast.Points[at + i].Expected * x.DemandFactor : g.Forecast.DailyL * x.DemandFactor;
        var stock = s.Close[at]; var room = Math.Max(0, tanks.Where(t => t.InService).Sum(t => t.CapacityL) - stock); var coming = s.In.Skip(at + 1).Take(x.CoverDays).Sum(); var wanted = Math.Max(0, demand + g.SafetyL - stock - coming); var quantity = Math.Min(wanted, room);
        if (g.LotL is > 0) { var lots = Math.Ceiling(quantity / g.LotL.Value); if (lots * g.LotL.Value > room) lots = Math.Floor(room / g.LotL.Value); quantity = lots * g.LotL.Value; } else quantity = Math.Floor(quantity / 1000) * 1000;
        string D(DateOnly d) => d.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture);
        reasons.Add($"Zaliha pada ispod sigurnosne ({N(g.SafetyL)} L) dana {D(need)}");
        if (coming > 0) reasons.Add(wanted <= 0 ? "Najavljeni prijemi pokrivaju potrebu, ali stižu kasno: ubrzajte ih umesto nove porudžbine." : $"Od najavljenih prijema je uračunato {N(coming)} L.");
        if (wanted > 0) reasons.Add(latest is not { } day ? "Upišite rok isporuke da bi se izračunalo do kada treba naručiti." : late ? $"Uz rok isporuke od {g.LeadDays} dana trebalo je naručiti do {D(day)}" : $"Uz rok isporuke od {g.LeadDays} dana naručite najkasnije {D(day)}");
        if (wanted > 0) reasons.Add($"Količina pokriva {x.CoverDays} dana otpreme i vraća sigurnosnu zalihu.");
        if (wanted > room) reasons.Add($"Potrebno je {N(wanted)} L, a u rezervoare staje {N(room)} L.");
        if (g.UndatedInL > 0) reasons.Add($"Već je naručeno {N(g.UndatedInL)} L bez najavljenog dolaska; to nije uračunato.");
        return new(need, latest, late, quantity, reasons);
    }

    private static readonly string[] DayNames = { "ponedeljak", "utorak", "sreda", "četvrtak", "petak", "subota", "nedelja" };
    /// <summary>Kako je prognoza nastala, rečima i po pravilima; svi brojevi su iz samog računa.</summary>
    public static List<string> Explain(DemandForecast f)
    {
        var list = new List<string>(); string P(decimal v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
        if (f.Basis == DemandBasis.None) list.Add($"Istorije nema dovoljno za prognozu: ima {f.HistoryDays} dana, a treba bar {DemandForecaster.MinDays}. Računa se samo ono što je zakazano i naručeno.");
        else if (f.Basis == DemandBasis.Average) list.Add($"Istorije ima samo {f.HistoryDays} dana, pa je prognoza prosek tih dana: {N(f.DailyL)} L. Za razliku među danima u nedelji treba bar {DemandForecaster.WeeklyDays}.");
        else
        {
            list.Add($"Poslednjih {DemandForecaster.WeeklyDays} dana je prosečno otpremano {N(f.DailyL)} L na dan.");
            int best = Array.IndexOf(f.Weekdays, f.Weekdays.Max()), worst = Array.IndexOf(f.Weekdays, f.Weekdays.Min()); if (best != worst) list.Add($"Najviše ide u {DayNames[best]} ({P(f.Weekdays[best] * 100)} % proseka), a najmanje u {DayNames[worst]} ({P(f.Weekdays[worst] * 100)} %).");
            list.Add(f.TrendPercent is not { } g ? $"Kretanje nije uračunato: za to treba bar {DemandForecaster.TrendDays} dana istorije." : Math.Abs(g) < 1 ? "Otprema se u poslednja dva meseca nije bitno menjala." : g > 0 ? $"Otprema je porasla {P(g)} % u odnosu na četiri nedelje ranije; u prognozu ulazi najviše polovina toga." : $"Otprema je pala {P(-g)} % u odnosu na četiri nedelje ranije; u prognozu ulazi najviše polovina toga.");
        }
        if (f.Basis != DemandBasis.None) list.Add(f.Checks > 0 ? $"Raspon je iz greške istog računa na ranijim danima: u 8 od 10 provera stvarna otprema je bila u njemu. Provera je bilo {f.Checks}." : "Raspon je najmanja i najveća dnevna otprema iz istorije, jer za proveru računa još nema dovoljno dana.");
        var known = f.Points.Count(p => p.Known > p.Statistical && p.Known > 0); if (known > 0 && f.Basis != DemandBasis.None) list.Add($"Dana kada je zakazano i naručeno više od toga: {known}. Tada važi zakazana količina.");
        return list;
    }

    private sealed class GoodsLine
    {
        private readonly decimal[] _level; private readonly DateTime _start;
        public GoodsLine(int days, int steps, DateTime start) { In = new decimal[days]; Out = new decimal[days]; Close = new decimal[days]; Outside = new decimal[days]; _level = new decimal[steps]; _start = start; }
        public readonly decimal[] In, Out, Close, Outside; public DateTime? LowUtc, OutUtc, ActiveEmptyUtc, HeldUtc; public decimal Held;
        public void Set(int step, decimal level) => _level[step] = level;
        /// <summary>Stanje u trenutku; posle horizonta poslednje izračunato.</summary>
        public decimal At(DateTime utc) => _level[Math.Clamp((int)(utc - _start).TotalHours - 1, 0, _level.Length - 1)];
    }

    /// <summary>Stanje svih rezervoara sat po sat.</summary>
    private sealed class Simulation
    {
        public readonly int Steps; public readonly Dictionary<int, GoodsLine> Goods = new();
        public readonly Dictionary<string, decimal> Lost = new(), Spill = new(), Short = new();
        private readonly Dictionary<int, decimal[]> _levels = new(); private readonly Dictionary<string, Dictionary<int, decimal>> _uses = new(); private readonly List<int> _dayEnds = new(); private readonly Dictionary<string, int> _filling = new();
        public decimal Level(int tank, int step) => _levels[tank][step];
        public List<decimal> TankClose(int tank) => _dayEnds.Select(e => Math.Round(_levels[tank][e])).ToList();
        public IEnumerable<int> Used(string key) => _uses.TryGetValue(key, out var u) ? u.Where(p => p.Value > Crumb).Select(p => p.Key) : Array.Empty<int>();
        public List<PlanTankUse> Uses(string key) => _uses.TryGetValue(key, out var u) ? u.Where(p => p.Value > Crumb).Select(p => new PlanTankUse(p.Key, Math.Round(p.Value))).ToList() : new();

        public Simulation(PlanInput x, HashSet<int> active, bool high)
        {
            var end = x.Days[^1].EndUtc; var start = Base(x); Steps = Math.Max(1, (int)Math.Ceiling((end - start).TotalHours)); var level = x.Tanks.ToDictionary(t => t.Id, t => t.StockL); foreach (var t in x.Tanks) _levels[t.Id] = new decimal[Steps];
            foreach (var g in x.Goods) { Goods[g.MaterialId] = new(x.Days.Count, Steps, start); }
            var byMaterial = x.Tanks.Where(t => t.InService).GroupBy(t => t.MaterialId).ToDictionary(g => g.Key, g => g.ToList()); List<PlanTank> Of(int material) => byMaterial.GetValueOrDefault(material) ?? new();
            var moves = x.Moves.Where(m => !m.InDemand && m.EndUtc > x.NowUtc && Goods.ContainsKey(m.MaterialId)).OrderBy(m => m.StartUtc).ThenBy(m => m.Key, StringComparer.Ordinal).ToList(); var day = 0;
            for (var i = 0; i < Steps; i++)
            {
                DateTime from = Later(start.AddHours(i), x.NowUtc), to = start.AddHours(i + 1); while (day < x.Days.Count - 1 && from >= x.Days[day].EndUtc) { _dayEnds.Add(Math.Max(0, i - 1)); day++; }
                // Sat u kome je rezervoar makar delom zatvoren računa se kao zatvoren.
                var shut = x.Closures.Count == 0 ? new() : x.Closures.Where(c => c.Place == PlaceKind.Tank && c.FromUtc < to && from < c.ToUtc).ToList(); bool IsOpen(PlanTank t) => shut.Count == 0 || shut.All(c => c.PlaceId != t.Id);
                foreach (var m in moves)
                {
                    if (m.StartUtc >= to || m.EndUtc <= from) continue; var begin = m.StartUtc < x.NowUtc ? x.NowUtc : m.StartUtc; var share = Share(from, to, begin, m.EndUtc); if (share <= 0) continue; var q = m.QuantityL * share;
                    if (m.Source == PlanSource.Blend) Blend(m, q, shut, day); else if (m.Source == PlanSource.Transfer && shut.Any(c => c.PlaceId == m.FromTankId || c.PlaceId == m.TankId)) continue; else if (m.Source == PlanSource.Transfer) { if (m.FromTankId is { } a && m.TankId is { } b && level.ContainsKey(a) && level.ContainsKey(b)) { var moved = Math.Max(0, Math.Min(q, Math.Min(level[a], x.Tanks.First(t => t.Id == b).CapacityL - level[b]))); level[a] -= moved; level[b] += moved; Use(m.Key, a, moved); Use(m.Key, b, moved); } }
                    else if (m.Direction == TransactionDirection.Receipt) { var lost = Fill(m, q, IsOpen); Goods[m.MaterialId].In[day] += q - lost; }
                    else { var left = Take(Of(m.MaterialId).Where(IsOpen).OrderByDescending(t => t.Id == m.TankId).ThenByDescending(t => level[t.Id]), q, (t, got) => Use(m.Key, t.Id, got)); if (left > 0) Plus(Short, m.Key, left); Goods[m.MaterialId].Out[day] += q - left; }
                }
                foreach (var g in x.Goods)
                {
                    var p = g.Forecast.Points[day]; var total = (high ? p.High : p.Expected) * x.DemandFactor; if (day == 0) total = Math.Max(0, total - g.DoneTodayL); var need = total * Work(x, day, from, to); var line = Goods[g.MaterialId];
                    if (need > 0)
                    {
                        var whole = Of(g.MaterialId); var all = whole.Where(IsOpen).ToList(); var main = all.Where(t => active.Contains(t.Id)).ToList(); if (!whole.Any(t => active.Contains(t.Id))) main = all; var held = whole.Where(t => !IsOpen(t)).Sum(t => level[t.Id]);
                        var left = Take(main.OrderByDescending(t => level[t.Id]), need, null); if (left > Crumb && main.Count < all.Count) { var before = left; left = Take(all.Where(t => !main.Contains(t)).OrderByDescending(t => level[t.Id]), left, null); if (before - left > Crumb && !whole.Any(t => active.Contains(t.Id) && !IsOpen(t) && level[t.Id] > Crumb)) { line.ActiveEmptyUtc ??= from; line.Outside[day] += before - left; } }
                        line.Out[day] += need - left; if (left > Crumb && held >= left) { line.HeldUtc ??= from; line.Held += left; } else if (left > Crumb) line.OutUtc ??= from;
                    }
                    var now = Of(g.MaterialId).Sum(t => level[t.Id]); line.Set(i, now); line.Close[day] = now; if (now < g.SafetyL - Crumb) line.LowUtc ??= from;
                }
                foreach (var (id, v) in level) _levels[id][i] = v;
            }
            while (_dayEnds.Count < x.Days.Count) _dayEnds.Add(Steps - 1);

            // Mešanje: roba napušta svoju vrstu i nastavlja kao roba odredišnog rezervoara. Dok je neki od rezervoara zatvoren zbog radova, ne prepumpava se.
            void Blend(PlanMove m, decimal q, List<PlanClosure> shut, int day)
            {
                if (m.FromTankId is not { } a || m.TankId is not { } b || !level.ContainsKey(a) || !level.ContainsKey(b) || shut.Any(c => !Own(c, m) && (c.PlaceId == a || c.PlaceId == b))) return;
                PlanTank source = x.Tanks.First(t => t.Id == a), target = x.Tanks.First(t => t.Id == b); var has = Math.Max(0, Math.Min(q, level[a])); var moved = Math.Max(0, Math.Min(has, target.CapacityL - level[b]));
                if (q > has) Plus(Short, m.Key, q - has); if (has > moved) Plus(Lost, m.Key, has - moved); level[a] -= moved; level[b] += moved; Use(m.Key, a, moved); Use(m.Key, b, moved);
                if (source.MaterialId == target.MaterialId) return; if (Goods.TryGetValue(source.MaterialId, out var from)) from.Out[day] += moved; if (Goods.TryGetValue(target.MaterialId, out var into)) into.In[day] += moved;
            }
            decimal Fill(PlanMove m, decimal q, Func<PlanTank, bool> open)
            {
                while (q > 0)
                {
                    decimal Free(PlanTank t) => t.CapacityL - level[t.Id]; var fit = Of(m.MaterialId).Where(t => open(t) && (t.Commingled || t.OwnerId == m.OwnerId) && Free(t) > 0).ToList(); PlanTank? tank = fit.FirstOrDefault(t => t.Id == m.TankId);
                    tank ??= _filling.TryGetValue(m.Key, out var current) ? fit.FirstOrDefault(t => t.Id == current) : null; tank ??= fit.OrderBy(t => active.Contains(t.Id)).ThenByDescending(Free).ThenBy(t => t.Id).FirstOrDefault();
                    if (tank is null) { Plus(Lost, m.Key, q); if (m.TankId is not null) Plus(Spill, m.Key, q); return q; }
                    var put = Math.Min(q, Free(tank)); level[tank.Id] += put; q -= put; _filling[m.Key] = tank.Id; Use(m.Key, tank.Id, put); if (m.TankId is { } wanted && wanted != tank.Id) Plus(Spill, m.Key, put);
                }
                return 0;
            }
            decimal Take(IEnumerable<PlanTank> from, decimal q, Action<PlanTank, decimal>? used)
            {
                foreach (var t in from.ToList()) { if (q <= 0) break; var get = Math.Min(q, Math.Max(0, level[t.Id])); if (get <= 0) continue; level[t.Id] -= get; q -= get; used?.Invoke(t, get); }
                return q;
            }
        }
        private void Use(string key, int tank, decimal q) { var u = _uses.TryGetValue(key, out var x) ? x : _uses[key] = new(); u[tank] = u.GetValueOrDefault(tank) + q; }
        private static void Plus(Dictionary<string, decimal> d, string key, decimal q) => d[key] = d.GetValueOrDefault(key) + q;
        private static decimal Share(DateTime from, DateTime to, DateTime a, DateTime b)
        {
            var total = (b - a).Ticks; if (total <= 0) return 0; var lo = from > a ? from : a; var hi = to < b ? to : b; return hi <= lo ? 0 : (decimal)(hi - lo).Ticks / total;
        }
        /// <summary>Otprema dana ide u radno vreme; kada je ono već prošlo, u ostatak dana.</summary>
        private static decimal Work(PlanInput x, int day, DateTime from, DateTime to)
        {
            var d = x.Days[day]; var a = d.WorkFromUtc > x.NowUtc ? d.WorkFromUtc : x.NowUtc; return a < d.WorkToUtc ? Share(from, to, a, d.WorkToUtc) : Share(from, to, d.StartUtc > x.NowUtc ? d.StartUtc : x.NowUtc, d.EndUtc);
        }
    }
}
