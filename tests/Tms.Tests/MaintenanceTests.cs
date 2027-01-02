using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure.Persistence.Postgres;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Održavanje opreme i dozvole za rad (docs/odrzavanje.md).</summary>
public class MaintenanceTests
{
    private sealed class Model : IAssistantModel
    {
        public string? Unavailable { get; set; } public readonly List<ModelAsk> Asked = new(); public Func<ModelAsk, string> Reply = _ => "{}"; public TaskCompletionSource? Hold;
        public IAssistantTalk Start(ModelAsk ask) { Asked.Add(ask); return new Talk(this, ask); }
        private sealed class Talk : IAssistantTalk { private readonly Model _m; private readonly ModelAsk _a; public Talk(Model m, ModelAsk a) { _m = m; _a = a; } public async Task<ModelTurn> NextAsync(IReadOnlyList<ModelResult> r, CancellationToken ct = default) { if (_m.Hold is { } h) await h.Task; return new(_m.Reply(_a), Array.Empty<ModelCall>(), "probni", 100, 20); } }
    }
    private static TestWorld World(Model? model = null)
    {
        var w = new TestWorld(s => s.AddSingleton<IAssistantModel>(model ?? new Model { Unavailable = "AI model nije podešen." })); foreach (var p in Permissions.All) w.Get<IOperatorContext>().Permissions.Add(p.Key); As(w, 1, "Petra Lukić"); return w;
    }
    private static void As(TestWorld w, int id, string name) { var op = w.Get<IOperatorContext>(); op.UserId = id; op.Name = name; }
    private static Arm Arm(TestWorld w, string name = "FKIC A1L-1") => w.Store.Set<Arm>().First(a => a.Name == name);
    private static MaintenanceAsset Asset(TestWorld w, AssetKind kind, int id) => w.Get<MaintenanceService>().Ensure(kind, id);
    private static WorkPlace Place(Arm a) => new() { Kind = PlaceKind.Arm, PlaceId = a.Id };
    private static void Load(TestWorld w, Arm a, DateTime end, decimal liters, decimal minutes, bool normal = true, string? fault = null) =>
        w.Store.Add(new Transaction { ArmId = a.Id, TankId = w.Tank("T1").Id, GrossVolumeL = liters, NetVolumeL15 = liters, StartedUtc = end.AddMinutes(-(double)minutes), EndedUtc = end, CompletedNormally = normal, FaultText = fault });
    private static string Message(Action act) => Throws<TmsException>(act).Message;
    private static async Task<string> MessageAsync(Func<Task> act) => (await ThrowsAsync<TmsException>(act)).Message;

    // ---------- Pravila ----------
    [Fact(DisplayName = "pregled: važi prvi rok koji dođe, po vremenu, količini ili broju točenja")]
    public void Rok()
    {
        DateOnly done = new(2026, 1, 1), today = new(2026, 3, 1); var p = new MaintenancePlan { EveryDays = 90, WarnDays = 14, EveryVolumeL = 1_000_000, EveryLoads = 100 };
        Equal(PlanState.Ok, PlanRules.Due(p, done, today, 500_000, 50).State); Equal(new DateOnly(2026, 4, 1), PlanRules.Due(p, done, today, 0, 0).DueOn);
        Equal(PlanState.DueSoon, PlanRules.Due(p, done, new(2026, 3, 20), 0, 0).State); Equal(PlanState.Ok, PlanRules.Due(p, done, new(2026, 3, 17), 0, 0).State); Equal(PlanState.DueSoon, PlanRules.Due(p, done, new(2026, 4, 1), 0, 0).State); Equal(PlanState.Overdue, PlanRules.Due(p, done, new(2026, 4, 2), 0, 0).State);
        Equal(PlanState.DueSoon, PlanRules.Due(p, done, today, 900_000, 0).State); Equal(PlanState.Overdue, PlanRules.Due(p, done, today, 1_000_000, 0).State); Equal(PlanState.Overdue, PlanRules.Due(p, done, today, 0, 100).State);
        Equal(PlanState.Ok, PlanRules.Due(new MaintenancePlan { EveryLoads = 100 }, done, new(2030, 1, 1), 9_999_999, 1).State); p.Active = false; Equal(PlanState.Inactive, PlanRules.Due(p, done, new(2030, 1, 1), 0, 0).State);
    }

    [Fact(DisplayName = "pouzdanost: preklopljeni zastoji se broje jednom, a bez kvarova nema srednjeg vremena")]
    public void Pouzdanost()
    {
        var a = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc); var b = a.AddHours(100);
        Equal(15m, ReliabilityRules.DownHours(new[] { (a.AddHours(10), a.AddHours(20)), (a.AddHours(12), a.AddHours(15)), (a.AddHours(18), a.AddHours(22)), (a.AddHours(-5), a.AddHours(2)), (a.AddHours(99), a.AddHours(200)) }, a, b));
        var r = ReliabilityRules.Of(a, b, 20, 4, new[] { 2m, 4m }); Equal(80m, r.AvailabilityPercent); Equal(20m, r.HoursBetweenFaults); Equal(3m, r.HoursToRepair);
        var none = ReliabilityRules.Of(a, b, 0, 0, Array.Empty<decimal>()); Null(none.HoursBetweenFaults); Null(none.HoursToRepair); Equal(100m, none.AvailabilityPercent); Null(ReliabilityRules.Of(b, a, 0, 0, Array.Empty<decimal>()).AvailabilityPercent);
    }

    [Theory(DisplayName = "prijava kvara iz rečenice: oprema, naslov i da li treba da stane")]
    [InlineData("ruka 3 curi na spojnici", "", "FKIC A1L-3|FKIC A3-3", true)]
    [InlineData("Ruka 3 na A3 curi na spojnici.", "FKIC A3-3", "", true)]
    [InlineData("FKIC A3-3 pokazuje pogrešan protok", "FKIC A3-3", "", false)]
    [InlineData("fkic a1l 1 se teško spaja", "FKIC A1L-1", "", false)]
    [InlineData("rezervoar 3: nivo skače", "T3", "", false)]
    [InlineData("Tank 3 is leaking near the valve", "T3", "", true)]
    [InlineData("pumpa bruji", "Pumpa P-01", "", false)]
    [InlineData("nešto škripi kod kapije", "", "", false)]
    public void Recenica(string text, string found, string candidates, bool stop)
    {
        var options = new List<FaultOption> { new(AssetKind.Arm, 1, "FKIC A1L-1", "A1L"), new(AssetKind.Arm, 2, "FKIC A1L-3", "A1L"), new(AssetKind.Arm, 3, "FKIC A3-3", "A3"), new(AssetKind.Bay, 1, "A3", null), new(AssetKind.Bay, 2, "A1L", null), new(AssetKind.Tank, 3, "T3", null), new(AssetKind.Tank, 13, "T13", null), new(AssetKind.Pump, 1, "Pumpa P-01", null) };
        var r = FaultText.Read(text, options); Equal(found, r.Option?.Name ?? ""); Equal(candidates, string.Join('|', r.Candidates.Select(c => c.Name))); Equal(stop, r.StopWord is not null); NotEqual("", r.Title); True(char.IsUpper(r.Title[0]));
    }

    [Fact(DisplayName = "merenje gasa: bez granica, bez merenja, van granica i zastarelo merenje ne dozvoljavaju rad")]
    public void Gas()
    {
        var now = new DateTime(2026, 3, 10, 8, 0, 0, DateTimeKind.Utc); var t = new WorkPermitType { GasRequired = true, GasRepeatMinutes = 60 }; var list = new List<GasReading>(); string? P() => PermitRules.GasProblem(t, list, now);
        Contains("granice nisu unete", P()); t.GasLimits.Add(new GasLimit { Gas = "Primer", Unit = "%", Min = 10, Max = 20 }); Contains("Nema merenja", P()); list.Add(new GasReading { Gas = "PRIMER", Value = 15, AtUtc = now.AddMinutes(-61) }); Contains("zastarelo", P()); list.Add(new GasReading { Gas = "Primer", Value = 21, AtUtc = now.AddMinutes(-5) }); Contains("van granica", P());
        list.Add(new GasReading { Gas = "Primer", Value = 20, AtUtc = now }); Null(P()); t.GasLimits[0].Max = 19; Contains("van granica", P()); t.GasRequired = false; Null(P());
    }

    // ---------- Nalozi i zatvaranje opreme ----------
    [Fact(DisplayName = "nalog: oprema u kvaru izlazi iz rada i vraća se tek kada se nalog zatvori sa nalazom")]
    public async Task Nalog()
    {
        using var w = World(); var s = w.Get<MaintenanceService>(); var arm = Arm(w); var r = s.Open(new(null, AssetKind.Arm, arm.Id, WorkOrderKind.Fault, "Curi spojnica", null, "Radionica", null, true)); var o = r.Order;
        False(arm.Active); Equal("RN-000001", o.Number); Contains("van rada zbog RN-000001", Message(() => w.Get<MeterService>().EnsureUsable(arm)));
        Contains("tek kada se nalog zatvori", Message(() => s.Edit(o.Id, new(0, o.Title, null, null, null, 0, false, null)))); arm.Active = true; await w.Get<IEnumerable<IFeature>>().OfType<MaintenanceFeature>().Single().TickAsync(); False(arm.Active);
        s.Start(o.Id, 0); w.Clock.Now = w.Clock.Now.AddHours(5); Contains("nalaz", await MessageAsync(() => s.CloseAsync(o.Id, 0, " "))); False(arm.Active);
        await s.CloseAsync(o.Id, 0, "Zamenjena zaptivka."); True(arm.Active); Equal(5, (o.DownToUtc - o.DownFromUtc)!.Value.TotalHours); w.Get<MeterService>().EnsureUsable(arm); Contains("završen", Message(() => s.Start(o.Id, 0)));
        // Ono što je i pre naloga bilo isključeno ostaje isključeno.
        arm.Active = false; var again = s.Open(new(o.AssetId, null, null, WorkOrderKind.Repair, "Farbanje", null, null, null, true)).Order; await s.CancelAsync(again.Id, 0, "Odloženo"); False(arm.Active);
    }

    [Fact(DisplayName = "zatvaranje: isto mesto iz dva razloga vraća se tek kada nestanu oba, a ostrvo povlači svoje ruke")]
    public async Task DvaRazloga()
    {
        using var w = World(); var s = w.Get<MaintenanceService>(); var arm = Arm(w); var bay = w.Store.Get<Bay>(arm.BayId); var arms = w.Store.Set<Arm>().Where(a => a.BayId == bay.Id).ToList();
        var one = s.Open(new(null, AssetKind.Arm, arm.Id, WorkOrderKind.Fault, "Kvar ruke", null, null, null, true)).Order; var two = s.Open(new(null, AssetKind.Bay, bay.Id, WorkOrderKind.Repair, "Popravka ostrva", null, null, null, true)).Order;
        False(bay.QueueEnabled); All(arms, a => False(a.Active)); await s.CloseAsync(two.Id, 0, "Gotovo"); True(bay.QueueEnabled); False(arm.Active); All(arms.Where(a => a.Id != arm.Id), a => True(a.Active)); await s.CloseAsync(one.Id, 0, "Gotovo"); True(arm.Active);
        var tank = w.Tank("T1"); var t = s.Open(new(null, AssetKind.Tank, tank.Id, WorkOrderKind.Fault, "Ventil", null, null, null, true)).Order; False(tank.InService); await s.CloseAsync(t.Id, 0, "Gotovo"); True(tank.InService);
    }

    [Fact(DisplayName = "zatvaranje: točenje u toku se ne prekida nego se upozorava, a novo na istoj ruci ne može da počne")]
    public async Task UToku()
    {
        using var w = World(); var queue = w.Get<QueueService>(); var field = w.Get<FieldEventService>(); var loading = w.Get<LoadingService>(); var id = queue.CheckIn("TAG-1001").Single().ShipmentId; var entry = await queue.ConfirmAsync(id, "1234");
        await field.OnPlateReadAsync("NI-123 AA"); await field.OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId); await loading.StartAsync(entry.BayId!.Value, 1, null);
        var open = w.Store.Set<MeterAuthorization>().Single(a => a.Open); var r = w.Get<MaintenanceService>().Open(new(null, AssetKind.Bay, entry.BayId, WorkOrderKind.Fault, "Kvar ostrva", null, null, null, true));
        Contains(r.Warnings, x => x.Contains("točenje je u toku")); Contains(r.Warnings, x => x.Contains("rasporedite ga ponovo")); True(open.Open); Equal(ArmState(w), open.Id);
        var error = await MessageAsync(() => loading.StartAsync(entry.BayId!.Value, 2, null)); DoesNotContain("PIN", error);
        // Započeto točenje se uredno završava i knjiži.
        var plant = w.Get<Infrastructure.Simulation.SimulatedPlant>(); for (var i = 0; i < 20_000 && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await field.OnMeterTicketAsync(ticket);
        False(open.Open); True(w.Store.Set<Transaction>().Single().CompletedNormally); All(r.Warnings, x => NotEqual(x, MessageCatalog.Translate(x, "en")));
    }
    private static int ArmState(TestWorld w) => w.Store.Set<MeterAuthorization>().Single(a => a.Open).Id;

    [Fact(DisplayName = "pregled: nalog iz plana nosi kontrolnu listu, zatvaranje pomera rok, a neispravna stavka postaje predlog")]
    public async Task Pregled()
    {
        using var w = World(); var s = w.Get<MaintenanceService>(); var arm = Arm(w); var a = Asset(w, AssetKind.Arm, arm.Id); var p = s.Save(new MaintenancePlan { AssetId = a.Id, Name = "Godišnji pregled", EveryDays = 30, LastDoneUtc = w.Now.AddDays(-31), NeedsShutdown = true, Checklist = { "Zaptivke", "Uzemljenje" } });
        Equal(PlanState.Overdue, s.Plans().Single().Due.State); Contains(w.Get<AttentionService>().List(), i => i.Code == "INSPECTION_OVERDUE"); var o = s.OpenFromPlan(p.Id, "Radionica").Order; True(arm.Active); Contains("već postoji", Message(() => s.OpenFromPlan(p.Id, null)));
        s.Start(o.Id, 0); False(arm.Active); Contains("kontrolne liste", await MessageAsync(() => s.CloseAsync(o.Id, 0, "Pregledano"))); s.Edit(o.Id, new(0, o.Title, null, null, null, 0, true, new() { new() { Text = "Zaptivke", Ok = true }, new() { Text = "Uzemljenje", Ok = false, Note = "labavo" } }));
        Throws<TmsException>(() => s.Edit(o.Id, new(0, o.Title, null, null, null, 0, true, new() { new() { Text = "Druga stavka", Ok = true } }))); await s.CloseAsync(o.Id, 0, "Uzemljenje labavo"); True(arm.Active); Equal(PlanState.Ok, s.Plans().Single().Due.State);
        var signal = w.Get<WeaknessService>().Signals().Single(); Equal(WeaknessKind.FailedCheck, signal.Kind); Equal("Neispravno: Uzemljenje (labavo)", signal.Evidence.Single()); Equal(1, s.Report(new(2026, 3, 1), new(2026, 3, 10)).LateInspections);
        // Rok po količini se broji od poslednjeg pregleda, bez ručnih upisa.
        w.Clock.Now = w.Clock.Now.AddDays(1); var v = s.Save(new MaintenancePlan { AssetId = a.Id, Name = "Filter", EveryVolumeL = 10_000, LastDoneUtc = w.Now.AddHours(-10) }); Load(w, arm, w.Now.AddHours(-11), 50_000, 30); Load(w, arm, w.Now.AddHours(-2), 9_500, 10); w.Store.Add(new Transaction { ArmId = arm.Id, Manual = true, NetVolumeL15 = 9_000, EndedUtc = w.Now.AddHours(-1) });
        var due = s.Plans().First(x => x.Plan.Id == v.Id).Due; Equal(PlanState.DueSoon, due.State); Equal(500m, due.LitersLeft); Equal(1, due.Loads);
        var pump = s.Save(new MaintenanceAsset { Kind = AssetKind.Pump, Name = "Pumpa P-01" }); Contains("vezanu za rezervoar", Message(() => s.Save(new MaintenancePlan { AssetId = pump.Id, Name = "Ulje", EveryLoads = 10 })));
    }

    [Fact(DisplayName = "delovi i sati: utrošak skida stanje, ne ide ispod nule, a trošak naloga se zaključava pri zatvaranju")]
    public async Task Delovi()
    {
        using var w = World(); var s = w.Get<MaintenanceService>(); s.Save(new MaintenanceSettings { HourlyRate = 20 }); var part = s.Save(new SparePart { Name = "Zaptivka", Unit = "kom", Stock = 3, Minimum = 2, UnitPrice = 10 }); var o = s.Open(new(null, AssetKind.Arm, Arm(w).Id, WorkOrderKind.Fault, "Curi", null, null, null, false)).Order;
        s.UsePart(o.Id, 0, part.Id, 2); Equal(1, part.Stock); Contains("na stanju ima 1", Message(() => s.UsePart(o.Id, 0, part.Id, 2))); Contains(w.Get<AttentionService>().List(), i => i.Code == "PART_LOW"); Throws<TmsException>(() => s.UsePart(o.Id, 0, part.Id, -3)); s.UsePart(o.Id, 0, part.Id, -1); Equal(2, part.Stock); Equal(1, o.Parts.Single().Quantity);
        s.AddHours(o.Id, 0, 1.5m, "Zamena"); Equal(40m, s.View(o).Cost); Contains("utrošeni delovi", await MessageAsync(() => s.CancelAsync(o.Id, 0, "ne treba"))); await s.CloseAsync(o.Id, 0, "Zamenjeno"); var set = s.Settings(); s.Save(new MaintenanceSettings { Version = set.Version, HourlyRate = 100 }); Equal(40m, s.View(o).Cost);
        s.Save(new SparePart { Id = part.Id, Name = "Zaptivka", Unit = "kom", Stock = 99, Minimum = 2, UnitPrice = 12 }); Equal(2, w.Store.Get<SparePart>(part.Id).Stock); s.Adjust(part.Id, 0, 5, "Prijem"); Equal(7, w.Store.Get<SparePart>(part.Id).Stock); Throws<TmsException>(() => s.Adjust(part.Id, 0, -8, "Popis"));
        var row = s.Report(new(2026, 3, 1), new(2026, 3, 10)).Assets.Single(x => x.AssetId == o.AssetId); Equal(40m, row.Cost); Equal(1, row.Reliability.Faults);
    }

    // ---------- Upozorenja ----------
    [Fact(DisplayName = "upozorenje: pad protoka i prekidi nose brojeve, predlog prihvata čovek, a posle popravke se gledaju samo nova točenja")]
    public async Task Slabi()
    {
        using var w = World(); var arm = Arm(w); var weak = w.Get<WeaknessService>(); for (var i = 0; i < 20; i++) Load(w, arm, w.Now.AddDays(-30).AddHours(i), 10_000, 5); for (var i = 0; i < 3; i++) Load(w, arm, w.Now.AddDays(-2).AddHours(i), 10_000, 8); Empty(weak.Signals());
        for (var i = 0; i < 5; i++) Load(w, arm, w.Now.AddHours(-6 + i), 10_000, 8); var f = weak.Signals().Single(); Equal(WeaknessKind.Flow, f.Kind); Contains("37.5 %", f.Title); Contains("1,250 L/min", f.Evidence[0]); Contains("2,000 L/min", f.Evidence[0]); Contains("37.5 %", MessageCatalog.Translate(f.Title, "en")); DoesNotContain("točenja", MessageCatalog.Translate(f.Evidence[0], "en"));
        for (var i = 0; i < 3; i++) Load(w, arm, w.Now.AddMinutes(-40 + i * 10), 300, 1, false, "Nema uzemljenja"); var stops = weak.Signals().Single(s => s.Kind == WeaknessKind.Interruptions); Contains("3 puta: Nema uzemljenja", stops.Evidence[1]);
        True(arm.Active); var o = weak.Accept(new(f.Key, null, "Radionica", null, false)).Order; Equal(f.Evidence, o.Evidence); Equal(WorkOrderKind.Repair, o.Kind); True(arm.Active); DoesNotContain(weak.Signals(), s => s.Key == f.Key); Throws<TmsException>(() => weak.Accept(new(f.Key, null, null, null, false)));
        await w.Get<MaintenanceService>().CloseAsync(o.Id, 0, "Zamenjen filter"); Empty(weak.Signals()); w.Clock.Now = w.Clock.Now.AddDays(1); for (var i = 0; i < 8; i++) Load(w, arm, w.Now.AddMinutes(-90 + i * 10), 10_000, 5); Empty(weak.Signals());
    }

    [Fact(DisplayName = "upozorenje: merilo, bilans i ponovljeni kvarovi; odbijeno upozorenje miruje do roka")]
    public async Task OstalaUpozorenja()
    {
        using var w = World(); var weak = w.Get<WeaknessService>(); var s = w.Get<MaintenanceService>(); var m = w.Store.Set<Meter>().FirstOrDefault() ?? w.Store.Add(new Meter { Name = "M-1", ArmId = Arm(w).Id });
        foreach (var c in w.Store.Set<MeterCalibration>().ToList()) w.Store.Remove(c); w.Store.Add(new MeterCalibration { MeterId = m.Id, AtUtc = w.Now.AddDays(-400), ErrorPercent = 0.05m, Passed = true }); w.Store.Add(new MeterCalibration { MeterId = m.Id, AtUtc = w.Now.AddDays(-30), ErrorPercent = m.AllowedErrorPercent * 0.7m, Passed = true });
        foreach (var d in new[] { 1, 2, 3 }) w.Store.Add(new DailyBalance { TankId = w.Tank("T2").Id, Day = new DateOnly(2026, 3, 10).AddDays(-d), Status = BalanceStatus.Exceeded, Difference = -400, Allowed = 100 });
        for (var i = 0; i < 3; i++) { var o = s.Open(new(null, AssetKind.Arm, Arm(w, "FKIC A3-3").Id, WorkOrderKind.Fault, $"Kvar {i + 1}", null, null, null, false)).Order; await s.CloseAsync(o.Id, 0, "Popravljeno"); }
        Equal(new[] { WeaknessKind.Calibration, WeaknessKind.Balance, WeaknessKind.RepeatedFaults }, weak.Signals().Select(x => x.Kind)); All(weak.Signals(), x => { NotEmpty(x.Evidence); NotEqual(x.Advice, MessageCatalog.Translate(x.Advice, "en")); });
        var tank = weak.Signals().Single(x => x.Kind == WeaknessKind.Balance); Contains("Razlog", Message(() => weak.Dismiss(new(tank.Key, "", 7)))); weak.Dismiss(new(tank.Key, "Poznat uzrok", 2)); DoesNotContain(weak.Signals(), x => x.Key == tank.Key); w.Clock.Now = w.Clock.Now.AddDays(3); Contains(weak.Signals(), x => x.Key == tank.Key);
    }

    // ---------- Čitanje prijave ----------
    [Fact(DisplayName = "prijava: bez modela se čita po pravilima i to piše; sa modelom se odgovor proverava i ništa se ne upisuje samo")]
    public async Task CitanjePrijave()
    {
        using (var w = World()) { var r = w.Get<FaultReader>().Read("FKIC A3-3 curi na spojnici"); Equal("FKIC A3-3", r.Asset!.Name); True(r.ByRules); Null(r.JobId); NotNull(r.NoModel); True(r.SuggestOutOfService); Empty(w.Store.Set<WorkOrder>()); Throws<TmsException>(() => w.Get<FaultReader>().Read("  ")); }
        var model = new Model { Hold = new() }; using var x = World(model); var reader = x.Get<FaultReader>(); var index = reader.Choices().FindIndex(c => c.Name == "FKIC A3-3") + 1; model.Reply = _ => JsonSerializer.Serialize(new { oprema = index, naslov = "Spojnica curi", stati = false });
        var first = reader.Read("Marko Petrović javlja: kod trojke na ostrvu A3 curi spojnica"); NotNull(first.JobId); Null(reader.Result(first.JobId!)); model.Hold.SetResult(); await x.Get<FaultReadJobs>().Find(first.JobId!)!.Work; var done = reader.Result(first.JobId!)!; False(done.ByRules); Equal("FKIC A3-3", done.Asset!.Name); Equal("Spojnica curi", done.Title); True(done.SuggestOutOfService);
        DoesNotContain("Petrović", model.Asked.Single().Text); reader.Tick(); reader.Tick(); var task = x.Store.Set<AiTask>().Single(); Equal(120, task.InputTokens + task.OutputTokens); Empty(x.Store.Set<WorkOrder>()); As(x, 2, "Drugi"); Throws<TmsException>(() => reader.Result(first.JobId!)); As(x, 1, "Petra Lukić");
        // Broj kog u prijavi nema i oprema van spiska se ne prihvataju.
        model.Reply = _ => JsonSerializer.Serialize(new { oprema = 9999, naslov = "Curi 45 litara na sat", stati = false }); var odd = reader.Read("FKIC A3-3 ispušta gorivo"); await x.Get<FaultReadJobs>().Find(odd.JobId!)!.Work; done = reader.Result(odd.JobId!)!; Equal("FKIC A3-3", done.Asset!.Name); Equal("FKIC A3-3 ispušta gorivo", done.Title);
        model.Reply = _ => "nije json"; var bad = reader.Read("FKIC A3-3 curi"); await x.Get<FaultReadJobs>().Find(bad.JobId!)!.Work; done = reader.Result(bad.JobId!)!; True(done.ByRules); Contains("nije odgovorio", done.NoModel);
    }

    // ---------- Dozvole ----------
    private static (PermitService S, WorkPermitType T) Permits(TestWorld w, bool gas = false, bool isolation = false)
    {
        var s = w.Get<PermitService>(); var t = new WorkPermitType { Name = "Proba", Kind = WorkPermitKind.HotWork, Measures = { "Mesto pregledano" }, GasRequired = gas, GasRepeatMinutes = 60, IsolationRequired = isolation, MaxHours = 12 }; if (gas) t.GasLimits.Add(new GasLimit { Gas = "Primer", Unit = "%", Max = 5 }); return (s, s.Save(t));
    }
    private static PermitInput Input(TestWorld w, WorkPermitType t, Arm arm, string location = "Ostrvo A1L", params string[] points) => new(0, t.Id, null, "Zavarivanje nosača", location, new() { Place(arm) }, "Izvođač", "Marko Kovač", w.Now, w.Now.AddHours(8), points.Select(p => new IsolationPoint { Point = p }).ToList(), null);

    [Fact(DisplayName = "dozvola: odobrava drugo lice, rad počinje tek kada su mere, gas i isključenja u redu, a mesto je zatvoreno do kraja")]
    public async Task Dozvola()
    {
        using var w = World(); var (s, t) = Permits(w, true, true); var arm = Arm(w); Contains("tačku isključenja", Message(() => s.Request(Input(w, t, arm)))); var p = s.Request(Input(w, t, arm, "Ostrvo A1L", "Pumpa P-01")); Equal("DR-000001", p.Number); True(arm.Active);
        Contains("drugo lice", Message(() => s.Approve(p.Id, 0, null))); As(w, 2, "Ivan Horvat"); True(s.View(p).MayApprove); s.Edit(p.Id, Input(w, t, arm, "Ostrvo A1L", "Pumpa P-01")); Contains("drugo lice", Message(() => s.Approve(p.Id, 0, null))); As(w, 3, "Vera Ilić"); s.Approve(p.Id, 0, null);
        As(w, 1, "Petra Lukić"); Contains("Mera nije potvrđena", Message(() => s.Start(p.Id, 0))); s.Measure(p.Id, 0, 0, true); Contains("isključenje", Message(() => s.Start(p.Id, 0))); s.Isolate(p.Id, 0, 0, "K-7"); Contains("Nema merenja", Message(() => s.Start(p.Id, 0))); s.Gas(p.Id, 0, "Merač 1", new() { new("Primer", 7) }); Contains("van granica", Message(() => s.Start(p.Id, 0)));
        True(arm.Active); s.Gas(p.Id, 0, "Merač 1", new() { new("Primer", 1) }); s.Start(p.Id, 0); False(arm.Active); Equal(WorkPermitStatus.Active, p.Status); Contains("DR-000001", Message(() => w.Get<MeterService>().EnsureUsable(arm)));
        s.Gas(p.Id, 0, "Merač 1", new() { new("Primer", 9) }); Equal(WorkPermitStatus.Suspended, p.Status); False(arm.Active); w.Clock.Now = w.Clock.Now.AddMinutes(10); Throws<TmsException>(() => s.Resume(p.Id, 0)); s.Gas(p.Id, 0, "Merač 1", new() { new("Primer", 1) }); s.Resume(p.Id, 0);
        w.Clock.Now = w.Clock.Now.AddMinutes(61); Contains(w.Get<AttentionService>().List(), i => i.Code == "PERMIT_GAS"); Contains("prekinite rad", Message(() => s.Restore(p.Id, 0, 0))); Contains("vraćanje", await MessageAsync(() => s.CloseAsync(p.Id, 0, "Uredno")));
        s.Suspend(p.Id, 0, "Kraj rada"); s.Restore(p.Id, 0, 0); Contains("isključenje", Message(() => s.Resume(p.Id, 0))); await s.CloseAsync(p.Id, 0, "Mesto očišćeno"); True(arm.Active); Equal(WorkPermitStatus.Closed, p.Status);
        var (title, html) = s.Print(p.Id); Contains("DR-000001", title); Contains("Merač 1", html); Contains("Petra Lukić", html); System.Xml.Linq.XElement.Parse("<r>" + html + "</r>");
    }

    [Fact(DisplayName = "dozvola: produžava drugo lice u granicama trajanja, a istekla i nezatvorena drži mesto zatvoreno")]
    public void Produzenje()
    {
        using var w = World(); var (s, t) = Permits(w); var arm = Arm(w); var p = s.Request(Input(w, t, arm)); As(w, 2, "Ivan Horvat"); s.Approve(p.Id, 0, null); s.Measure(p.Id, 0, 0, true); s.Start(p.Id, 0);
        w.Clock.Now = w.Clock.Now.AddHours(9); Contains(w.Get<AttentionService>().List(), i => i.Code == "PERMIT_EXPIRED" && i.Level == AttentionLevel.Now); False(arm.Active); As(w, 1, "Petra Lukić"); Contains("drugo lice", Message(() => s.Extend(p.Id, 0, w.Now.AddHours(1), "Još malo", null)));
        As(w, 2, "Ivan Horvat"); Contains("najviše 12", Message(() => s.Extend(p.Id, 0, w.Now.AddHours(4), "Još malo", null))); s.Extend(p.Id, 0, w.Now.AddHours(2), "Još malo", null); DoesNotContain(w.Get<AttentionService>().List(), i => i.Code == "PERMIT_EXPIRED");
    }

    [Fact(DisplayName = "dozvola: sudar radova na istom mestu i u isto vreme traži objašnjenje onoga ko odobrava")]
    public void Sudar()
    {
        using var w = World(); var (s, t) = Permits(w); var arm = Arm(w); var a = s.Request(Input(w, t, arm)); As(w, 2, "Ivan Horvat"); s.Approve(a.Id, 0, null); As(w, 1, "Petra Lukić");
        var bay = new WorkPlace { Kind = PlaceKind.Bay, PlaceId = arm.BayId }; var b = s.Request(Input(w, t, arm, "Drugi opis") with { Places = new() { bay } }); var far = s.Request(Input(w, t, Arm(w, "FKIC A3-3"), "Daleko")); var later = s.Request(Input(w, t, arm) with { ValidFromUtc = w.Now.AddDays(1), ValidToUtc = w.Now.AddDays(1).AddHours(2) }); var words = s.Request(Input(w, t, arm, " ostrvo a1l ") with { Places = null });
        Single(s.Conflicts(b)); Empty(s.Conflicts(far)); Empty(s.Conflicts(later)); Single(s.Conflicts(words)); As(w, 2, "Ivan Horvat"); var e = Throws<TmsException>(() => s.Approve(b.Id, 0, null)); Equal(409, e.StatusCode); Single(e.Details); s.Approve(b.Id, 0, "Radi se naizmenično"); Equal("Radi se naizmenično", b.ConflictNote);
        var o = w.Get<MaintenanceService>().Open(new(null, AssetKind.Arm, Arm(w, "FKIC A3-3").Id, WorkOrderKind.Repair, "Popravka", null, null, null, false)).Order; w.Get<MaintenanceService>().Start(o.Id, 0); Single(s.Conflicts(far));
    }

    [Fact(DisplayName = "dozvola: rad ne počinje dok točenje traje, ali je mesto već zatvoreno za nova; prepumpavanje iz tog rezervoara ne može")]
    public async Task DozvolaUToku()
    {
        using var w = World(); var (s, t) = Permits(w); var arm = Arm(w); var tank = w.Tank("T1"); var p = s.Request(Input(w, t, arm) with { Places = new() { Place(arm), new() { Kind = PlaceKind.Tank, PlaceId = tank.Id } } }); As(w, 2, "Ivan Horvat"); s.Approve(p.Id, 0, null); s.Measure(p.Id, 0, 0, true);
        var open = w.Store.Add(new MeterAuthorization { Reference = "X", ArmId = arm.Id, TankId = tank.Id, StartedUtc = w.Now }); var e = Throws<TmsException>(() => s.Start(p.Id, 0)); True(e.KeepChanges); Single(e.Details); False(arm.Active); False(tank.InService); Equal(WorkPermitStatus.Approved, p.Status); True(open.Open);
        open.Open = false; s.Start(p.Id, 0); Equal(WorkPermitStatus.Active, p.Status); Contains("prepumpavanje", Message(() => ClosureService.EnsureNoPermit(w.Store, tank))); await s.CloseAsync(p.Id, 0, "Uredno"); True(arm.Active); True(tank.InService); ClosureService.EnsureNoPermit(w.Store, tank);
    }

    [Fact(DisplayName = "dozvola: primeri vrsta nemaju izmišljene granice gasa, pa rad ne počinje dok ih terminal ne unese")]
    public void Primeri()
    {
        using var w = World(); var s = w.Get<PermitService>(); Equal(6, s.AddExamples()); Equal(0, s.AddExamples()); All(s.Types(), t => { Empty(t.GasLimits); Equal(PermitService.ExampleNote, t.Note); NotEmpty(t.Measures); }); Equal(2, s.Types().Count(t => t.GasRequired));
        Contains("granicu", Message(() => s.Save(new WorkPermitType { Name = "X", Measures = { "m" }, GasLimits = { new GasLimit { Gas = "Primer", Unit = "%" } } })));
    }

    // ---------- Pomoćnik ----------
    [Fact(DisplayName = "upiti „odrzavanje“ i „dozvole_za_rad“ rade i bez podataka i sa njima, a pitanje o dozvolama vozača ostaje na starom upitu")]
    public void Upiti()
    {
        using var w = World(); var tools = w.Get<AssistantTools>(); var mine = w.Get<IEnumerable<IFeature>>().OfType<MaintenanceFeature>().Single().Tools().ToList(); Equal(new[] { "dozvole_za_rad", "odrzavanje" }, mine.Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal)); var all = Permissions.All.Select(p => p.Key).ToList(); JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
        foreach (var t in mine) Empty(tools.Run(t.Name, In(new { }), all).Rows); var (s, type) = Permits(w); s.Request(Input(w, type, Arm(w))); w.Get<MaintenanceService>().Open(new(null, AssetKind.Arm, Arm(w).Id, WorkOrderKind.Fault, "Curi", null, null, null, true));
        foreach (var t in mine) { var a = tools.Run(t.Name, In(new { }), all); Single(a.Rows); Equal(a.Head.Count, a.Rows[0].Count); All(a.Head.Append(a.Title).Append(t.Description), h => NotEqual(h, MessageCatalog.Translate(h, "en"))); } Empty(tools.Run("odrzavanje", In(new { oprema = "nema je" }), all).Rows);
        string? Match(string q) => mine.FirstOrDefault(t => t.Words.Any((" " + NameMatcher.Plain(q) + " ").Contains))?.Name; Equal("dozvole_za_rad", Match("Koje dozvole za rad su otvorene?")); Equal("odrzavanje", Match("Šta je u kvaru?")); Equal("odrzavanje", Match("open work orders")); Null(Match("Kojim vozačima ističu dozvole?")); Null(Match("driver permits expiring"));
    }

    // ---------- Baza ----------
    [Fact(DisplayName = "baza: tabele se slažu sa zapisima, upiti se prevode u SQL i izmena lista u zapisu se prepoznaje (bez servera baze)")]
    public void Baza()
    {
        using var db = new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>().UseNpgsql("Host=localhost;Database=nema").UseSnakeCaseNamingConvention().Options); var tables = db.Model.GetEntityTypes().Select(t => t.GetTableName()).ToHashSet();
        foreach (var t in new[] { "maintenance_assets", "maintenance_plans", "work_orders", "spare_parts", "equipment_closures", "weakness_decisions", "maintenance_settings", "work_permit_types", "work_permits" }) Contains(t, tables);
        var since = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc); List<int> arms = new() { 1, 2 }, tanks = new() { 3 };
        NotEmpty(db.Set<Transaction>().Where(t => !t.Manual && !t.Reversed && t.EndedUtc > since && (t.ArmId != null && arms.Contains(t.ArmId.Value) || t.TankId != null && tanks.Contains(t.TankId.Value))).ToQueryString()); NotEmpty(db.Set<WorkPermit>().Where(p => p.Status == WorkPermitStatus.Requested || p.Status == WorkPermitStatus.Active).ToQueryString());
        NotEmpty(db.Set<EquipmentClosure>().Where(c => c.ReleasedUtc == null).Where(c => c.Kind == PlaceKind.Arm && c.PlaceId == 1 || c.Source == ClosureSource.Permit).ToQueryString()); NotEmpty(db.Set<WeaknessDecision>().Where(d => !d.Accepted && d.QuietUntilUtc > since).Select(d => d.SignalKey).ToQueryString()); NotEmpty(db.Set<WorkOrder>().Where(o => o.Status != WorkOrderStatus.Cancelled && o.ReportedUtc <= since && (o.ClosedUtc == null || o.ClosedUtc >= since)).ToQueryString());
        var p = new WorkPermit { Id = 5, Number = "DR", Measures = { new() { Text = "a" }, new() { Text = "b" } }, Events = { new() } }; var o = new WorkOrder { Id = 6, Number = "RN", Parts = { new() { PartId = 1, Quantity = 1 }, new() { PartId = 2, Quantity = 1 } } }; db.Attach(p); db.Attach(o); db.ChangeTracker.DetectChanges();
        p.Measures = p.Measures.Select((m, i) => i != 0 ? m : new PermitMeasure { Text = m.Text, DoneUtc = since }).ToList(); p.Events = p.Events.Append(new PermitEvent { AtUtc = since }).ToList(); o.Parts = o.Parts.Skip(1).Select(x => new WorkPart { PartId = x.PartId, Quantity = x.Quantity }).ToList(); db.ChangeTracker.DetectChanges(); True(db.ChangeTracker.HasChanges());
    }

    // ---------- API ----------
    [Fact(DisplayName = "API: prijava kvara, verzija, pravo, fotografija uz nalog i štampa dozvole")]
    public async Task Api()
    {
        const string password = "Probna-Lozinka-Testa-2026"; using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Seed:Language", "sr").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", password).UseSetting("Security:Password:ChangeOnFirstLogin", "false"));
        var c = service.CreateClient(); c.DefaultRequestHeaders.Add("X-Tms-Client", "test"); c.DefaultRequestHeaders.Add("Accept-Language", "en"); Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/maintenance/overview")).StatusCode); Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password })).StatusCode);
        async Task<JsonElement> Read(HttpResponseMessage r, HttpStatusCode code = HttpStatusCode.OK) { var body = await r.Content.ReadAsStringAsync(); True(code == r.StatusCode, body); return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement; } async Task<JsonElement> Get(string path) => await Read(await c.GetAsync("/api" + path)); async Task<JsonElement> Post(string path, object o, HttpStatusCode code = HttpStatusCode.OK) => await Read(await c.PostAsJsonAsync("/api" + path, o), code);
        var overview = await Get("/maintenance/overview"); var signal = overview.GetProperty("signals").EnumerateArray().Single(s => s.GetProperty("kind").GetString() == "RepeatedFaults"); Contains("faults in 90 days", signal.GetProperty("title").GetString()); Equal(1, overview.GetProperty("overdueInspections").GetInt32());
        foreach (var path in new[] { "/maintenance/assets", "/maintenance/plans", "/maintenance/orders", "/maintenance/orders?open=false", "/maintenance/parts", "/maintenance/choices", "/work-permits", "/work-permits/types" }) NotEqual(0, (await Get(path)).GetArrayLength()); await Get("/maintenance/settings"); NotEqual(0, (await Get("/maintenance/report?from=2020-01-01&to=2022-01-01")).GetProperty("assets").GetArrayLength());
        var read = await Post("/maintenance/fault-text", new { text = "FKIC A3-3 curi na spojnici" }); var asset = read.GetProperty("asset"); Equal("FKIC A3-3", asset.GetProperty("name").GetString()); True(read.GetProperty("byRules").GetBoolean());
        var order = (await Post("/maintenance/orders", new { assetId = asset.GetProperty("assetId").GetInt32(), kind = "Fault", title = read.GetProperty("title").GetString(), outOfService = true })).GetProperty("order"); var id = order.GetProperty("id").GetInt32(); var version = order.GetProperty("version").GetInt32(); False(string.IsNullOrEmpty(order.GetProperty("number").GetString()));
        await Post($"/maintenance/orders/{id}/start", new { version = 0 }, HttpStatusCode.BadRequest); order = (await Post($"/maintenance/orders/{id}/start", new { version })).GetProperty("order"); await Post($"/maintenance/orders/{id}/close", new { version = order.GetProperty("version").GetInt32() + 7, note = "x" }, HttpStatusCode.Conflict);
        ByteArrayContent File() => new(Encoding.ASCII.GetBytes("%PDF-1.4 proba")) { Headers = { ContentType = new("application/octet-stream") } }; var file = await Read(await c.PostAsync($"/api/maintenance/files?entityType=WorkOrder&entityId={id}&fileName=slika.pdf", File())); await Read(await c.PostAsync("/api/maintenance/files?entityType=Tank&entityId=1&fileName=slika.pdf", File()), HttpStatusCode.BadRequest); Equal(1, (await Get($"/attachments?entityType=WorkOrder&entityId={id}")).GetArrayLength()); Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/maintenance/files/{file.GetProperty("id").GetInt32()}")).StatusCode);
        await Post($"/maintenance/orders/{id}/close", new { version = order.GetProperty("version").GetInt32(), note = "Zamenjena zaptivka" });
        var permit = (await Get("/work-permits"))[0]; var p = permit.GetProperty("permit"); var approved = await Post($"/work-permits/{p.GetProperty("id").GetInt32()}/approve", new { version = p.GetProperty("version").GetInt32() }); Equal("Approved", approved.GetProperty("permit").GetProperty("status").GetString()); var pdf = await c.GetAsync($"/api/work-permits/{p.GetProperty("id").GetInt32()}/pdf"); Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
    }
}
