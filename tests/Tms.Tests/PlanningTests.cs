using System.Diagnostics;
using System.Text.Json;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Planning;
using Tms.Infrastructure;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Planiranje unapred: prognoza, stanje, sudari, „šta ako“ i plan dana (docs/planiranje.md).</summary>
public class PlanningTests
{
    private static readonly DateOnly Today = new(2026, 3, 10); private static readonly DateTime Now = new(2026, 3, 10, 8, 0, 0, DateTimeKind.Utc);
    private static string En(string s) => MessageCatalog.Translate(s, "en");
    private static List<decimal> Flat(int days, decimal q) => Enumerable.Repeat(q, days).ToList();

    // ----- Račun bez skladišta -----
    private static PlanInput Input(IEnumerable<PlanMove>? moves = null, decimal stock = 100_000, decimal daily = 10_000, int? lead = 3, decimal? lot = null, params PlanTank[] more)
    {
        var days = Enumerable.Range(0, 21).Select(i => { var d = Today.AddDays(i).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); return new PlanDay(Today.AddDays(i), d, d.AddDays(1), d.AddHours(6), d.AddHours(18)); }).ToList();
        return new(Now, days, new[] { new PlanGoods(1, "Dizel", DemandForecaster.Run(Flat(60, daily), Today, 21, null), 0, 20_000, lead, lot, 0) }, new[] { new PlanTank(1, "T1", 1, 5, 200_000, stock, true, true, true) }.Concat(more).ToList(),
            new[] { new PlanArm(1, "R1", 1, new[] { 1 }, new[] { 1 }, true) }, new[] { new PlanBay(1, "A1", 1, true) }, (moves ?? Array.Empty<PlanMove>()).ToList(), Array.Empty<PlanVisit>());
    }
    private static PlanMove Ship(int id, double fromHours, decimal q, double hours = 10, int berth = 1, int? tank = null) => new($"v{id}:1", PlanSource.Vessel, id, $"Brod B{id} (BR-{id})", "Vez 1", TransactionDirection.Receipt, 1, 5, q, Now.AddHours(fromHours), Now.AddHours(fromHours + hours), "/pristan") { BerthId = berth, TankId = tank };

    [Fact(DisplayName = "prognoza: bez dovoljno istorije to i piše, a zakazano se ipak računa")]
    public void Malo_istorije()
    {
        var none = DemandForecaster.Run(Flat(3, 1000), Today, 14, Flat(14, 500).ToArray()); Equal(DemandBasis.None, none.Basis); All(none.Points, p => Equal(500, p.Expected)); Contains("Istorije nema dovoljno", PlanEngine.Explain(none)[0]);
        var some = DemandForecaster.Run(Flat(10, 1000), Today, 14, null); Equal(DemandBasis.Average, some.Basis); Equal(1000, some.Points[5].Expected); Contains("prosek tih dana", PlanEngine.Explain(some)[0]);
    }

    [Fact(DisplayName = "prognoza: dan u nedelji, kretanje i raspon dolaze iz istorije, a zakazano je donja granica")]
    public void Dan_u_nedelji()
    {
        var history = Enumerable.Range(0, 120).Select(i => Today.AddDays(i - 120)).Select(d => d.DayOfWeek == DayOfWeek.Sunday ? 0m : d.DayOfWeek == DayOfWeek.Friday ? 2000m : 1000m).ToList(); var known = new decimal[14]; known[1] = 9000;
        var f = DemandForecaster.Run(history, Today, 14, known); Equal(DemandBasis.Weekly, f.Basis); decimal On(DayOfWeek d) => f.Points.Last(p => p.Day.DayOfWeek == d).Expected;
        True(On(DayOfWeek.Sunday) < 50 && Math.Abs(On(DayOfWeek.Friday) - 2000) < 100 && Math.Abs(On(DayOfWeek.Monday) - 1000) < 60); Equal(9000, f.Points[1].Expected); True(f.Checks > 0); All(f.Points, p => True(p.Low <= p.Expected && p.Expected <= p.High));
        var up = DemandForecaster.Run(Enumerable.Range(0, 120).Select(i => i < 92 ? 1000m : 1200m).ToList(), Today, 14, null); True(up.TrendPercent is > 15 and < 25); Contains(PlanEngine.Explain(up), x => x.StartsWith("Otprema je porasla"));
    }

    [Fact(DisplayName = "stanje unapred: dan kada robe nestaje, najkasniji dan za porudžbinu i količina")]
    public void Porudzbina()
    {
        var g = PlanEngine.Run(Input(lot: 50_000)).Goods.Single(); Equal(new DateOnly(2026, 3, 19), DateOnly.FromDateTime(g.OutUtc!.Value).AddDays(-1)); True(g.LowUtc < g.OutUtc && g.EarliestOutUtc <= g.OutUtc);
        var o = g.Order!; Equal(DateOnly.FromDateTime(g.LowUtc!.Value), o.NeedDay); Equal(o.NeedDay.AddDays(-3), o.LatestDay); False(o.Late); Equal(0, o.QuantityL % 50_000); True(o.QuantityL >= 140_000);
        True(PlanEngine.Run(Input(stock: 25_000)).Goods.Single().Order!.Late); Null(PlanEngine.Run(Input(lead: null)).Goods.Single().Order!.LatestDay); Null(PlanEngine.Run(Input(stock: 200_000, daily: 1000)).Goods.Single().Order);
        // Zaliha na kraju dana je zaliha na početku, plus ulaz, minus izlaz.
        var level = g.StockL; foreach (var d in g.Days) { level += d.InL - d.OutL; True(Math.Abs(level - d.CloseL) <= 21); }
    }

    [Fact(DisplayName = "sudari: nema mesta za prijem, dva broda na vezu, zaustavljen utovar i prazan rezervoar iz kog se toči")]
    public void Sudari()
    {
        var full = PlanEngine.Run(Input(new[] { Ship(1, 24, 150_000) }, stock: 180_000)); var i = Single(full.Issues, x => x.Kind == PlanIssueKind.NoRoom); True(i.QuantityL > 90_000); Contains("Mesta za celu količinu ima od", i.Advice); NotNull(full.Goods[0].NextArrival!.RoomFromUtc); True(full.Moves.Single().Conflict);
        var two = PlanEngine.Run(Input(new[] { Ship(1, 24, 10_000), Ship(2, 30, 10_000), Ship(3, 30, 10_000, berth: 2) })); Single(two.Issues, x => x.Kind == PlanIssueKind.BerthOverlap); Contains(two.Issues, x => x.Kind == PlanIssueKind.TankBusy); Contains(two.Issues, x => x.Kind == PlanIssueKind.LoadingStopped);
        var other = new PlanTank(2, "T2", 1, 5, 200_000, 150_000, true, true, true); var dry = PlanEngine.Run(Input(stock: 5_000, daily: 5_000, more: other)); Contains(dry.Issues, x => x.Kind == PlanIssueKind.ActiveTankEmpty); DoesNotContain(dry.Issues, x => x.Kind == PlanIssueKind.StockOut);
        DoesNotContain(PlanEngine.Run(Input(new[] { Ship(1, 24, 10_000) })).Issues, x => x.Kind is PlanIssueKind.NoRoom or PlanIssueKind.BerthOverlap);
    }

    private static PlanClosure Shut(PlaceKind place, int id, double from, double hours, PlanClosureKind kind = PlanClosureKind.Permit, int source = 1) => new(kind == PlanClosureKind.Blend ? $"m{source}" : $"d{source}:{place}{id}", kind, source, place, id, Now.AddHours(from), Now.AddHours(from + hours), kind == PlanClosureKind.Blend ? $"Mešanje M-00000{source}" : $"Dozvola DR-00000{source}", "/x", false);

    [Fact(DisplayName = "radovi: dok je rezervoar zatvoren ne toči se, roba ostaje u zalihi i ne predlaže se porudžbina; drugi otvoren rezervoar sprečava zastoj")]
    public void Zatvoren_rezervoar()
    {
        var x = Input() with { Closures = new[] { Shut(PlaceKind.Tank, 1, 24, 6) } }; var plan = PlanEngine.Run(x); var free = PlanEngine.Run(Input()); var tomorrow = plan.Goods.Single().Days[1];
        var stop = Single(plan.Issues, i => i.Kind == PlanIssueKind.LoadingStopped); Equal(Now.AddHours(24), stop.AtUtc); Equal(Now.AddHours(30), stop.UntilUtc); var held = Single(plan.Issues, i => i.Kind == PlanIssueKind.StockHeld); True(held.QuantityL is > 4_500 and < 5_500, $"{held.QuantityL}");
        DoesNotContain(plan.Issues, i => i.Kind == PlanIssueKind.StockOut && i.AtUtc < Now.AddDays(3)); True(tomorrow.OutL is > 4_500 and < 5_500, $"{tomorrow.OutL}"); True(plan.Goods.Single().LowUtc >= free.Goods.Single().LowUtc); Equal(10_000, plan.Goods.Single().Days[2].OutL); True(Single(plan.Closures).Conflict);
        var second = new PlanTank(2, "T2", 1, 5, 200_000, 100_000, true, true, true); var two = PlanEngine.Run(Input(more: second) with { Closures = x.Closures, Arms = new[] { new PlanArm(1, "R1", 1, new[] { 1, 2 }, new[] { 1 }, true) } });
        DoesNotContain(two.Issues, i => i.Kind is PlanIssueKind.LoadingStopped or PlanIssueKind.StockHeld or PlanIssueKind.ActiveTankEmpty); Equal(10_000, two.Goods.Single().Days[1].OutL); False(Single(two.Closures).Conflict);
        // Noću se ne toči, pa radovi tada ničemu ne smetaju.
        Empty(PlanEngine.Run(Input() with { Closures = new[] { Shut(PlaceKind.Tank, 1, 12, 6) } }).Issues.Where(i => i.Kind is PlanIssueKind.LoadingStopped or PlanIssueKind.StockHeld));
    }

    [Fact(DisplayName = "radovi: ostrvo zatvoreno pola dana prima upola manje vozila, a termin u to vreme nema ruku")]
    public void Zatvoreno_ostrvo()
    {
        var visit = new PlanVisit(1, "TR-1", "NI 1", Now.AddHours(24), Now.AddHours(25), true, new[] { 1 }); var x = Input() with { Visits = new[] { visit } }; var open = PlanEngine.Run(x); DoesNotContain(open.Issues, i => i.Kind is PlanIssueKind.NoArm or PlanIssueKind.SlotOverload);
        // Dve dozvole na istom ostrvu u isto vreme ne skidaju isto vreme dvaput.
        var plan = PlanEngine.Run(x with { Closures = new[] { Shut(PlaceKind.Bay, 1, 22, 6), Shut(PlaceKind.Bay, 1, 23, 5, source: 2) } }); Equal(open.Load[1].Capacity / 2, plan.Load[1].Capacity); Equal(open.Load[2].Capacity, plan.Load[2].Capacity); Contains(plan.Issues, i => i.Kind == PlanIssueKind.NoArm); Contains(plan.Issues, i => i.Kind == PlanIssueKind.SlotOverload);
        Contains(PlanEngine.Run(x with { Closures = new[] { Shut(PlaceKind.Arm, 1, 22, 6) } }).Issues, i => i.Kind == PlanIssueKind.NoArm);
    }

    [Fact(DisplayName = "mešanje: sastojak izlazi iz svoje robe i ulazi u odredišnu, a prijem u rezervoar u kome se meša je sudar")]
    public void Mesanje_u_planu()
    {
        var fame = new PlanTank(2, "T2", 2, 5, 50_000, 20_000, true, true, true); PlanMove Blend(decimal q) => new("m1:1", PlanSource.Blend, 1, "Mešanje M-000001", "Mešanje", TransactionDirection.Receipt, 2, 5, q, Now, Now.AddHours(1), "/mesanje") { FromTankId = 2, TankId = 1 };
        PlanInput With(decimal q, params PlanMove[] more) { var x = Input(more.Prepend(Blend(q)), more: fame); return x with { Goods = x.Goods.Append(new PlanGoods(2, "FAME", DemandForecaster.Run(new List<decimal>(), Today, 21, null), 0, 0, null, null, 0)).ToList(), Closures = new[] { Shut(PlaceKind.Tank, 1, 0, 3, PlanClosureKind.Blend) } }; }
        var plan = PlanEngine.Run(With(15_000)); var (diesel, bio) = (plan.Goods[0], plan.Goods[1]); Equal((15_000m, 5_000m), (bio.Days[0].OutL, bio.Days[0].CloseL)); Equal(15_000, diesel.Days[0].InL); Equal(PlanEngine.Run(Input()).Goods[0].Days[0].CloseL + 15_000, diesel.Days[0].CloseL + diesel.Days[0].OutL - PlanEngine.Run(Input()).Goods[0].Days[0].OutL);
        DoesNotContain(plan.Issues, i => i.Kind is PlanIssueKind.TankClosed or PlanIssueKind.TankBusy or PlanIssueKind.ShortForDispatch); var stop = Single(plan.Issues, i => i.Kind == PlanIssueKind.LoadingStopped); StartsWith("Počnite mešanje", stop.Advice); Empty(stop.Visits);
        Equal(10_000, Single(PlanEngine.Run(With(30_000)).Issues, i => i.Kind == PlanIssueKind.ShortForDispatch).QuantityL);
        var clash = PlanEngine.Run(With(15_000, Ship(1, 1, 10_000, 4, tank: 1))); var c = Single(clash.Issues, i => i.Kind == PlanIssueKind.TankClosed); Contains("T1 je tada zatvoren (Mešanje M-000001)", c.Text); DoesNotContain(clash.Issues, i => i.Kind is PlanIssueKind.TankBusy or PlanIssueKind.WrongTank);
        All(clash.Issues.SelectMany(i => new[] { i.Text, i.Advice }), t => NotEqual(t, En(t)));
    }

    // ----- Ceo servis -----
    private static TestWorld World(bool demo = false)
    {
        var w = new TestWorld(); var op = w.Get<IOperatorContext>(); op.Name = "Ana Anić"; op.UserId = 7; foreach (var p in Permissions.All) op.Permissions.Add(p.Key);
        if (demo) { DemoTerminal.Run(w.Sp, "sr"); DemoFeatures.Run(w.Sp, "sr"); }
        return w;
    }
    private static void History(TestWorld w, int days, int perDay, decimal litres)
    {
        var product = w.Store.Set<Product>().First(p => p.Code == "ED"); var list = new List<Transaction>();
        for (var d = days; d >= 1; d--) for (var n = 0; n < perDay; n++) w.Store.Add(new Transaction { Reference = $"H{d}-{n}", ShipmentId = 100_000 + d * 100 + n, Direction = TransactionDirection.Dispatch, ProductId = product.Id, NetVolumeL15 = litres, StartedUtc = Now.AddDays(-d).AddMinutes(n), EndedUtc = Now.AddDays(-d).AddMinutes(n + 20) });
    }
    private static string Everything(TestWorld w) => JsonSerializer.Serialize(new object[] { w.Store.Set<Transaction>().Count(), w.Store.Set<Tank>().ToList(), w.Store.Set<Sublot>().ToList(), w.Store.Set<Arm>().ToList(), w.Store.Set<Appointment>().ToList(), w.Store.Set<VesselCall>().ToList(), w.Store.Set<PipelineBatch>().ToList(), w.Store.Set<TankTransfer>().ToList(), w.Store.Set<PlanningRun>().ToList(), w.Store.Set<PlanningDayPlan>().ToList(), w.Store.Set<PlanningForecastDay>().ToList(), w.Store.Set<PlanningDemandDay>().ToList(), w.Store.Set<LogEntry>().Count() });

    [Fact(DisplayName = "istorija: godina dana se sabira jednom, a svaki sledeći račun je brz")]
    public void Brzina()
    {
        using var w = World(); History(w, 365, 40, 30_000); var s = w.Get<PlanningService>(); var clock = Stopwatch.StartNew(); s.Recalculate(); var first = clock.Elapsed;
        Equal(365, w.Store.Set<PlanningDemandDay>().Count()); Equal(40, w.Store.Set<PlanningDemandDay>().First(d => d.Day == Today.AddDays(-9)).Vehicles);
        clock.Restart(); s.Recalculate(); var second = clock.Elapsed; clock.Restart(); NotNull(s.Current()); var read = clock.Elapsed;
        True(first < TimeSpan.FromSeconds(10) && second < TimeSpan.FromSeconds(3) && read < TimeSpan.FromMilliseconds(500), $"prvi {first}, drugi {second}, čitanje {read}");
        var diesel = s.Current()!.Goods.First(g => g.MaterialId == w.Tank("T1").MaterialId); Equal(365, diesel.HistoryDays); True(Math.Abs(diesel.DailyL / 1_200_000 - 1) < 0.2m, $"prosek {diesel.DailyL}");
    }

    [Fact(DisplayName = "tačnost: prognoza se čuva, sutradan se poredi sa stvarnim, a proba unazad je označena")]
    public void Tacnost()
    {
        using var w = World(); History(w, 60, 2, 10_000); var s = w.Get<PlanningService>(); s.Recalculate(); var material = w.Tank("T1").MaterialId; var a = s.Accuracy().Goods.First(g => g.MaterialId == material && g.DaysAhead == 1); Equal(a.Count, a.Trials); True(a.ErrorPercent < 1);
        True(s.Accuracy().Goods.Any(g => g.DaysAhead == 14)); var before = w.Store.Set<PlanningForecastDay>().First(f => f.MaterialId == material && f.Day == Today.AddDays(1)); Null(before.ActualL); s.Recalculate(); Single(before.Made);
        // Sutra se otpremi dvostruko: prognoza od danas ostaje ista, a greška se vidi.
        var expected = before.Made[0].ExpectedL; w.Clock.Now = w.Clock.Now.AddDays(1); w.Store.Add(new Transaction { Reference = "X", ShipmentId = 5, Direction = TransactionDirection.Dispatch, ProductId = w.Store.Set<Product>().First(p => p.Code == "ED").Id, NetVolumeL15 = 60_000, StartedUtc = w.Now, EndedUtc = w.Now }); w.Clock.Now = w.Clock.Now.AddDays(1); s.Recalculate();
        True(before.ActualL > 50_000); Equal(expected, before.Made[0].ExpectedL); Contains(s.Accuracy().Days[material], d => d.Day == before.Day && !d.Trial); True(s.Accuracy().Goods.First(g => g.MaterialId == material && g.DaysAhead == 1).ErrorPercent > 1);
        // Poništeno točenje izlazi iz istorije, a dan unet spolja se ne dira.
        w.Store.Set<Transaction>().First(t => t.Reference == "X").Reversed = true; var outside = w.Store.Set<PlanningDemandDay>().First(d => d.Day == Today.AddDays(-2)); outside.External = true; outside.Lines = new() { new() { MaterialId = material, QuantityL = 7 } }; s.Recalculate(); Equal(0, before.ActualL); Equal(7, outside.Lines.Single().QuantityL);
    }

    [Fact(DisplayName = "šta ako: kašnjenje broda, rezervoar, ruka i potražnja menjaju plan, a nijedan podatak")]
    public void Sta_ako()
    {
        using var w = World(true); var s = w.Get<PlanningService>(); var plan = s.Current()!; var before = Everything(w); var ship = plan.Moves.First(m => m.Source == PlanSource.Vessel);
        var late = s.WhatIf(new(new() { new(PlanSource.Vessel, ship.SourceId, 30) }, null, null, null, 0)); Equal(ship.StartUtc.AddHours(30), late.Plan.Moves.First(m => m.Key == ship.Key).StartUtc);
        var out1 = s.WhatIf(new(null, new() { w.Tank("T1").Id }, null, null, 0)); NotEmpty(out1.Difference.Goods); True(out1.Plan.Goods.First(g => g.MaterialId == w.Tank("T1").MaterialId).StockL < plan.Goods.First(g => g.MaterialId == w.Tank("T1").MaterialId).StockL);
        var more = s.WhatIf(new(null, null, null, null, 50)); var diesel = w.Tank("T1").MaterialId; True(more.Plan.Goods.First(g => g.MaterialId == diesel).Days[5].Expected > plan.Goods.First(g => g.MaterialId == diesel).Days[5].Expected);
        var bays = w.Store.Set<Bay>().Where(b => b.Kind == BayKind.TruckLoading).Select(b => b.Id).ToList(); var none = s.WhatIf(new(null, null, null, bays, 0)); NotEmpty(none.Difference.Added); All(none.Plan.Load, l => Equal(0, l.Capacity));
        var same = s.WhatIf(new(null, null, null, null, 0)); Empty(same.Difference.Goods); Empty(same.Difference.Added); Empty(same.Difference.Removed);
        Throws<TmsException>(() => s.WhatIf(new(new() { new(PlanSource.Vessel, 9999, 1) }, null, null, null, 0))); Throws<TmsException>(() => s.WhatIf(new(null, null, null, null, 900))); Equal(before, Everything(w));
    }

    private static PlanningDayPlan Plan(TestWorld w, PlanTask t) { var s = w.Get<PlanningService>(); s.Recalculate(); var p = s.Today()!; p.Tasks = new() { t }; return p; }

    [Fact(DisplayName = "plan dana: prihvaćeno prepumpavanje pravi nalog za transfer kroz istu službu i isto pravo; pumpa se ne pokreće")]
    public void Prihvatanje_transfera()
    {
        using var w = World(); var s = w.Get<PlanningService>(); var op = w.Get<IOperatorContext>(); var lot = w.Store.Set<Sublot>().First(x => x.TankId == w.Tank("T2").Id && x.Active && x.RemainingQuantity > 20_000);
        PlanTask Task() => new() { Key = "transfer:x", Kind = PlanTaskKind.Transfer, Text = "a", Reason = "b", Saving = "c", FromTankId = w.Tank("T2").Id, ToTankId = w.Tank("T1").Id, SublotId = lot.Id, QuantityL = 10_000 }; var p = Plan(w, Task());
        op.Permissions.Remove(Permissions.ReceiptsOperate); Equal(403, Throws<TmsException>(() => s.Accept(new(p.Version, "transfer:x", null))).StatusCode); Empty(w.Store.Set<TankTransfer>()); op.Permissions.Add(Permissions.ReceiptsOperate);
        Equal(409, Throws<TmsException>(() => s.Accept(new(p.Version + 1, "transfer:x", null))).StatusCode); p = s.Accept(new(p.Version, "transfer:x", "važi")); var t = w.Store.Set<TankTransfer>().Single(); Equal((TransferStatus.Created, 10_000m), (t.Status, t.OrderedQuantity));
        var done = p.Tasks.Single(x => x.Key == "transfer:x"); Equal((PlanTaskStatus.Accepted, "Ana Anić", "važi", t.Number), (done.Status, done.DecidedBy, done.Note, done.Result)); Equal(409, Throws<TmsException>(() => s.Accept(new(p.Version, "transfer:x", null))).StatusCode);
        // Radnja koju služba odbije ostavlja stavku otvorenom.
        var bad = Task(); bad.Key = "transfer:y"; bad.QuantityL = 999_000_000; p.Tasks = p.Tasks.Append(bad).ToList(); Throws<TmsException>(() => s.Accept(new(p.Version, "transfer:y", null))); Equal(PlanTaskStatus.Open, p.Tasks.Single(x => x.Key == "transfer:y").Status); Single(w.Store.Set<TankTransfer>());
        p = s.Reject(new(p.Version, "transfer:y", null)); Equal(PlanTaskStatus.Rejected, p.Tasks.Single(x => x.Key == "transfer:y").Status); Single(w.Store.Set<TankTransfer>());
    }

    [Fact(DisplayName = "plan dana: previše vozila u terminu daje predlog pomeranja, a prihvatanje seli termin i ne ostavlja vozilo bez njega")]
    public void Pomeranje_termina()
    {
        using var w = World(); var s = w.Get<PlanningService>(); var a = w.Get<AppointmentService>(); var places = w.Store.Set<Bay>().Where(b => b.Kind == BayKind.TruckLoading).ToList().Sum(b => Math.Max(1, b.MaxVehicles)); foreach (var old in w.Store.Set<SlotSchedule>().ToList()) old.Active = false;
        var schedule = a.Save(new SlotSchedule { Name = "Dan", Days = Enum.GetValues<DayOfWeek>().ToList(), StartMinute = 600, EndMinute = 1080, SlotMinutes = 60, Capacity = places * 3 }); var start = Now.AddHours(4); var carrier = w.Store.Set<Company>().ToList().First(c => c.Types.HasFlag(CompanyType.Carrier)).Id; var fits = (int)Math.Floor(places * 60m / 45);
        for (var n = 0; n <= fits; n++) a.Book(new(schedule.Id, start, carrier, null, null, null));
        s.Recalculate(); var p = s.Today()!; var t = Single(p.Tasks, x => x.Kind == PlanTaskKind.Appointment); NotEqual(start, t.SlotUtc); Contains("je zakazano", t.Reason); Equal("Vozilo ne čeka oko 45 min.", t.Saving);
        var id = t.AppointmentId!.Value; p = s.Accept(new(p.Version, t.Key, null)); Equal(AppointmentStatus.Cancelled, w.Store.Get<Appointment>(id).Status); var fresh = w.Store.Set<Appointment>().Single(x => x.StartUtc == t.SlotUtc && x.Status == AppointmentStatus.Booked); Equal(fresh.Number, p.Tasks.Single(x => x.Key == t.Key).Result);
        DoesNotContain(s.Current()!.Issues, i => i.Kind == PlanIssueKind.SlotOverload);
        // Termin koji je u međuvremenu popunjen: stari ostaje.
        var keep = w.Store.Set<Appointment>().First(x => x.StartUtc == start && x.Status == AppointmentStatus.Booked); p.Tasks = new() { new() { Key = "k", Kind = PlanTaskKind.Appointment, AppointmentId = keep.Id, ScheduleId = schedule.Id, SlotUtc = Now.AddHours(-1) } }; Throws<TmsException>(() => s.Accept(new(p.Version, "k", null))); Equal(AppointmentStatus.Booked, keep.Status);
    }

    [Fact(DisplayName = "prikazni terminal: plan ima prognozu, vremensku liniju i predloge, a svaki tekst ima prevod")]
    public void Prikazni_podaci()
    {
        using var w = World(true); var s = w.Get<PlanningService>(); var plan = s.Current()!; True(plan.Days.Count >= 14 && plan.Goods.Count(g => g.Basis == DemandBasis.Weekly) >= 3); Contains(plan.Moves, m => m.Source == PlanSource.Vessel); Contains(plan.Moves, m => m.Source == PlanSource.Pipeline); var day = s.Today()!; NotEmpty(day.Tasks);
        var texts = plan.Issues.SelectMany(i => new[] { i.Text, i.Advice }).Concat(plan.Goods.SelectMany(g => g.Explanation.Concat(g.Order?.Reasons ?? new()))).Concat(plan.Moves.Select(m => m.Label)).Concat(day.Tasks.SelectMany(t => new[] { t.Text, t.Reason, t.Saving })).ToList();
        string[] same = { "Transfer " }; All(texts.Where(x => !same.Any(x.StartsWith)), x => NotEqual(x, En(x))); All(texts, x => DoesNotMatch("Brod |Serija |Voz |nestaje|robe ", En(x)));
        foreach (var f in w.Get<IEnumerable<IFeature>>().OfType<PlanningFeature>().Single().Attention()) { NotEqual(f.Text, En(f.Text)); NotEqual(f.Advice, En(f.Advice)); }
    }

    [Fact(DisplayName = "pomoćnik i Traži pažnju: prognoza i plan po pravilima, roba koja ponestaje i plan koji nije zastareo")]
    public void Pomocnik()
    {
        using var w = World(true); var tools = w.Get<AssistantTools>(); var all = Permissions.All.Select(p => p.Key).ToList(); var f = tools.ByWords("Kakva je prognoza za dizel?", all)!; Equal("Prognoza otpreme", f.Title); NotEmpty(f.Rows); Contains("bez AI modela", f.Note!);
        Equal("Plan dana", tools.ByWords("Koji je plan za danas?", all)!.Title); var name = w.Store.Get<Material>(w.Tank("T1").MaterialId).Name; var one = tools.Extra.First(t => t.Name == "prognoza").Run(JsonSerializer.SerializeToElement(new { roba = name })); Equal(14, one.Rows.Count); NotEqual("Plan dana", tools.ByWords("plan održavanja pumpi", all)?.Title);
        // Potrošnja koja prazni rezervoare: stavka postoji, a kada je plan star, nje nema.
        foreach (var d in w.Store.Set<PlanningDemandDay>().ToList()) foreach (var l in d.Lines) l.QuantityL *= 30; w.Get<PlanningService>().Recalculate(); var feature = w.Get<IEnumerable<IFeature>>().OfType<PlanningFeature>().Single(); Contains(feature.Attention(), a => a.Code == "planning-stock" && a.Level == AttentionLevel.Now);
        w.Clock.Now = w.Clock.Now.AddDays(2); Empty(feature.Attention());
    }

    [Fact(DisplayName = "dozvole u planu: odobrena zatvara unapred, a rezervoar u kome se radi vraća se u plan po isteku; kvar nema poznat kraj")]
    public async Task Dozvole_u_planu()
    {
        using var w = World(); var b = w.Get<PlanBuilder>(); var closures = w.Get<ClosureService>(); var t = w.Tank("T1"); var place = new WorkPlace { Kind = PlaceKind.Tank, PlaceId = t.Id };
        var p = w.Store.Add(new WorkPermit { Number = "DR-000009", Status = WorkPermitStatus.Requested, Places = new() { place }, ValidFromUtc = w.Now.AddDays(1), ValidToUtc = w.Now.AddDays(1).AddHours(6) }); Empty(b.Build().Closures);
        p.Status = WorkPermitStatus.Approved; var c = Single(b.Build().Closures); Equal((p.ValidFromUtc, p.ValidToUtc, false), (c.FromUtc, c.ToUtc, c.Started));
        p.Status = WorkPermitStatus.Active; closures.Close(ClosureSource.Permit, p.Id, p.Number, p.Places); False(t.InService); var x = b.Build(); True(x.Tanks.First(k => k.Id == t.Id).InService); Equal((w.Now, p.ValidToUtc), (Single(x.Closures).FromUtc, x.Closures[0].ToUtc));
        w.Clock.Now = w.Clock.Now.AddDays(2); x = b.Build(); Equal(x.Days[^1].EndUtc, Single(x.Closures).ToUtc);
        closures.Close(ClosureSource.WorkOrder, 1, "RN-1", new[] { place }); False(b.Build().Tanks.First(k => k.Id == t.Id).InService); await closures.ReleaseAsync(ClosureSource.Permit, p.Id); p.Status = WorkPermitStatus.Closed; Empty(b.Build().Closures);
    }

    [Fact(DisplayName = "mešanje u planu: nacrt se ne računa, odobren nalog se računa, a „šta ako“ pomera i pumpanje i zatvaranje")]
    public void Nalog_za_mesanje_u_planu()
    {
        using var w = World(); var s = w.Get<PlanningService>(); var blends = w.Get<BlendOrderService>(); var t1 = w.Tank("T1"); var owner = w.Store.Set<Sublot>().First(x => x.TankId == t1.Id && x.Active && !x.Closed).OwnerId;
        var order = blends.Save(0, new BlendInput(w.Tank("T3").Id, new() { new(t1.Id, owner, 10_000) }, 90)); s.Recalculate(); Empty(s.Current()!.Closures);
        order.Status = BlendStatus.Approved; s.Recalculate(); var plan = s.Current()!; var c = Single(plan.Closures); var m = Single(plan.Moves, x => x.Source == PlanSource.Blend); Equal(("T3", order.Number), (c.Place, c.Label.Split(' ')[1])); Equal(m.EndUtc.AddMinutes(90), c.ToUtc);
        var later = s.WhatIf(new(new() { new(PlanSource.Blend, order.Id, 10) }, null, null, null, 0)).Plan; Equal(c.ToUtc.AddHours(10), Single(later.Closures).ToUtc); Equal(m.StartUtc.AddHours(10), later.Moves.First(x => x.Key == m.Key).StartUtc);
        // Prepumpano, a još se meša: količina se ne računa drugi put.
        order.Status = BlendStatus.Mixing; order.PumpedUtc = w.Now.AddMinutes(-30); order.Components[0].ActualL15 = 10_000; s.Recalculate(); plan = s.Current()!; DoesNotContain(plan.Moves, x => x.Source == PlanSource.Blend); Equal(w.Now.AddMinutes(60), Single(plan.Closures).ToUtc);
    }

    [Fact(DisplayName = "podešavanja: granice, verzija i dnevnik, a takt ne računa pre vremena")]
    public void Podesavanja()
    {
        using var w = World(); var s = w.Get<PlanningService>(); s.Tick(); var run = w.Store.Set<PlanningRun>().Single(); var at = run.ComputedUtc; w.Clock.Now = w.Clock.Now.AddMinutes(10); s.Tick(); Equal(at, run.ComputedUtc); w.Clock.Now = w.Clock.Now.AddMinutes(51); s.Tick(); NotEqual(at, run.ComputedUtc);
        Throws<TmsException>(() => s.Save(new PlanningSettings { HorizonDays = 5 })); var saved = s.Save(new PlanningSettings { HorizonDays = 30 }); Equal(30, s.Current()!.Days.Count); Throws<TmsException>(() => s.Save(new PlanningSettings { Version = saved.Version + 5 })); Contains(w.Store.Set<LogEntry>(), l => l.Message == "Izmenjena su podešavanja plana.");
        var material = w.Tank("T1").MaterialId; Throws<TmsException>(() => s.Save(new PlanningSupplyRule { MaterialId = material, LotL = 0 })); s.Save(new PlanningSupplyRule { MaterialId = material, LeadDays = 40 }); Equal(47, s.Current()!.Days.Count); Equal(40, s.Current()!.Goods.First(g => g.MaterialId == material).LeadDays);
    }
}
