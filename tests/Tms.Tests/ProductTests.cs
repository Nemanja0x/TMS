using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Kvalitet, kvote i kredit, termini, prilozi i izveštaji (docs/plan-proizvoda.md, prvi krug).</summary>
public class ProductTests
{
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    private static (ServiceProvider Sp, ITmsStore Store, Clock Clock) Build()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build(); var clock = new Clock();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config);
        var sp = services.AddSingleton<TimeProvider>(clock).BuildServiceProvider();
        SeedData.Run(sp); SimulationBootstrap.Sync(sp, false);
        return (sp, sp.GetRequiredService<ITmsStore>(), clock);
    }
    private static Tank TankOf(ITmsStore s, string name) => s.Set<Tank>().First(t => t.Name == name);
    private static QualityTestInput Sample(Tank t, DateTime? at = null, params (string, decimal)[] r) => new(t.Id, null, at, "Lab", "L-1", null, null, r.Select(x => new QualityResult { Property = x.Item1, Value = x.Item2 }).ToList());

    /// <summary>Prvi demo nalog od čekaonice do otpremnice.</summary>
    private static async Task<int> Load(ServiceProvider sp)
    {
        var queue = sp.GetRequiredService<QueueService>(); var field = sp.GetRequiredService<FieldEventService>(); var plant = sp.GetRequiredService<SimulatedPlant>();
        var id = queue.CheckIn("TAG-1001").Single().ShipmentId;
        var entry = await queue.ConfirmAsync(id, "1234");
        await field.OnPlateReadAsync("NI-123 AA"); await field.OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId);
        foreach (var c in new[] { 1, 2, 3 }) await sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, c, null);
        for (var i = 0; i < 200 && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await field.OnMeterTicketAsync(ticket);
        return id;
    }

    [Fact(DisplayName = "kvalitet: bez puštanja nema utovara; nova roba traži nov uzorak, poravnanje ne")]
    public async Task PustanjeRobe()
    {
        var (sp, store, clock) = Build(); using var _ = sp; var q = sp.GetRequiredService<QualityService>(); var t1 = TankOf(store, "T1");
        True(q.TankState(t1).CanLoad, "rezervoar koji ne traži puštanje je zaustavljen");
        t1.RequiresRelease = true;
        Eq(TankQualityState.AwaitingSample, q.TankState(t1).State);
        await ThrowsAsync(() => Load(sp), "nije puštena");
        q.Save(new QualitySpec { Name = "D", MaterialId = t1.MaterialId, Limits = { new QualityLimit { Property = "Gustina", Min = 820, Max = 845 }, new QualityLimit { Property = "Sumpor", Max = 10 } } });
        var bad = q.SaveTest(0, Sample(t1, null, ("gustina", 850)));
        Eq(TankQualityState.AwaitingDecision, q.TankState(t1).State);
        var checks = q.Evaluate(bad); Eq(QualityCheckState.AboveMax, checks[0].State); Eq(QualityCheckState.Missing, checks[1].State);
        Eq(403, Assert.Throws<TmsException>(() => q.Decide(bad.Id, true, "hitno", false)).StatusCode);
        Eq(409, Assert.Throws<TmsException>(() => q.Decide(bad.Id, true, " ", true)).StatusCode);
        q.Decide(bad.Id, false, "van granica", false);
        Eq(TankQualityState.Rejected, q.TankState(t1).State);
        t1.RequiresRelease = false; True(!q.TankState(t1).CanLoad, "odbijena roba se toči kada rezervoar ne traži puštanje"); t1.RequiresRelease = true;
        clock.Now = clock.Now.AddMinutes(1);
        var good = q.SaveTest(0, Sample(t1, null, ("Gustina", 835), ("Sumpor", 10)));       // vrednost na samoj granici je u granicama
        q.Decide(good.Id, true, null, false);
        Eq(TankQualityState.Released, q.TankState(t1).State);
        Throws<TmsException>(() => q.Decide(good.Id, false, "predomislio se", true), "već odlučeno");
        clock.Now = clock.Now.AddMinutes(1);
        sp.GetRequiredService<StockService>().ReconcileGain(t1.Id, 100, null);
        Eq(TankQualityState.Released, q.TankState(t1).State, "poravnanje nije nova roba");
        sp.GetRequiredService<StockService>().CreateSublot(t1, 1000, "prijem");
        Eq(TankQualityState.AwaitingSample, q.TankState(t1).State);
    }

    [Fact(DisplayName = "kvota: rezervisano i utovareno se računa, izuzetak važi samo za odobreno prekoračenje")]
    public async Task Kvote()
    {
        var (sp, store, _) = Build(); using var d = sp; var l = sp.GetRequiredService<LiftingService>(); var queue = sp.GetRequiredService<QueueService>();
        var customer = store.Set<Company>().First(c => c.ExternalId == "2001"); var ed = store.Set<Product>().First(p => p.Code == "ED"); var id = queue.CheckIn("TAG-1001").Single().ShipmentId;
        var quota = l.Save(new Quota { CustomerId = customer.Id, ProductId = ed.Id, QuantityL15 = 7000, Period = QuotaPeriod.Day });
        var check = l.Check(id); True(!check.Allowed, "prekoračenje nije nađeno"); Eq(1000m, check.Findings.Single().Overrun);
        var refused = await Assert.ThrowsAsync<TmsException>(() => queue.EnqueueAsync(id, false));
        Eq(2, refused.Details.Count);
        // Vozač ne vidi podatke kupca.
        var driver = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(id, "1234")); Eq(0, driver.Details.Count); True(!driver.Message.Contains("Kvota"), driver.Message);
        l.Waive(id, "dogovoreno sa prodajom"); True(l.Check(id).Allowed, "izuzetak ne važi");
        quota.QuantityL15 = 6000; True(!l.Check(id).Allowed, "izuzetak pokriva i prekoračenje veće od odobrenog");
        quota.QuantityL15 = 8000; True(l.Check(id).Allowed, "količina tačno do kvote je odbijena");
        await Load(sp);
        var usage = l.QuotaOverview().Single(); Eq(8000m, usage.LoadedL15); Eq(0m, usage.RemainingL15); Eq(0m, usage.ReservedL15);
        quota.Blocking = false; quota.QuantityL15 = 1; Eq(1, l.QuotaOverview().Count);
    }

    [Fact(DisplayName = "kredit: dugovanje iz ERP-a i vrednost otvorenih naloga; zaustavljen kupac; nepoznata cena se kaže")]
    public async Task Kredit()
    {
        var (sp, store, clock) = Build(); using var _ = sp; var l = sp.GetRequiredService<LiftingService>(); var queue = sp.GetRequiredService<QueueService>();
        var second = queue.CheckIn("TAG-1002").Single().ShipmentId;                 // kupac 2002: 10.000 L benzina i 10.000 L gasnog ulja
        var a = l.Import("2002", 20_000, 5_000, null, null);
        True(l.Check(second).Findings.Single().Code.StartsWith("PRICE") && l.Check(second).Allowed, "nepoznata cena mora da upozori, a ne da zaustavi");
        foreach (var o in store.Set<Order>().Where(o => o.PartnerId == a.CustomerId)) o.UnitPrice = 1000;
        True(!l.Check(second).Allowed, "20.000 vrednosti na 15.000 raspoloživih"); Eq(5000m, l.Check(second).Findings.Single().Overrun);
        l.Import("2002", null, 0, null, null); True(l.Check(second).Allowed, "tačno do limita je odbijeno");
        await queue.EnqueueAsync(second, false);
        Eq(20_000m, l.CreditOverview().Single().ReservedValue);
        var first = queue.CheckIn("TAG-1001").Single().ShipmentId;
        True(!l.Check(first).Allowed, "vrednost naloga koji je u redu nije uračunata");
        clock.Now = clock.Now.AddMinutes(1);
        l.Import("2002", 100_000, null, true, "neplaćene fakture"); True(l.Check(first).Findings.Any(f => f.Code.StartsWith("HOLD")), "zaustavljen kupac nije prepoznat");
        Throws<TmsException>(() => l.Import("9999", 1, 1, null, null), "Nepoznat kupac");
    }

    [Fact(DisplayName = "termini: kapacitet, dupli termin, prijava u svoje vreme i prelazak na letnje vreme")]
    public async Task Termini()
    {
        var (sp, store, clock) = Build(); using var _ = sp; var ap = sp.GetRequiredService<AppointmentService>(); var terminal = sp.GetRequiredService<TerminalService>(); var queue = sp.GetRequiredService<QueueService>();
        clock.Now = new DateTimeOffset(2027, 3, 27, 6, 0, 0, TimeSpan.Zero);
        terminal.Save(new TerminalSettings { Name = "T", TimeZone = "Europe/Belgrade", AppointmentRequired = true, EarlyMinutes = 30, LateMinutes = 15 });
        var plan = ap.Save(new SlotSchedule { Name = "Utovar", Days = Enum.GetValues<DayOfWeek>().ToList(), StartMinute = 0, EndMinute = 24 * 60, SlotMinutes = 60, Capacity = 1 });
        Eq(24, ap.Slots(new DateOnly(2027, 3, 27)).Count); Eq(23, ap.Slots(new DateOnly(2027, 3, 28)).Count, "dan prelaska na letnje vreme");
        var slot = ap.Slots(new DateOnly(2027, 3, 27)).Single(s => terminal.ToLocal(s.StartUtc).Hour == 10);
        Eq(new DateTime(2027, 3, 27, 9, 0, 0), slot.StartUtc);
        var id = queue.CheckIn("TAG-1001").Single().ShipmentId; var s = store.Get<Shipment>(id);
        await ThrowsAsync(() => queue.ConfirmAsync(id, "1234"), "nije zakazan termin");
        ap.Book(new BookRequest(plan.Id, slot.StartUtc, s.CarrierId!.Value, s.VehicleId, id, null));
        Throws<TmsException>(() => ap.Book(new BookRequest(plan.Id, slot.StartUtc, s.CarrierId!.Value, null, null, null)), "popunjen");
        Throws<TmsException>(() => ap.Book(new BookRequest(plan.Id, slot.StartUtc.AddHours(2), s.CarrierId!.Value, null, id, null)), "već ima");
        Throws<TmsException>(() => ap.Book(new BookRequest(plan.Id, slot.StartUtc.AddMinutes(7), s.CarrierId!.Value, null, null, null)), "ne postoji");
        await ThrowsAsync(() => queue.ConfirmAsync(id, "1234"), "10:00");                  // prerano: poruka kaže kada počinje, po satu terminala
        clock.Now = new DateTimeOffset(2027, 3, 27, 8, 30, 0, TimeSpan.Zero);
        await queue.ConfirmAsync(id, "1234");
        Eq(AppointmentStatus.Arrived, ap.List(slot.StartUtc, slot.EndUtc).Single().Status);
        Throws<TmsException>(() => ap.Cancel(ap.List(slot.StartUtc, slot.EndUtc).Single().Id), "još nije stiglo");
    }

    [Fact(DisplayName = "prilozi: samo pravi PDF i slike; uz otpremnicu idu samo oni iz rezervoara iz kojih je točeno")]
    public async Task Prilozi()
    {
        var (sp, store, _) = Build(); using var d = sp; var a = sp.GetRequiredService<AttachmentService>(); var pdf = Encoding.ASCII.GetBytes("%PDF-1.7 proba");
        Eq(415, Assert.Throws<TmsException>(() => a.Add("Tank", 1, AttachmentKind.Other, true, "x.pdf", Encoding.ASCII.GetBytes("<html>"))).StatusCode);
        Throws<TmsException>(() => a.Add("User", 1, AttachmentKind.Other, true, "x.pdf", pdf));
        Eq(404, Assert.Throws<TmsException>(() => a.Add("Tank", 999, AttachmentKind.Other, true, "x.pdf", pdf)).StatusCode);
        var used = a.Add("Tank", TankOf(store, "T1").Id, AttachmentKind.QualityCertificate, true, "..\\..\\sertifikat \"T1\".pdf", pdf); Eq("sertifikat T1.pdf", used.FileName);
        a.Add("Tank", TankOf(store, "T2").Id, AttachmentKind.QualityCertificate, true, "T2.pdf", pdf); a.Add("Tank", TankOf(store, "T1").Id, AttachmentKind.Other, false, "interno.pdf", pdf);
        var id = await Load(sp);
        Eq("sertifikat T1.pdf", store.Set<Document>().Single(x => x.ShipmentId == id && x.Type == DocumentType.QualityCertificate).Title);
        Throws<TmsException>(() => a.Delete(used.Id), "već izdat"); True(a.Read(used.Id).Data.SequenceEqual(pdf), "sadržaj se razlikuje");
    }

    [Fact(DisplayName = "izveštaji: zbirovi se slažu sa transakcijama, svaki izveštaj se izvršava i pravi ispravan Excel")]
    public async Task Izvestaji()
    {
        var (sp, store, clock) = Build(); using var _ = sp; var reports = sp.GetRequiredService<ReportService>();
        var id = await Load(sp); clock.Now = clock.Now.AddMinutes(1);
        var day = DateOnly.FromDateTime(sp.GetRequiredService<TerminalService>().ToLocal(store.Set<Transaction>().First().EndedUtc)); var f = new ReportFilter(day.AddDays(-1), day.AddDays(1));
        var net = store.Set<Transaction>().Where(t => t.ShipmentId == id).Sum(t => t.NetVolumeL15);
        decimal Total(string report, string column) { var r = reports.Run(report, f); return Convert.ToDecimal(r.Totals![r.Columns.FindIndex(c => c.Title == column)]); }
        foreach (var r in new[] { "loads", "by-product", "by-customer", "by-arm" }) Eq(net, Total(r, "Utovareno L15"), r);
        Eq(net, Total("by-tank", "Izdato L15")); Eq(4, reports.Run("loads", f).Rows.Count);           // četiri otpremnice, iako su točene tri komore
        Eq(7.2m, Total("additives", "Utrošeno L"));                                                // 16.000 L × 300 ml/m3 + 6.000 L × 400 ml/m3
        Eq(0, reports.Run("loads", new ReportFilter(day.AddDays(-5), day.AddDays(-4))).Rows.Count);
        await sp.GetRequiredService<ShipmentService>().SetStatusAsync(sp.GetRequiredService<QueueService>().CheckIn("TAG-1002").Single().ShipmentId, ShipmentStatus.Cancelled);
        Eq(1, reports.Run("cancelled", f).Rows.Count);
        sp.GetRequiredService<LiftingService>().Save(new Quota { CustomerId = store.Set<Company>().First(c => c.ExternalId == "2001").Id, QuantityL15 = 50_000 });
        foreach (var info in ReportService.All)
        {
            var r = reports.Run(info.Id, f); True(r.Rows.All(x => x.Count == r.Columns.Count), $"{info.Id}: broj ćelija");
            using var zip = new ZipArchive(new MemoryStream(Spreadsheet.Write(r.Title, r.Columns.Select(c => c.Title).ToList(), r.Rows)));
            foreach (var part in zip.Entries) { using var s = part.Open(); System.Xml.Linq.XDocument.Load(s); }
        }
        True(reports.Run("quotas", f).Rows.Count == 1 && reports.Run("turnaround", f).Rows.Count == 1 && reports.Run("stock", f).Rows.Count > 5, "izveštaj bez redova");
        Throws<TmsException>(() => reports.Run("loads", new ReportFilter(day, day.AddDays(-1))), "pre početka");
    }

    [Fact(DisplayName = "početni podaci za prikaz: rade na oba jezika i sadrže po jedan primer blokade")]
    public void Prikaz()
    {
        foreach (var language in new[] { "en", "sr" })
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
            using var sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
            SeedData.Run(sp, language); DemoTerminal.Run(sp, language); var store = sp.GetRequiredService<ITmsStore>();
            var lifting = sp.GetRequiredService<LiftingService>(); var loads = store.Set<Shipment>().Where(s => s.Type == ShipmentType.TruckLoading).ToList();
            Eq(1, loads.Count(s => !lifting.Check(s.Id).Allowed)); Eq(1, sp.GetRequiredService<QualityService>().States().Count(s => !s.CanLoad)); Eq(2, store.Set<Appointment>().Count());
            True(language == "sr" || !store.Set<Company>().ToList().Any(c => c.Name.Any(ch => "čćšžđČĆŠŽĐ".Contains(ch))), "srpski naziv u engleskim podacima");
        }
    }
}
