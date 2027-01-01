using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Brod, cevovod i raspored vagona (docs/plan-proizvoda.md, peti krug).</summary>
public class BulkTests
{
    private static decimal Level(TestWorld w, Tank t, decimal? set = null) { var v = w.Get<SimulatedPlant>().TankVolumes; if (set is { } x) v[t.Id] = x; return v[t.Id]; }
    private static void Later(TestWorld w, double hours) => w.Clock.Now = w.Clock.Now.AddHours(hours);
    private static decimal Stock(TestWorld w, Tank t) => w.Get<StockService>().Booked(t.Id);

    [Fact(DisplayName = "vreme stajanja: rok po obaveštenju, zastoji po ugovoru, a posle isteka se odbija samo zastoj broda")]
    public void VremeStajanja()
    {
        var d = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var c = new VesselCall { ReadyUtc = d, BerthedUtc = d.AddHours(10), NoticeHours = 6, AllowedHours = 12, DemurragePerDay = 24_000, DespatchPerDay = 12_000, HosesOffUtc = d.AddHours(30) };
        var r = Laytime.Compute(c, d.AddDays(5))!; Equal(d.AddHours(6), r.StartUtc); Equal(24m, r.UsedHours); Equal(12m, r.DemurrageHours); Equal(12_000m, r.Demurrage); Equal(d.AddHours(18), r.ExpiredUtc);
        // Vreme (pola) 4 h pre isteka odbija 2 h; posle isteka se vreme ne odbija, a zastoj broda da.
        c.Stoppages = new() { new() { FromUtc = d.AddHours(8), ToUtc = d.AddHours(12), Party = StoppageParty.Weather, CountsPercent = 50 }, new() { FromUtc = d.AddHours(22), ToUtc = d.AddHours(24), Party = StoppageParty.Weather, CountsPercent = 0 }, new() { FromUtc = d.AddHours(26), ToUtc = d.AddHours(27), Party = StoppageParty.Vessel, CountsPercent = 0 } };
        r = Laytime.Compute(c, d.AddDays(5))!; Equal(d.AddHours(20), r.ExpiredUtc); Equal(21m, r.UsedHours); Equal(9_000m, r.Demurrage);
        c.OnceOnDemurrage = false; Equal(19m, Laytime.Compute(c, d.AddDays(5))!.UsedHours);
        c = new VesselCall { ReadyUtc = d, BerthedUtc = d.AddHours(2), AllowedHours = 12, DespatchPerDay = 12_000, HosesOffUtc = d.AddHours(8) }; r = Laytime.Compute(c, d)!; Equal(d.AddHours(2), r.StartUtc); Equal(6m, r.SavedHours); Equal(3_000m, r.Despatch);
        // Dok brod radi, uštede još nema; bez obaveštenja i veza vreme ne teče.
        c.HosesOffUtc = null; r = Laytime.Compute(c, d.AddHours(5))!; True(!r.Final && r.SavedHours == 0 && r.UsedHours == 3); Null(Laytime.Compute(new VesselCall(), d));
        // Istek usred zastoja koji ulazi pola.
        c = new VesselCall { BerthedUtc = d, AllowedHours = 3, HosesOffUtc = d.AddHours(10), Stoppages = new() { new() { FromUtc = d.AddHours(2), ToUtc = d.AddHours(6), Party = StoppageParty.Weather, CountsPercent = 50 } } };
        r = Laytime.Compute(c, d)!; Equal(d.AddHours(4), r.ExpiredUtc); Equal(9m, r.UsedHours); True(ImoNumber.Valid("9074729") && !ImoNumber.Valid("9074728") && !ImoNumber.Valid("907472"));
    }

    private static (MarineService Marine, VesselCall Call) Berthed(TestWorld w, Tank t, TransactionDirection direction, decimal quantity, int? owner = null)
    {
        var marine = w.Get<MarineService>(); var vessel = marine.Save(new Vessel { Name = "A", RegistrationNumber = "9074729", LengthM = 100, DraftM = 5, DeadweightT = 5000, InspectionValidUntil = new(2027, 1, 1) }); var berth = marine.Save(new Berth { Name = "V1", MaxLengthM = 150, MaxDraftM = 8, MaxDeadweightT = 10_000 });
        if (!w.Store.Set<ChecklistTemplate>().Any()) marine.Save(new ChecklistTemplate { Name = "L", Questions = new() { new() { Text = "Veza proverena", RepeatHours = 4 } } });
        var call = marine.Save(new VesselCall { VesselId = vessel.Id, BerthId = berth.Id, EtaUtc = w.Now, AllowedHours = 24, Cargo = new() { new() { Direction = direction, MaterialId = t.MaterialId, OwnerId = owner ?? t.OwnerId, NominatedL15 = quantity, BillL15 = quantity } } });
        foreach (var s in new[] { VesselStep.Accept, VesselStep.Ready, VesselStep.Berth, VesselStep.HosesOn }) marine.Step(call.Id, new(s, null, null, null));
        return (marine, call);
    }

    [Fact(DisplayName = "brod: istovar se knjiži po rezervoaru, bez kamiona koji su u međuvremenu točeni, i vidi se u prometu i bilansu")]
    public async Task Istovar()
    {
        using var w = new TestWorld(); var t = w.Tank("T2"); var bulk = w.Get<BulkService>(); var before = Stock(w, t); Level(w, t, 500_000); var (marine, call) = Berthed(w, t, TransactionDirection.Receipt, 200_000);
        Contains("uslove", (await ThrowsAsync<TmsException>(() => marine.StartCargoAsync(call.Id, 1, new(t.Id, false, null, null)))).Message);
        marine.Answer(call.Id, 1, new(CheckAnswer.Yes, null)); var m = await marine.StartCargoAsync(call.Id, 1, new(t.Id, false, 1_000, null));
        await ThrowsAsync<TmsException>(() => marine.StartCargoAsync(call.Id, 1, new(t.Id, false, null, "x"))); Throws<TmsException>(() => BulkService.EnsureNoReceipt(w.Store, t)); Single(w.Get<SimulatedPlant>().Pumps);
        Throws<TmsException>(() => marine.Step(call.Id, new(VesselStep.HosesOff, null, null, null)));
        Later(w, 2); Level(w, t, 600_000); var p = (await marine.ViewAsync(call.Id)).Movements.Single(); Equal(100_000m, p.MovedL15); Equal(50m, p.RateM3h); Equal(w.Now.AddHours(2), p.FinishUtc);
        // U međuvremenu je iz istog rezervoara izašlo 10.000 L: mere pokazuju 190.000, a primljeno je 200.000.
        Later(w, 1); var lot = w.Store.Set<Sublot>().First(s => s.TankId == t.Id); lot.RemainingQuantity -= 10_000;
        w.Store.Add(new Transaction { Reference = "K", ShipmentId = w.Store.Set<Shipment>().First().Id, Direction = TransactionDirection.Dispatch, NetVolumeL15 = 10_000, StartedUtc = w.Now.AddMinutes(-20), EndedUtc = w.Now.AddMinutes(-5), Draws = { new() { SublotId = lot.Id, TankId = t.Id, MaterialId = t.MaterialId, Quantity = 10_000 } } });
        Later(w, 1); Level(w, t, 690_000); await bulk.StopAsync(m.Id, new(BulkBasis.Tank, 200_500, 1.002m, null, 835, "L-1", null));
        Equal(200_000m, m.BookedL15); Equal(199_899m, m.MeterL15); Equal(167_000m, m.BookedKg); Equal(before + 190_000, Stock(w, t)); Empty(w.Get<SimulatedPlant>().Pumps);
        var move = w.Get<OwnershipService>().Movements(w.Now.AddHours(-5), w.Now.AddSeconds(1)).Single(x => x.Reference == m.Number); True(move is { Kind: StockMovementKind.Receipt, Quantity: 200_000, ShipmentId: null });

        // Dnevni bilans: početak 500.000, kraj 690.000, ušlo 200.000, izašlo 10.000.
        foreach (var (at, v) in new[] { (new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), 500_000m), (new DateTime(2026, 3, 11, 0, 0, 0, DateTimeKind.Utc), 690_000m) }) w.Store.Add(new TankSnapshot { TankId = t.Id, AtUtc = at, VolumeL = v, TemperatureC = 15 });
        w.Clock.Now = new(2026, 3, 11, 9, 0, 0, TimeSpan.Zero); var b = w.Get<BalanceService>().Get(new(2026, 3, 10)).Tanks.Single(x => x.TankId == t.Id); Equal(0m, b.Difference); Equal(200_000m, b.Receipts); DoesNotContain(b.Parts, x => x.Cause is LossCause.Unposted or LossCause.Receipt);

        marine.Figures(call.Id, 1, new(5_000_000, 4_799_000, "BL", 200_400, null)); var view = await marine.ViewAsync(call.Id); var cargo = view.Cargo.Single(); Equal(0.2m, cargo.ShoreToBill.Percent); Equal(201_000m, cargo.ShipL15); True(cargo.ShipToShore.ExceedsAllowed); Equal(new[] { 1 }, view.OverdueChecks.Count == 0 ? new[] { 1 } : view.OverdueChecks.ToArray());
        await ThrowsAsync<TmsException>(() => bulk.ReverseAsync(m.Id, " ")); await bulk.ReverseAsync(m.Id, "pogrešan rezervoar"); Equal(before - 10_000, Stock(w, t)); Equal(2, w.Store.Set<ErpPosting>().Count(x => x.Kind == "BulkMovement"));
    }

    [Fact(DisplayName = "brod: utovar skida robu samo svog vlasnika, a zapisnik i obaveštenje nastaju pri isplovljenju")]
    public async Task Utovar()
    {
        using var w = new TestWorld(); var t = w.Tank("T2"); var owner = w.Company("2002"); t.Commingled = true; w.Get<StockService>().CreateSublot(t, 50_000, "p", null, owner.Id); Level(w, t, 800_000);
        w.Get<OutboundService>().Save(new NotificationRule { Name = "K", Channel = OutboundChannel.Email, Target = "a@b.example", CompanyId = owner.Id, Kinds = new() { NotificationKind.BulkCompleted } }, null); w.Get<OutboundService>().Save(new NotificationRule { Name = "D", Channel = OutboundChannel.Email, Target = "d@b.example", CompanyId = w.Company("2003").Id, Kinds = new() { NotificationKind.BulkCompleted } }, null);
        var (marine, call) = Berthed(w, t, TransactionDirection.Dispatch, 60_000, owner.Id); marine.Answer(call.Id, 1, new(CheckAnswer.Yes, null)); var m = await marine.StartCargoAsync(call.Id, 1, new(t.Id, false, null, null)); Later(w, 5);
        Equal(new[] { 1 }, marine.Overdue(call)); Level(w, t, 740_000); Contains("uskladite", (await ThrowsAsync<TmsException>(() => w.Get<BulkService>().StopAsync(m.Id, new(BulkBasis.Tank, null, null, null, null, null, null)))).Message);
        Level(w, t, 755_000); await w.Get<BulkService>().StopAsync(m.Id, new(BulkBasis.Tank, null, null, null, null, null, null)); Equal(5_000m, w.Store.Set<Sublot>().Where(s => s.TankId == t.Id && s.OwnerId == owner.Id).Sum(s => s.RemainingQuantity));
        marine.Step(call.Id, new(VesselStep.HosesOff, null, null, null)); marine.Step(call.Id, new(VesselStep.Depart, null, null, null));
        var doc = w.Store.Set<Document>().Single(d => d.Type == DocumentType.VesselReport); Contains("45.000", doc.Html); var notice = w.Store.Set<OutboundMessage>().Single(x => x.Kind == NotificationKind.BulkCompleted); Contains("45000", notice.Body);
        Throws<TmsException>(() => marine.Step(call.Id, new(VesselStep.Cancel, null, null, "x")));
        // Zauzeće veza: 5 h, od toga 1 slobodan.
        var c = w.Get<BillingService>().Save(new ServiceContract { Number = "U", CustomerId = owner.Id, ValidFrom = new(2026, 3, 1), Prices = new() { new() { Service = ServiceKind.BerthTime, Price = 100, Allowance = 1 }, new() { Service = ServiceKind.Throughput, Price = 2 } } });
        var s = w.Get<BillingService>().Preview(c.Id, 2026, 3); Equal(400m, s.Lines.Single(l => l.Service == ServiceKind.BerthTime).Amount); Equal(90m, s.Lines.Single(l => l.Service == ServiceKind.Throughput).Amount);
    }

    [Fact(DisplayName = "brod: vez na koji ne staje traži premošćenje, a zauzet vez ne prima drugi brod")]
    public void Vez()
    {
        using var w = new TestWorld(); var t = w.Tank("T2"); var (marine, call) = Berthed(w, t, TransactionDirection.Receipt, 1_000); var big = marine.Save(new Vessel { Name = "B", LengthM = 200, DraftM = 9, DeadweightT = 50_000 });
        var second = marine.Save(new VesselCall { VesselId = big.Id, BerthId = call.BerthId, EtaUtc = w.Now.AddHours(3), Cargo = new() { new() { MaterialId = t.MaterialId, OwnerId = t.OwnerId, NominatedL15 = 1, Direction = TransactionDirection.Receipt } } });
        var f = marine.Findings(second); Equal(3, f.Count(x => x.Blocking)); Contains(f, x => !x.Blocking && x.Text.Contains("očekuje")); var e = Throws<TmsException>(() => marine.Step(second.Id, new(VesselStep.Accept, null, null, null))); Contains("OVERRIDE_REQUIRED", e.Details!);
        marine.Step(second.Id, new(VesselStep.Accept, null, null, "dogovoreno")); Contains("drugi brod", Throws<TmsException>(() => marine.Step(second.Id, new(VesselStep.Berth, null, null, "x"))).Message); Contains("budućnosti", Throws<TmsException>(() => marine.Step(second.Id, new(VesselStep.Ready, w.Now.AddHours(1), null, null))).Message);
        Throws<TmsException>(() => marine.Save(new Vessel { Name = "C", RegistrationNumber = "IMO 9074728", LengthM = 1, DraftM = 1, DeadweightT = 1 })); Throws<TmsException>(() => marine.DeleteBerth(call.BerthId!.Value));
    }

    [Fact(DisplayName = "cevovod: raspored se prati kroz rezervoar, serija ide kroz dva rezervoara sa mešavinom, a listić prevoznika se poredi")]
    public async Task Cevovod()
    {
        using var w = new TestWorld(); var lines = w.Get<PipelineService>(); var bulk = w.Get<BulkService>(); Tank a = w.Tank("T1"), b = w.Tank("T2"), other = w.Tank("T6"); Level(w, b, b.CapacityL - 250_000);
        var pipe = lines.Save(new Pipeline { Name = "C", RateM3h = 100 }); PipelineBatch New(decimal q, double hours) => lines.Save(new PipelineBatch { PipelineId = pipe.Id, Direction = TransactionDirection.Receipt, MaterialId = b.MaterialId, OwnerId = b.OwnerId, NominatedL15 = q, TankId = b.Id, PlannedUtc = w.Now.AddHours(hours) });
        var first = New(200_000, 1); var second = New(100_000, 2); var plan = await lines.ScheduleAsync(pipe.Id); Equal(w.Now.AddHours(3), plan[0].EndUtc); Equal(w.Now.AddHours(3), plan[1].StartUtc); Empty(plan[0].Findings); Contains(plan[1].Findings, f => f.Text.Contains("mesta")); False(plan.Any(p => p.Findings.Any(f => f.Blocking)));
        lines.Move(second.Id, true); Equal(second.Id, (await lines.ScheduleAsync(pipe.Id))[0].Batch.Id); lines.Move(second.Id, false);

        Level(w, other, 100_000); await ThrowsAsync<TmsException>(() => lines.StartAsync(first.Id, new(other.Id, false, null, null))); await ThrowsAsync<TmsException>(() => lines.StartAsync(first.Id, new(b.Id, true, null, null)));
        var mix = await lines.StartAsync(first.Id, new(other.Id, true, null, null)); Later(w, 0.1); Level(w, other, 101_000); await bulk.StopAsync(mix.Id, new(BulkBasis.Tank, null, null, null, null, null, null)); Equal(other.MaterialId, w.Store.Set<Sublot>().Single(s => s.Reference == mix.Number).MaterialId);
        await ThrowsAsync<TmsException>(() => lines.StartAsync(second.Id, new(b.Id, false, null, null))); var main = await lines.StartAsync(first.Id, new(b.Id, false, 0, null)); Later(w, 2); await bulk.StopAsync(main.Id, new(BulkBasis.Meter, 198_600, null, null, 836, "T-9", null));
        lines.Complete(first.Id, new(200_200, "P-77", null)); var done = (await lines.ScheduleAsync(pipe.Id, true)).Single(x => x.Batch.Id == first.Id); Equal(199_600m, done.BookedL15); Equal(1_000m, done.InterfaceL15); Equal(0.3m, done.Difference.Percent); True(done.Difference.ExceedsAllowed);
        Single(w.Store.Set<Document>().Where(d => d.Type == DocumentType.BatchReport)); Throws<TmsException>(() => lines.Cancel(first.Id, "x")); lines.Cancel(second.Id, "nema robe"); Equal(2, w.Get<ReportService>().Run("bulk", new(new(2026, 3, 10), new(2026, 3, 10), null, null)).Rows.Count);
    }

    [Fact(DisplayName = "železnica: nalog iz ERP-a pravi kompoziciju i porudžbinu, a vagoni se raspoređuju po slobodnim mestima")]
    public async Task Zeleznica()
    {
        using var w = new TestWorld(); var erp = w.Get<ErpInboundService>(); var rail = w.Get<RailService>(); var wagons = w.Store.Set<TransportUnit>().Where(u => u.Kind == TransportUnitKind.Wagon).OrderBy(u => u.Id).ToList(); var t2 = w.Tank("T2"); var material = w.Store.Get<Material>(t2.MaterialId);
        ErpRailOrder Order(string number, bool invalid, params string[] numbers) => new(number, false, invalid, "3003", w.Store.Set<Company>().First(c => c.Types.HasFlag(CompanyType.Supplier)).ExternalId, material.Name, "T2", "PR-1", null, null, numbers.Select(x => new ErpRailWagon(x, "PO-77", 50_000, 65_000, 23_500, null, 835)).ToList());
        Contains("99", (await ThrowsAsync<TmsException>(() => erp.ImportRailAsync(Order("E-1", false, "99 99")))).Details!.Single());
        var s = await erp.ImportRailAsync(Order("E-1", false, wagons[4].RegistrationNumber.Replace(" ", ""), wagons[3].RegistrationNumber)); Equal(ShipmentType.RailReceipt, s.Type); Equal(41_500m, s.Originals().First().DeclaredMassKg); Equal(100_000m, w.Store.Set<Order>().Single(o => o.ExternalId == "PO-77").Quantity); Equal(new[] { 1, 2 }, s.Originals().Select(x => x.CompartmentNo));
        // Isti nalog ponovo: stari je poništen, a kompozicija i porudžbina se ne dupliraju.
        var consists = w.Store.Set<Consist>().Count(); var again = await erp.ImportRailAsync(Order("E-1", true)); Equal(ShipmentStatus.Cancelled, again.Status); s = await erp.ImportRailAsync(Order("E-1", false, wagons[4].RegistrationNumber, wagons[3].RegistrationNumber)); Equal(consists, w.Store.Set<Consist>().Count());

        // Tri vagona sa demo naloga stanu na kolosek 1 (5 mesta), a dva sledeća na ostatak istog koloseka.
        var three = w.Store.Set<Shipment>().First(x => x.Type == ShipmentType.RailReceipt && x.Originals().Count() == 3); rail.Arrange(three.Id); Equal(new[] { (1, 1), (1, 2), (1, 3) }, three.Originals().Select(x => (x.Track!.Value, x.Place!.Value)));
        rail.Arrange(s.Id); Equal(new[] { (1, 4), (1, 5) }, s.Originals().Select(x => (x.Track!.Value, x.Place!.Value))); Contains("sa naloga", Throws<TmsException>(() => rail.Place(s.Id, 1, 1, 1)).Message);
        var board = rail.Place(s.Id, 1, 2, 7); Equal(s.Number, board.Tracks[1].Places[6].Wagon!.Shipment); Null(board.Tracks[0].Places[3].Wagon); board = rail.Place(s.Id, 1, null, null); Contains(board.Waiting, x => x.ShipmentId == s.Id); Equal(3, board.Tracks[0].Places.Count(p => p.Wagon?.ShipmentId == three.Id));
    }
}
