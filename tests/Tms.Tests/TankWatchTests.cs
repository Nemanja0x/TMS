using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Tms.Infrastructure.Persistence.Postgres;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Nadzor rezervoara i alarmi (docs/nadzor-rezervoara.md).</summary>
public class TankWatchTests
{
    private sealed class Gauge : ITankGauging
    {
        public readonly Dictionary<string, decimal> Volume = new(); public readonly HashSet<string> Silent = new(); public decimal Temperature = 15, Density = 835; public TimeSpan Age;
        public TestWorld? World;
        public Task<TankReading> ReadAsync(Tank tank, CancellationToken ct = default) => Silent.Contains(tank.Name) || Silent.Contains("*") ? throw new TmsException($"Merenje rezervoara {tank.Name} nije dostupno.", 503)
            : Task.FromResult(new TankReading(Math.Round(Volume.GetValueOrDefault(tank.Name) / 400m, 0), Temperature, Density, Volume.GetValueOrDefault(tank.Name), World!.Now - Age));
    }
    private sealed class Live : IPortModes { bool IPortModes.Live(string port) => true; }

    private static (TestWorld W, Gauge G) World(bool live = false)
    {
        var g = new Gauge(); var w = new TestWorld(s => { s.AddSingleton<ITankGauging>(g); if (live) s.AddSingleton<IPortModes>(new Live()); }); g.World = w;
        foreach (var t in w.Store.Set<Tank>().ToList()) g.Volume[t.Name] = w.Get<StockService>().Booked(t.Id);
        return (w, g);
    }
    private static void NoFrozen(TestWorld w) { var s = w.Get<TankWatchBook>().Settings(); s.FrozenMinutes = 0; w.Get<TankWatchBook>().SaveSettings(s); }
    /// <summary>Pušta sat u koracima od 15 s; promena je količina po koraku.</summary>
    private static async Task Run(TestWorld w, Gauge g, double minutes, string? tank = null, decimal perStep = 0)
    {
        for (var i = 0; i < minutes * 4; i++) { w.Clock.Now = w.Clock.Now.AddSeconds(15); if (tank is not null) g.Volume[tank] += perStep; await w.Get<TankWatchService>().TickAsync(); }
    }
    private static TankLimits Limits(Action<TankLimits>? more = null) { var l = new TankLimits { LowLowL = 100_000, LowL = 200_000, HighL = 1_300_000, HighHighL = 1_400_000, CriticalL = 1_500_000, HysteresisL = 5_000, DelaySeconds = 30 }; more?.Invoke(l); return l; }
    private static List<TankAlarm> Alarms(TestWorld w) => w.Store.Set<TankAlarm>().OrderBy(a => a.Id).ToList();
    private static TankTransfer Transfer(TestWorld w, string from, string to, TransferStatus status = TransferStatus.InProgress, decimal quantity = 100_000) => w.Store.Add(new TankTransfer
    { Number = "PT-1", Status = status, SourceTankId = w.Tank(from).Id, DestinationTankId = w.Tank(to).Id, MaterialId = w.Tank(from).MaterialId, OrderedQuantity = quantity, CreatedUtc = w.Now, StartedUtc = w.Now });

    [Fact(DisplayName = "granice: redosled, kapacitet i povratna razlika se proveravaju, a izmena traži verziju")]
    public void Granice()
    {
        using var w = new TestWorld(); var b = w.Get<TankWatchBook>(); var id = w.Tank("T1").Id;
        void Refuses(Action<TankLimits> change, string part) { var ex = Assert.Throws<TmsException>(() => b.SaveLimits(id, Limits(change))); Assert.Contains(part, string.Join(" ", ex.Details)); }
        Refuses(l => l.HighHighL = 1_200_000, "visok visok mora biti veća od granice visok"); Refuses(l => l.LowL = 1_350_000, "visok mora biti veća od granice nizak"); Refuses(l => l.CriticalL = 5_000_001, "veća od kapaciteta");
        Refuses(l => l.HysteresisL = 100_000, "Povratna razlika mora biti manja"); Refuses(l => { l.TempMinC = 30; l.TempMaxC = 20; }, "Najniža temperatura"); Refuses(l => l.LowLowL = -1, "negativna");
        Assert.Contains("bar jednu", string.Join(" ", Assert.Throws<TmsException>(() => b.SaveLimits(id, new TankLimits())).Details));
        var saved = b.SaveLimits(id, Limits()); Throws<TmsException>(() => b.SaveLimits(id, Limits()), "verzija"); b.SaveLimits(id, Limits(l => { l.Version = saved.Version; l.HighL = 1_250_000; })); Eq(1, b.Limits().Count); Eq(1_250_000m, b.Limits()[0].HighL!.Value);
        True(w.Store.Set<AuditEntry>().ToList().Any(a => a.EntityType == nameof(TankLimits) || a.Changes.Any(c => c.New == "1250000")), "izmena granice nije u istoriji izmena");
    }

    [Fact(DisplayName = "protok: vreme do granice i do punog, a bez merenja ili sa starim merenjem „ne zna se“")]
    public async Task Protok()
    {
        var (w, g) = World(); using var _ = w; w.Get<TankWatchBook>().SaveLimits(w.Tank("T1").Id, Limits()); TankLive T1() => w.Get<TankWatchService>().Live().Single(t => t.Tank == "T1");
        True(T1().VolumeL is null && T1().Unknown is not null, "pre prvog merenja"); await Run(w, g, 0.25); True(T1().FlowLph is null && T1().FlowUnknown is not null, "protok iz jednog merenja");
        // 250 L na 15 s je 60.000 L/h; do visoke granice ima nešto manje od 100.000 L.
        Transfer(w, "T2", "T1"); await Run(w, g, 4, "T1", 250); var t = T1(); Eq(60_000m, t.FlowLph!.Value); Eq(TankAlarmKind.High, t.NextKind!.Value); Eq(Math.Round((1_300_000m - t.VolumeL!.Value) / 60_000m, 2), t.HoursToNext!.Value);
        True(t.HoursToFull > 60 && t.HoursToEmpty is null && t.Operations.Single() == "prepumpavanje PT-1", "vreme do punog ili operacija");
        g.Silent.Add("T1"); await Run(w, g, 6); t = T1(); True(t.VolumeL is null && t.FlowLph is null && t.HoursToFull is null && t.Unknown!.Contains("nije dostupno"), "izgubljeno merenje se i dalje prikazuje");
        g.Silent.Clear(); g.Age = TimeSpan.FromMinutes(20); await Run(w, g, 6); Eq("Merač vraća staro merenje.", T1().Unknown);
    }

    [Fact(DisplayName = "alarm: kašnjenje, povratna razlika i viša granica umesto niže; treperenje ostaje jedan zapis")]
    public async Task Nastanak()
    {
        var (w, g) = World(); using var _ = w; w.Get<TankWatchBook>().SaveLimits(w.Tank("T1").Id, Limits()); await Run(w, g, 1); Transfer(w, "T2", "T1");
        g.Volume["T1"] = 1_301_000; await Run(w, g, 0.5); Eq(0, Alarms(w).Count, "pre isteka kašnjenja:"); await Run(w, g, 0.25); var a = Alarms(w).Single(); True(a.Kind == TankAlarmKind.High && a.Active && a.Operation == "prepumpavanje PT-1", "visok nivo nije javljen");
        g.Volume["T1"] = 1_297_000; await Run(w, g, 2); True(Alarms(w).Single().Active, "prestao unutar povratne razlike");
        g.Volume["T1"] = 1_294_000; await Run(w, g, 1); True(!Alarms(w).Single().Active, "nije prestao ispod povratne razlike"); g.Volume["T1"] = 1_302_000; await Run(w, g, 1); True(Alarms(w).Single() is { Active: true, Repeats: 1 }, "treperenje pravi nove zapise");
        // Kritična količina se javlja odmah, a preskočena „visok visok“ se ne javlja posebno.
        g.Volume["T1"] = 1_510_000; await Run(w, g, 0.25); Eq("High,Critical", string.Join(',', Alarms(w).Select(x => x.Kind))); var e = w.Get<TankWatchService>().Events().Single(); True(e.Priority == AlarmPriority.Critical && e.Alarms.Count == 2 && e.Cause == "Rezervoar se puni prijemom koji je u toku.", $"događaj: {e.Cause}");
    }

    [Fact(DisplayName = "alarm: potvrda, utišavanje sa razlogom i rokom, a kritičan se ne utišava")]
    public async Task Potvrda()
    {
        var (w, g) = World(); using var _ = w; NoFrozen(w); var watch = w.Get<TankWatchService>(); w.Get<TankWatchBook>().SaveLimits(w.Tank("T1").Id, Limits(l => l.DelaySeconds = 0)); var feature = w.Sp.GetServices<IFeature>().OfType<TankWatchFeature>().Single(); int Loud() => feature.Attention().Count(x => x.Code == "tank-alarm");
        await Run(w, g, 1); Transfer(w, "T2", "T1"); g.Volume["T1"] = 1_310_000; await Run(w, g, 1); var a = Alarms(w).Single(); Eq(1, Loud());
        Throws<TmsException>(() => watch.Shelve(a.Id, 60, " "), "obavezno"); Throws<TmsException>(() => watch.Shelve(a.Id, 60 * 13, "x"), "od 1 do 720"); watch.Shelve(a.Id, 30, "Radovi na meraču"); Eq(0, Loud(), "utišan:"); True(watch.Events().Single().Shelved, "utišan alarm nije označen");
        await Run(w, g, 31); Eq(1, Loud(), "posle isteka:"); w.Clock.Now = w.Clock.Now.AddSeconds(1); watch.AcknowledgeMany(new[] { a.Id }, "Zovem smenu"); Eq(0, Loud(), "potvrđen:"); Throws<TmsException>(() => watch.Acknowledge(a.Id, null), "već potvrdio"); Eq(1, watch.Events().Count, "potvrđen alarm koji traje ostaje na spisku:");
        g.Volume["T1"] = 1_510_000; await Run(w, g, 0.25); var critical = Alarms(w).Last(); Eq(TankAlarmKind.Critical, critical.Kind); Throws<TmsException>(() => watch.Shelve(critical.Id, 10, "x"), "ne može da se utiša");
    }

    [Fact(DisplayName = "neočekivano kretanje: rezervoar u miru, smirivanje posle operacije i suprotan smer")]
    public async Task Kretanje()
    {
        var (w, g) = World(); using var _ = w; NoFrozen(w); await Run(w, g, 5); await Run(w, g, 30, "T1", -5); Eq(0, Alarms(w).Count, "ispod praga:"); await Run(w, g, 40, "T1", -5); var a = Alarms(w).Single(); True(a.Kind == TankAlarmKind.UnexpectedMove && a.Value <= -1_000 && !a.Sudden, $"{a.Kind} {a.Value}");
        var e = w.Get<TankWatchService>().Events().Single(); True(e.Cause.Contains("sumnja na curenje") && e.Checks[0].Contains("tankvanu") && e.Evidence.Count >= 2, e.Cause);
        // Uz prepumpavanje iz T2 izvorni rezervoar sme da opada; ako raste, to je greška.
        var t = Transfer(w, "T2", "T6"); await Run(w, g, 20, "T2", -500); True(Alarms(w).All(x => x.TankId != w.Tank("T2").Id), "operacija je prijavljena kao neočekivana");
        await Run(w, g, 30, "T2", 500); True(Alarms(w).Any(x => x.TankId == w.Tank("T2").Id && x.OperationDirection == TransactionDirection.Dispatch), "suprotan smer nije javljen");
        // Posle kraja se čeka da se roba smiri.
        var count = Alarms(w).Count; t.Status = TransferStatus.Completed; await Run(w, g, 10, "T6", 400); Eq(count, Alarms(w).Count(x => x.TankId != w.Tank("T6").Id), "smirivanje:"); True(Alarms(w).All(x => x.TankId != w.Tank("T6").Id), "smirivanje je prijavljeno");
    }

    [Fact(DisplayName = "događaj: isti rezervoari jedan opada a drugi raste, hlađenje robe i skok odjednom imaju svoj uzrok")]
    public async Task Uzroci()
    {
        var (w, g) = World(); using var _ = w; await Run(w, g, 2); for (var i = 0; i < 60; i++) { g.Volume["T2"] += 50; await Run(w, g, 0.25, "T1", -50); }
        var e = w.Get<TankWatchService>().Events().Single(); True(e.Title == "Roba verovatno prelazi iz rezervoara T1 u rezervoar T2." && e.Alarms.Count == 2, e.Title);

        var (w2, g2) = World(); using var __ = w2; await Run(w2, g2, 2); g2.Temperature = 12; g2.Volume["T1"] -= 2_900; await Run(w2, g2, 1); e = w2.Get<TankWatchService>().Events().Single(x => x.Alarms[0].Tank == "T1"); True(e.Cause.Contains("temperature"), e.Cause);

        var (w3, g3) = World(); using var ___ = w3; await Run(w3, g3, 2); g3.Volume["T1"] -= 30_000; await Run(w3, g3, 1); e = w3.Get<TankWatchService>().Events().Single(); True(e.Cause.StartsWith("Skok odjednom"), e.Cause);
    }

    [Fact(DisplayName = "merenje: gubitak svih je jedan događaj, a zamrznuto se javlja samo dok operacija traje")]
    public async Task Merenje()
    {
        var (w, g) = World(); using var _ = w; await Run(w, g, 60); Eq(0, Alarms(w).Count, "miran rezervoar:"); g.Silent.Add("*"); await Run(w, g, 6);
        var tanks = w.Store.Set<Tank>().Count(t => t.InService); Eq(tanks, Alarms(w).Count); var e = w.Get<TankWatchService>().Events().Single(); True(e.Cause.Contains("prekinuta veza") && e.Title.Contains($"{tanks}"), e.Cause);
        g.Silent.Clear(); await Run(w, g, 1); True(Alarms(w).All(a => !a.Active && a.AckUtc is null) && w.Get<TankWatchService>().Events().Count == 1, "prestali, a nepotvrđeni treba da ostanu na spisku");
        Transfer(w, "T2", "T1"); await Run(w, g, 14, "T2", -100); True(Alarms(w).All(a => a.Kind == TankAlarmKind.MeasurementLost), "prerano zamrznuto"); await Run(w, g, 2, "T2", -100); var frozen = Alarms(w).Single(a => a.Kind == TankAlarmKind.MeasurementFrozen); Eq(w.Tank("T1").Id, frozen.TankId);
        await Run(w, g, 0.25, "T1", 100); True(!Alarms(w).Single(a => a.Kind == TankAlarmKind.MeasurementFrozen).Active, "nije prestalo kada se vrednost promenila");
    }

    [Fact(DisplayName = "posle pokretanja: polako curenje se vidi iz istorije merenja, a proknjižena promena je objašnjena")]
    public async Task Istorija()
    {
        var (w, g) = World(live: true); using var _ = w; var t = w.Tank("T1"); var booked = w.Get<StockService>().Booked(t.Id); g.Volume["T1"] = booked - 2_000;
        for (var h = 6; h > 0; h--) w.Store.Add(new TankSnapshot { TankId = t.Id, AtUtc = w.Now.AddHours(-h), VolumeL = booked - (6 - h) * 300, BookedL = booked, LevelMm = 1, TemperatureC = 15 });
        await Run(w, g, 0.25); Eq(TankAlarmKind.UnexpectedMove, Alarms(w).Single().Kind);
        var (w2, g2) = World(live: true); using var __ = w2; t = w2.Tank("T1"); g2.Volume["T1"] = booked - 2_000; w2.Store.Add(new TankSnapshot { TankId = t.Id, AtUtc = w2.Now.AddHours(-1), VolumeL = booked, BookedL = booked + 2_000, TemperatureC = 15 }); await Run(w2, g2, 1); Eq(0, Alarms(w2).Count);
    }

    [Fact(DisplayName = "prijem: najavljena količina koja ne staje do visoke granice, i zbir koji ne staje")]
    public async Task NeStaje()
    {
        var (w, g) = World(); using var _ = w; await Run(w, g, 0.25); var watch = w.Get<TankWatchService>(); var t1 = w.Tank("T1"); Transfer(w, "T2", "T1", TransferStatus.Created, 80_000);
        w.Get<TankWatchBook>().SaveLimits(t1.Id, Limits()); True(watch.Fits().Single(f => f.Tank == "T1") is { OverL: 0, FreeL: 100_000 }, "staje");
        var b = w.Store.Add(new PipelineBatch { Number = "C-1", Direction = TransactionDirection.Receipt, MaterialId = t1.MaterialId, TankId = t1.Id, NominatedL15 = 50_000, PlannedUtc = w.Now.AddDays(1), Status = BatchStatus.Planned });
        var f = watch.Fits().Single(x => x.Operation == "pretovar cevovodom C-1"); True(f.Together && f.OverL == 30_000, $"zajedno: {f.OverL}"); b.NominatedL15 = 150_000; f = watch.Fits().Single(x => x.Operation == "pretovar cevovodom C-1"); True(!f.Together && f.OverL == 130_000, $"sama: {f.OverL}");
        True(w.Sp.GetServices<IFeature>().OfType<TankWatchFeature>().Single().Attention().Any(a => a.Code == "tank-fit"), "nema upozorenja");
    }

    [Fact(DisplayName = "zabrana točenja u kritičnom stanju je podrazumevano isključena")]
    public async Task Zabrana()
    {
        var (w, g) = World(); using var _ = w; var t = w.Tank("T1"); var b = w.Get<TankWatchBook>(); b.SaveLimits(t.Id, Limits()); await Run(w, g, 1); g.Volume["T1"] = 1_510_000; await Run(w, g, 0.25);
        TankGuard.EnsureAllowed(w.Store, t); var s = b.Settings(); s.BlockCritical = true; b.SaveSettings(s); Throws<TmsException>(() => TankGuard.EnsureAllowed(w.Store, t), "u kritičnom stanju"); TankGuard.EnsureAllowed(w.Store, w.Tank("T2"));
        var x = Transfer(w, "T2", "T1", TransferStatus.Created); await ThrowsAsync(() => w.Get<TransferService>().StartAsync(x.Id, null), "kritičnom stanju"); Eq(TransferStatus.Created, x.Status);
        // Prepun rezervoar mora moći da se isprazni u drugi.
        var back = Transfer(w, "T1", "T2", TransferStatus.Created); await w.Get<TransferService>().StartAsync(back.Id, null); Eq(TransferStatus.InProgress, back.Status);
    }

    [Fact(DisplayName = "obaveštenja: jedno po događaju, u poplavi jedno zbirno, a nepotvrđen alarm se javlja još jednom")]
    public async Task Obavestenja()
    {
        var (w, g) = World(); using var _ = w; var o = w.Get<OutboundService>(); o.Save(new NotificationRule { Name = "H", Channel = OutboundChannel.Webhook, Target = "https://erp.example/hook", Kinds = { NotificationKind.TankAlarm } }, null); int Sent() => w.Store.Set<OutboundMessage>().Count(m => m.Kind == NotificationKind.TankAlarm);
        await Run(w, g, 2); g.Volume["T1"] -= 30_000; await Run(w, g, 5); Eq(1, Sent(), "nastanak:"); await Run(w, g, 30); Eq(2, Sent(), "podsetnik:");
        var s = w.Get<TankWatchBook>().Settings(); s.FloodCount = 2; w.Get<TankWatchBook>().SaveSettings(s); foreach (var n in new[] { "T2", "T6", "T7", "T10" }) g.Volume[n] -= 30_000; await Run(w, g, 1); Eq(3, Sent(), "poplava:"); True(w.Get<TankWatchService>().Overview().Flood, "poplava nije označena");
    }

    [Fact(DisplayName = "probe zaštite: rok, najava i proba koja nije prošla")]
    public void Probe()
    {
        using var w = new TestWorld(); var b = w.Get<TankWatchBook>(); var id = w.Tank("T1").Id; OverfillTest T(int day, int? due, OverfillTestResult r = OverfillTestResult.Passed, string? note = null) => new() { TankId = id, DoneOn = new(2026, 3, day), DoneBy = "Služba održavanja", NextDue = due is { } d ? new DateOnly(2026, 3, 10).AddDays(d) : null, Result = r, Note = note };
        OverfillTestState State() => b.TestStates().Single(t => t.TankId == id).State; Eq(OverfillTestState.None, State());
        Throws<TmsException>(() => b.AddTest(T(11, 100)), "budućnosti"); Throws<TmsException>(() => b.AddTest(T(9, -5)), "posle datuma"); Throws<TmsException>(() => b.AddTest(T(9, 90, OverfillTestResult.Failed)), "šta je nađeno");
        b.AddTest(T(5, 90)); Eq(OverfillTestState.Valid, State()); b.AddTest(T(6, 20)); Eq(OverfillTestState.DueSoon, State()); b.AddTest(T(7, 0)); w.Clock.Now = w.Clock.Now.AddDays(1); Eq(OverfillTestState.Overdue, State());
        var failed = b.AddTest(T(8, 90, OverfillTestResult.Failed, "Davač ne reaguje")); Eq(OverfillTestState.Failed, State()); b.DeleteTest(failed.Id); Eq(OverfillTestState.Overdue, State());
    }

    [Fact(DisplayName = "mesec: broj, vreme bez potvrde i najčešći alarmi; nepotvrđen ulazi sa dosadašnjim čekanjem")]
    public void Mesec()
    {
        using var w = new TestWorld(); var id = w.Tank("T1").Id; TankAlarm A(int day, int? ack, TankAlarmKind k = TankAlarmKind.High, int repeats = 0) => w.Store.Add(new TankAlarm { TankId = id, Kind = k, Priority = AlarmPriority.Medium, RaisedUtc = new DateTime(2026, 3, day, 7, 0, 0, DateTimeKind.Utc), ClearedUtc = new DateTime(2026, 3, day, 7, 30, 0, DateTimeKind.Utc), AckUtc = ack is { } m ? new DateTime(2026, 3, day, 7, 0, 0, DateTimeKind.Utc).AddMinutes(m) : null, Repeats = repeats });
        A(2, 10, repeats: 2); A(3, 20); A(10, null, TankAlarmKind.Low); var x = w.Get<TankWatchBook>().Month(null);
        True(x is { Count: 3, Repeats: 2, Acknowledged: 2, Waiting: 1, AverageAckMinutes: 30, LongestAckMinutes: 60, AverageActiveMinutes: 30 } && x.MostFrequent[0] is { Kind: TankAlarmKind.High, Count: 4 }, x.ToString());
        Eq(0, w.Get<TankWatchBook>().Month("2026-02").Count); Throws<TmsException>(() => w.Get<TankWatchBook>().Month("mart"), "GGGG-MM");
    }

    [Fact(DisplayName = "pomoćnik: upit „alarmi“ radi bez modela i na engleskom nema srpskih slova")]
    public async Task Pomocnik()
    {
        var (w, g) = World(); using var _ = w; var tools = w.Get<AssistantTools>(); var all = Permissions.All.Select(p => p.Key).ToList(); ToolAnswer Ask(string json = "{}") => tools.Run("alarmi", JsonDocument.Parse(json).RootElement, all);
        True(Ask() is { Rows.Count: 0, Note: not null }, "prazan spisak"); await Run(w, g, 2); g.Volume["T1"] -= 30_000; await Run(w, g, 1); var x = Ask(); True(x.Rows.Count == 1 && x.Rows[0].Count == x.Head.Count, "redovi"); Eq(0, Ask("{\"rezervoar\":\"T2\"}").Rows.Count);
        var v = w.Get<TankWatchService>().Overview(); var texts = x.Rows[0].Concat(x.Head).Append(x.Title).Append(x.Note!).Concat(v.Events.SelectMany(e => e.Evidence.Concat(e.Checks).Append(e.Cause).Concat(e.Alarms.Select(a => a.Text)))).Concat(Enum.GetValues<TankAlarmKind>().Select(k => $"Rezervoar T1: {Word(k)} (5 L, granica 4 L)."));
        foreach (var text in texts) { var en = MessageCatalog.Translate(text, "en"); True(!en.Any(c => "čćžšđČĆŽŠĐ".Contains(c)) && (en != text || text.Length < 4 || text.EndsWith("UTC")), $"bez prevoda: {text} -> {en}"); }
    }
    [Theory(DisplayName = "izmišljen terminal: ima alarm, prijem koji ne staje i rok za probu, na oba jezika")]
    [InlineData("sr")]
    [InlineData("en")]
    public async Task Primer(string language)
    {
        using var w = new TestWorld(); DemoTerminal.Run(w.Sp, language); DemoFeatures.Run(w.Sp, language); SimulationBootstrap.Sync(w.Sp, false); await w.Get<TankWatchService>().TickAsync(); w.Clock.Now = w.Clock.Now.AddMinutes(1); await w.Get<TankWatchService>().TickAsync();
        var items = w.Sp.GetServices<IFeature>().OfType<TankWatchFeature>().Single().Attention().ToList(); True(items.Count(i => i.Code == "tank-alarm") == 1 && items.Any(i => i.Code == "tank-fit") && items.Count(i => i.Code == "overfill-test") == 2, string.Join(" | ", items.Select(i => i.Text))); True(w.Get<TankWatchBook>().Month(null).Count > 1, "nema istorije");
    }

    [Fact(DisplayName = "baza: tabele nadzora ulaze u model, prioriteti kao jsonb")]
    public void Tabele()
    {
        using var db = new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>().UseNpgsql("Host=nema").UseSnakeCaseNamingConvention().Options);
        foreach (var (type, table) in new[] { (typeof(TankLimits), "tank_limits"), (typeof(TankWatchSettings), "tank_watch_settings"), (typeof(TankAlarm), "tank_alarms"), (typeof(OverfillTest), "overfill_tests") }) Eq(table, db.Model.FindEntityType(type)?.GetTableName());
        True(db.Model.FindEntityType(typeof(TankWatchSettings))!.FindNavigation("Priorities")!.TargetEntityType.IsMappedToJson(), "prioriteti nisu jsonb");
    }
    private static string Word(TankAlarmKind k) => (string)typeof(TankGuard).Assembly.GetType("Tms.Application.TankWatchText")!.GetMethod("Kind")!.Invoke(null, new object[] { k })!;
}
