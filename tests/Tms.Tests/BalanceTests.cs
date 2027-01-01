using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Izmišljen terminal sa satom koji test sam pomera; koriste ga testovi novih oblasti.</summary>
public sealed class TestWorld : IDisposable
{
    public sealed class TestClock : TimeProvider { public DateTimeOffset Now = new(2026, 3, 10, 8, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }
    public readonly ServiceProvider Sp; public readonly TestClock Clock = new(); public readonly ITmsStore Store;
    public DateTime Now => Clock.Now.UtcDateTime;
    public TestWorld(Action<IServiceCollection>? more = null, Dictionary<string, string?>? settings = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).AddInMemoryCollection(settings ?? new()).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).AddSingleton<TimeProvider>(Clock);
        more?.Invoke(services); Sp = services.BuildServiceProvider();
        SeedData.Run(Sp); SimulationBootstrap.Sync(Sp, false); Store = Get<ITmsStore>();
        Get<TerminalService>().Save(new TerminalSettings { Name = "T", Currency = "EUR", TimeZone = "Etc/UTC", DocumentLanguage = "sr" });
    }
    public T Get<T>() where T : notnull => Sp.GetRequiredService<T>();
    public Tank Tank(string name) => Store.Set<Tank>().First(t => t.Name == name);
    public Company Company(string code) => Store.Set<Company>().First(c => c.ExternalId == code);
    public void Dispose() => Sp.Dispose();
}

/// <summary>Dnevni bilans, uzroci razlike i merila (docs/plan-proizvoda.md, treći krug).</summary>
public class BalanceTests
{
    private static readonly DateOnly Day = new(2026, 3, 9);
    private static DateTime At(int hour, int minute = 0, int day = 9) => new(2026, 3, day, hour, minute, 0, DateTimeKind.Utc);
    private static void Snap(TestWorld w, Tank t, DateTime at, decimal volume, decimal temperature = 15) => w.Store.Add(new TankSnapshot { TankId = t.Id, AtUtc = at, VolumeL = volume, BookedL = volume, TemperatureC = temperature });
    private static Arm Arm(TestWorld w) => w.Store.Set<Arm>().First(a => a.Name == "FKIC A1L-1");
    private static Transaction Dispatch(TestWorld w, Tank t, DateTime start, DateTime end, decimal quantity) => w.Store.Add(new Transaction
    {
        Reference = $"R{start:ddHHmm}", ShipmentId = w.Store.Set<Shipment>().First().Id, Direction = TransactionDirection.Dispatch, ArmId = Arm(w).Id, NetVolumeL15 = quantity, StartedUtc = start, EndedUtc = end,
        Draws = { new SublotDraw { SublotId = w.Store.Set<Sublot>().First(s => s.TankId == t.Id).Id, TankId = t.Id, MaterialId = t.MaterialId, Quantity = quantity } }
    });
    private static decimal Part(DailyBalance b, LossCause c) => b.Parts.Where(p => p.Cause == c).Sum(p => p.Quantity);
    private static DailyBalance Of(TestWorld w, Tank t) => w.Get<BalanceService>().Get(Day).Tanks.Single(b => b.TankId == t.Id);

    [Fact(DisplayName = "bilans: bez razlike kada se promet i merenja slažu, a razlika se deli na uzroke koji je u zbiru daju")]
    public void Uzroci()
    {
        using var w = new TestWorld(); var t = w.Tank("T1"); var meters = w.Get<MeterService>();
        Snap(w, t, At(0), 1_000_000); Dispatch(w, t, At(9), At(9, 30), 100_000); Snap(w, t, At(0, 0, 10), 900_000);
        var b = Of(w, t); True(b.Difference == 0 && b.Status == BalanceStatus.Ok && b.Parts.Count == 0 && b.Dispatches == 100_000, "dan bez razlike nije čist");

        // Merilo je pokazivalo 0,2 % manje nego što je prošlo: to se sazna tek na sledećem baždarenju i objašnjava 200 L.
        foreach (var s in w.Store.Set<TankSnapshot>().Where(s => s.AtUtc == At(0, 0, 10)).ToList()) s.VolumeL = 899_500;
        b = Of(w, t); True(b.Difference == -500 && Part(b, LossCause.Unexplained) == -500 && b.Allowed == 500 && b.Status == BalanceStatus.Ok, "razlika pre baždarenja");
        var meter = meters.Save(new Meter { Name = "M1", ArmId = Arm(w).Id });
        meters.Calibrate(meter.Id, new(CalibrationKind.Proving, At(6, 0, 10), new() { new() { IndicatedL = 1000, ReferenceL = 1002 } }, null, null, null, null, null));
        w.Get<BalanceService>().Save(new BalanceRule { TankId = t.Id, AllowanceL = 100, AllowancePercent = 0, StandingLossPermille = 1 });
        b = Of(w, t); Eq(-200m, Part(b, LossCause.Meter)); Eq(-31.7m, Part(b, LossCause.Evaporation)); Eq(b.Difference, b.Parts.Sum(p => p.Quantity)); Eq(BalanceStatus.Exceeded, b.Status);
    }

    [Fact(DisplayName = "bilans: točenje preko ponoći i roba koja čeka knjiženje nisu gubitak")]
    public void KnjizenjeUDrugomTrenutku()
    {
        using var w = new TestWorld(); var t = w.Tank("T1");
        Snap(w, t, At(0), 1_000_000); Dispatch(w, t, At(23, 30), At(0, 30, 10), 60_000); Snap(w, t, At(0, 0, 10), 970_000);
        var b = Of(w, t); True(b.Difference == -30_000 && Part(b, LossCause.Unposted) == -30_000 && Part(b, LossCause.Unexplained) == 0 && b.Status == BalanceStatus.Ok, $"preko ponoći: {b.Difference}, {b.Status}");

        // Vagoni su napunjeni, a obračun po vagi još nije urađen: roba je izašla, zaliha nije skinuta.
        var rail = w.Store.Set<Arm>().First(a => a.Name == "FKIC-VP-B"); var t6 = w.Tank("T6"); var order = w.Store.Set<Shipment>().First(s => s.Type == ShipmentType.RailLoading);
        Snap(w, t6, At(0), 500_000); Snap(w, t6, At(0, 0, 10), 440_000);
        w.Store.Add(new Transaction { Reference = "V", ShipmentId = order.Id, Direction = TransactionDirection.Dispatch, ArmId = rail.Id, ProductId = rail.ProductId, NetVolumeL15 = 60_000, StartedUtc = At(10), EndedUtc = At(11) });
        b = Of(w, t6); True(Part(b, LossCause.Unposted) == -60_000 && b.Status == BalanceStatus.Ok && b.Parts.Single().Reference == order.Number, "vagoni koji čekaju obračun");
    }

    [Fact(DisplayName = "bilans: razlika nastala pri prepumpavanju vidi se na rezervoaru koji nije referentan")]
    public void Prepumpavanje()
    {
        using var w = new TestWorld(); Tank a = w.Tank("T1"), b = w.Tank("T2");
        TankMeasurement M(DateTime at, decimal v) => new() { AtUtc = at, VolumeL = v, TemperatureC = 15 };
        var lot = w.Store.Add(new Sublot { Number = "T2-009", TankId = b.Id, MaterialId = b.MaterialId, OwnerId = b.OwnerId, CreatedUtc = At(12), ReceivedQuantity = 49_800, RemainingQuantity = 49_800, Kind = SublotKind.Transfer });
        w.Store.Add(new TankTransfer { Number = "T-000001", Status = TransferStatus.Completed, MaterialId = a.MaterialId, SourceTankId = a.Id, DestinationTankId = b.Id, SourceSublotId = w.Store.Set<Sublot>().First(s => s.TankId == a.Id).Id, StartedUtc = At(10), EndedUtc = At(12),
            TransferredQuantity = 49_800, CreatedSublotId = lot.Id, SourceStart = M(At(10), 1_000_000), SourceEnd = M(At(12), 950_000), DestinationStart = M(At(10), 500_000), DestinationEnd = M(At(12), 549_800) });
        Snap(w, a, At(0), 1_000_000); Snap(w, a, At(0, 0, 10), 950_000); Snap(w, b, At(0), 500_000); Snap(w, b, At(0, 0, 10), 549_800);
        var source = Of(w, a); Eq(-200m, source.Difference); Eq(-200m, Part(source, LossCause.Transfer)); Eq("T-000001", source.Parts.Single().Reference);
        var target = Of(w, b); True(target.Difference == 0 && target.Parts.Count == 0 && target.TransferIn == 49_800, "odredište se slaže sa sobom");
    }

    [Fact(DisplayName = "bilans: servis sam zaključuje dane, javlja prekoračenje, a pregledan dan se više ne menja")]
    public void Zakljucivanje()
    {
        using var w = new TestWorld(); var service = w.Get<BalanceService>(); var t = w.Tank("T2");
        for (var d = 0; d <= 9; d++) Snap(w, t, new DateTime(2026, 3, 1 + d, 0, 0, 0, DateTimeKind.Utc), 900_000 - d * 400);
        w.Clock.Now = new(2026, 3, 10, 0, 10, 0, TimeSpan.Zero); for (var i = 0; i < 20; i++) service.Tick();
        Eq(8, w.Store.Set<DailyBalance>().Count(b => b.TankId == t.Id), "pre isteka odlaganja");
        w.Clock.Now = new(2026, 3, 10, 0, 40, 0, TimeSpan.Zero); service.Tick(); Eq(9, w.Store.Set<DailyBalance>().Count(b => b.TankId == t.Id));
        Eq(9, service.Open().Count(b => b.TankId == t.Id)); Eq(9, w.Store.Set<LogEntry>().Count(l => l.Message.StartsWith("Dnevni bilans")));
        Eq(BalanceStatus.NoMeasurement, w.Store.Set<DailyBalance>().First(b => b.TankId == w.Tank("T1").Id).Status);

        var trend = service.Trend(t.Id); Eq(-9, trend.Streak); Eq(-3600m, trend.Total); var p = trend.Patterns.First(); True(p.Kind == PatternKind.Time && p.Slope == -400 && p.Explained == 1, $"obrazac {p}");
        var day = service.Open().First(b => b.TankId == t.Id);
        Throws<TmsException>(() => service.Review(day.Id, LossCause.Unexplained, " "), "šta je provereno");
        service.Review(day.Id, LossCause.Evaporation, "pregledano"); foreach (var s in w.Store.Set<TankSnapshot>().ToList()) s.VolumeL = 1;
        service.Close(day.Day); Eq(-400m, w.Store.Get<DailyBalance>(day.Id).Difference); Eq(8, service.Open().Count(b => b.TankId == t.Id) + w.Store.Set<DailyBalance>().Count(b => b.TankId == t.Id && b.Status == BalanceStatus.Ok));
        Throws<TmsException>(() => service.Close(new DateOnly(2026, 3, 10)), "kada prođe");
    }

    [Fact(DisplayName = "bilans: zapremina na temperaturi robe svodi se na 15 °C, a bez svođenja obrazac pokazuje temperaturu")]
    public void Temperatura()
    {
        var alpha = Expansion.Alpha(MaterialGroup.Diesel, 835); True(alpha > 0.0008m && alpha < 0.0009m, $"koeficijent širenja {alpha}");
        foreach (var observed in new[] { true, false })
        {
            using var w = new TestWorld(settings: new() { ["Tms:TankVolumeObserved"] = observed.ToString() }); var t = w.Tank("T2"); var temperatures = new[] { 15m, 17, 14, 18, 20, 13, 16, 19, 15 };
            for (var d = 0; d < temperatures.Length; d++) Snap(w, t, new DateTime(2026, 3, 1 + d, 0, 0, 0, DateTimeKind.Utc), Math.Round(900_000 / Expansion.Factor(alpha, temperatures[d]), 1), temperatures[d]);
            for (var d = 1; d <= 8; d++) w.Get<BalanceService>().Close(new DateOnly(2026, 3, d));
            var trend = w.Get<BalanceService>().Trend(t.Id); if (observed) { True(trend.Days.All(b => Math.Abs(b.Difference ?? 999) < 1), "svedena zapremina miruje"); continue; }
            var p = trend.Patterns.First(); True(p.Kind == PatternKind.Temperature && p.Explained > 0.99m && Math.Abs(p.Slope - 1) < 0.05m, $"obrazac {p}");
        }
    }

    [Fact(DisplayName = "merila: faktor iz probnih točenja, rok, blokada točenja i poništavanje starijeg baždarenja")]
    public async Task Merila()
    {
        using var w = new TestWorld(); var meters = w.Get<MeterService>(); var arm = Arm(w); var m = meters.Save(new Meter { Name = "M1", ArmId = arm.Id, BlockWhenExpired = true, IntervalVolumeL = 1_000_000 });
        Throws<TmsException>(() => meters.Save(new Meter { Name = "M2", ArmId = arm.Id }), "već merilo M1");
        Throws<TmsException>(() => meters.EnsureUsable(arm), "nema važeće baždarenje");
        CalibrationInput Runs(DateTime at, decimal? factor, params decimal[] reference) => new(CalibrationKind.Proving, at, reference.Select(r => new CalibrationRun { IndicatedL = 1000, ReferenceL = r }).ToList(), factor, null, "S-1", null, null);
        // Greška od 0,5 % je preko granice, ali je novi faktor ispravlja; bez ispravke merilo ne prolazi.
        True(!meters.Preview(m.Id, Runs(w.Now, null, 1005, 1005).Runs).WithinLimits, "greška preko granice");
        var failed = meters.Calibrate(m.Id, Runs(w.Now.AddDays(-2), 1m, 1005, 1005)); True(!failed.Passed && failed.ValidUntil is null, "neispravljeno merilo je prošlo");
        var ok = meters.Calibrate(m.Id, Runs(w.Now.AddDays(-1), null, 1005, 1005)); True(ok.Passed && ok.FactorAfter == 1.005m && ok.ValidUntil == new DateOnly(2027, 3, 9), $"ispravljeno: {ok.FactorAfter}, {ok.ValidUntil}");
        meters.EnsureUsable(arm); Eq(1.005m, w.Store.Get<Meter>(m.Id).AppliedFactor); Throws<TmsException>(() => meters.Calibrate(m.Id, Runs(w.Now.AddDays(-1), null, 1000)), "novije baždarenje");
        True(!meters.Preview(m.Id, Runs(w.Now, null, 999, 1001).Runs).WithinLimits, "rasipanje preko granice");
        // Merilo se ponovo proverava i posle zadate količine, a ručni unos kroz njega nije prošao.
        Dispatch(w, w.Tank("T1"), w.Now.AddHours(-2), w.Now.AddHours(-1), 950_000); Eq(MeterState.DueSoon, meters.View(m).State);
        Dispatch(w, w.Tank("T1"), w.Now.AddHours(-1), w.Now, 60_000).Manual = true; Eq(50_000m, meters.View(m).VolumeLeftL!.Value);
        w.Clock.Now = w.Clock.Now.AddYears(1); Eq(MeterState.Expired, meters.View(m).State);
        var id = w.Get<QueueService>().CheckIn("TAG-1001").Single().ShipmentId; await w.Get<QueueService>().ConfirmAsync(id, "1234"); var entry = w.Store.Set<QueueEntry>().First();
        await w.Get<FieldEventService>().OnPlateReadAsync("NI-123 AA"); await w.Get<FieldEventService>().OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId); entry.Plan[0].ArmId = arm.Id;
        var compartment = entry.Plan[0].CompartmentNo; if (w.Store.Get<Shipment>(id).Loadable().First(x => x.CompartmentNo == compartment).ProductId == arm.ProductId)
            await ThrowsAsync(() => w.Get<LoadingService>().StartAsync(entry.BayId!.Value, compartment, null), "nije dozvoljeno");
        else Assert.Fail("prva komora nije dizel");
    }
}
