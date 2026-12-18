using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Tms.Infrastructure.Persistence.Postgres;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>
/// Celi tokovi rada preko servisa i simulirane opreme. Isti testovi se izvršavaju nad memorijskim skladištem
/// i nad PostgreSQL-om (klase na dnu fajla), da oba skladišta poštuju isti ugovor.
/// </summary>
public abstract class WorkflowTests
{
    /// <summary>Pravi servise sa početnim podacima terminala Niš nad skladištem koje bira izvedena klasa.</summary>
    protected abstract ServiceProvider Build();

    protected static ServiceProvider Create(Dictionary<string, string?> settings)
    {
        settings["Integration:Mode"] = "Simulation";
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
        sp.GetRequiredService<IStoreBootstrap>().InitializeAsync().GetAwaiter().GetResult();
        SeedData.Run(sp); SimulationBootstrap.Sync(sp, false);
        return sp;
    }

    protected static async Task Pump(ServiceProvider sp, int seconds = 200)
    {
        var plant = sp.GetRequiredService<SimulatedPlant>(); var events = sp.GetRequiredService<IFieldEvents>();
        for (var i = 0; i < seconds && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await events.OnMeterTicketAsync(ticket);
    }
    protected static int Id<TEntity>(ServiceProvider sp, Func<TEntity, bool> match) where TEntity : Entity => sp.GetRequiredService<ITmsStore>().Set<TEntity>().ToList().First(match).Id;

    [SkippableFact(DisplayName = "utovar: od čekaonice do otpremnice, zalihe i ERP")]
    public async Task Tok01()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var queue = sp.GetRequiredService<QueueService>(); var field = sp.GetRequiredService<FieldEventService>();
        var shipmentId = queue.CheckIn("TAG-1001").Single().ShipmentId;
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), "PIN");
        var entry = await queue.ConfirmAsync(shipmentId, "1234");
        Eq(QueueStatus.Called, entry.Status);
        await field.OnPlateReadAsync("NI-123 AA");
        await field.OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId);
        var loading = sp.GetRequiredService<LoadingService>();
        foreach (var c in new[] { 1, 2, 3 }) await loading.StartAsync(entry.BayId!.Value, c, null);
        await ThrowsAsync(() => loading.StartAsync(entry.BayId!.Value, 1, null), "u toku");
        await Pump(sp);
        var s = store.Get<Shipment>(shipmentId);
        Eq(ShipmentStatus.Loaded, s.Status);
        Eq(3, store.Set<Transaction>().Count(t => t.ShipmentId == shipmentId));          // tri komore, tri transakcije (komora 2 je jedan kontrolni segment)
        Eq(3000m, s.Segments.Single(x => x.ExactQuantity).LoadedQuantity);
        Eq(4, store.Set<Document>().Count(d => d.ShipmentId == shipmentId && d.Type == DocumentType.DeliveryNote));
        var t1 = Id<Tank>(sp, t => t.Name == "T1");
        Eq(1_200_000m - 16_000m, sp.GetRequiredService<StockService>().Booked(t1), "knjiženo T1");
        await field.OnCardReadAsync(CardReader.DocumentDesk, "TAG-1001", null);
        Eq(ShipmentStatus.Processed, s.Status);
        Eq(ErpPostingStatus.Pending, store.Set<ErpPosting>().Single().Status);          // u operaciji se poruka samo zapisuje
        Eq(1, await sp.GetRequiredService<ErpOutbox>().SendPendingAsync());                // šalje je pozadinski takt
        Eq(ErpPostingStatus.Sent, store.Set<ErpPosting>().Single().Status);
        True(store.Set<ErpPosting>().Single().Payload.Contains("M-ADD"), "ERP poruka nema utrošak aditiva");
        Eq(OrderStatus.Loaded, store.Set<Order>().First(o => o.ExternalId == "SO-9003").Status);
        await field.OnCardReadAsync(CardReader.ExitGate, "TAG-1001", null);
        True(queue.OpenEntryFor(shipmentId) is null, "vozilo je i dalje u redu");
        var shipments = sp.GetRequiredService<ShipmentService>();
        await shipments.SetStatusAsync(shipmentId, ShipmentStatus.Loaded); await shipments.SetStatusAsync(shipmentId, ShipmentStatus.Processed);
        Eq(1, store.Set<ErpPosting>().Count());                                         // ponovno zaključenje ne šalje otpremu u ERP drugi put
    }

    [SkippableFact(DisplayName = "red: drugo vozilo čeka dok se ostrvo ne oslobodi")]
    public async Task Tok02()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var queue = sp.GetRequiredService<QueueService>(); var field = sp.GetRequiredService<FieldEventService>();
        foreach (var bay in store.Set<Bay>().ToList().Where(b => b.Name != "A2")) bay.QueueEnabled = false;      // ostaje samo ostrvo A2 (donje punjenje)
        var second = await queue.EnqueueAsync(queue.CheckIn("TAG-1002").Single().ShipmentId, false);
        var first = await queue.EnqueueAsync(queue.CheckIn("TAG-1001").Single().ShipmentId, false);
        Eq(QueueStatus.Called, second.Status); Eq(QueueStatus.Waiting, first.Status);
        await field.OnCardReadAsync(CardReader.Island, "TAG-1002", second.BayId);
        var loading = sp.GetRequiredService<LoadingService>();
        await loading.StartAsync(second.BayId!.Value, 1, null); await loading.StartAsync(second.BayId!.Value, 2, null);
        await Pump(sp);
        Eq(QueueStatus.Loaded, second.Status); Eq(QueueStatus.Waiting, first.Status);      // signal je očitavanje kartice na mestu štampe
        await field.OnCardReadAsync(CardReader.DocumentDesk, "TAG-1002", null);
        Eq(QueueStatus.Called, first.Status);
    }

    [SkippableFact(DisplayName = "utovar: nedovoljno u sublot-u -> transakcija bez sublot-a, pa ručna dodela")]
    public async Task Tok03()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var queue = sp.GetRequiredService<QueueService>(); var stock = sp.GetRequiredService<StockService>();
        var t6 = store.Set<Tank>().First(t => t.Name == "T6");
        var only = store.Set<Sublot>().Single(x => x.TankId == t6.Id); only.RemainingQuantity = 4000;
        var entry = await queue.EnqueueAsync(queue.CheckIn("TAG-1001").Single().ShipmentId, false);
        await sp.GetRequiredService<FieldEventService>().OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId);
        await sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 3, null);
        await Pump(sp);
        var tx = store.Set<Transaction>().Single();
        Eq(4000m, only.RemainingQuantity); Eq(1, tx.Unassigned.Count(u => u.TankId == t6.Id));
        var fresh = stock.CreateSublot(t6, 20000, "test");
        stock.AssignSublot(tx.Id, tx.Unassigned.First(u => u.TankId == t6.Id).MaterialId, fresh.Id);
        Eq(14000m, fresh.RemainingQuantity); True(tx.Unassigned.All(u => u.TankId != t6.Id), "ostala je nedodeljena količina");
    }

    [SkippableFact(DisplayName = "prijem: pogrešan rezervoar je blokiran; istovremena otprema traži premošćenje")]
    public async Task Tok04()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var receipts = sp.GetRequiredService<ReceiptService>(); var master = sp.GetRequiredService<MasterDataService>();
        var receipt = store.Set<Shipment>().First(x => x.Type == ShipmentType.TruckReceipt);
        var arm = Id<Arm>(sp, a => a.Name == "FQIC-B1"); var t13 = Id<Tank>(sp, t => t.Name == "T13"); var t14 = Id<Tank>(sp, t => t.Name == "T14");
        await ThrowsAsync(() => receipts.StartAsync(receipt.Id, 1, arm, t13, null), "interni broj");
        receipt.InternalNumber = "PR-1";
        await ThrowsAsync(() => receipts.StartAsync(receipt.Id, 1, arm, t14, null), "mešanje");
        // Simulira otpremu u toku iz istog rezervoara.
        store.Add(new MeterAuthorization { Reference = "X", ArmId = 999, Direction = TransactionDirection.Dispatch, TankIds = { t13 }, Open = true });
        await ThrowsAsync(() => receipts.StartAsync(receipt.Id, 1, arm, t13, null), "blokiran");
        await receipts.StartAsync(receipt.Id, 1, arm, t13, "hitna potreba, odobrio VSPO");
        True(store.Set<LogEntry>().Any(l => l.Category == LogCategory.Override), "premošćenje nije zabeleženo");
        await Pump(sp);
        Eq(ShipmentStatus.Loaded, receipt.Status);
        var sublot = store.Set<Sublot>().ToList().Last(x => x.TankId == t13);
        Eq(receipt.Segments[0].LoadedQuantity, sublot.ReceivedQuantity);      // zaprimljeno = količina sa merila
        await receipts.FinalMeasurementAsync(receipt.Id);
        await receipts.PostAsync(receipt.Id, PostingMode.Declared, null, null);
        Eq(28000m, receipt.BookedVolumeL15); Eq(ShipmentStatus.Processed, receipt.Status);
        Eq("GoodsReceipt", store.Set<ErpPosting>().Single().Kind);
        receipt.Status = ShipmentStatus.Loaded; await receipts.PostAsync(receipt.Id, PostingMode.Declared, null, null, default, skipErp: true);
        Eq(1, store.Set<ErpPosting>().Count());                                                   // opcija "bez slanja u ERP": knjiženje se radi ručno
    }

    [SkippableFact(DisplayName = "povraćaj: storno vraća robu na stanje i nalog ide ponovo u red po prvom prioritetu")]
    public async Task Tok05()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var queue = sp.GetRequiredService<QueueService>(); var field = sp.GetRequiredService<FieldEventService>();
        var stock = sp.GetRequiredService<StockService>(); var receipts = sp.GetRequiredService<ReceiptService>(); var shipments = sp.GetRequiredService<ShipmentService>();
        var entry = await queue.EnqueueAsync(queue.CheckIn("TAG-1002").Single().ShipmentId, false);
        await field.OnCardReadAsync(CardReader.Island, "TAG-1002", entry.BayId);
        await sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null);
        await Pump(sp);
        var original = store.Get<Shipment>(entry.ShipmentId);
        var t6 = store.Set<Tank>().First(t => t.Name == "T6"); var before = stock.Booked(t6.Id);
        Eq(800_000m - 10_000m, before);
        var ret = shipments.Create(new Shipment { Type = ShipmentType.Return, ReturnCase = ReturnCase.LoadedGoods, OriginalShipmentId = original.Id, InternalNumber = "POV-1", Note = "pogrešno utovarena količina",
            Segments = { new Segment { CompartmentNo = 1, ProductId = original.Segments[0].ProductId, OrderedQuantity = 10000, TankId = t6.Id } } });
        await receipts.StartAsync(ret.Id, 1, Id<Arm>(sp, a => a.Name == "FC-AC-1"), null, null);
        await Pump(sp);
        Eq(before, stock.Booked(t6.Id));                                           // do zaključenja povraćaja stanje se ne menja
        await receipts.SettleReturnAsync(ret.Id, true, true);
        True(stock.Booked(t6.Id) > before, "storno nije vratio robu na stanje");
        Eq(ShipmentStatus.Created, original.Status); Eq(0m, original.Segments[0].LoadedQuantity);
        Eq(0, queue.OpenEntryFor(original.Id)!.Priority);
        Eq(0, store.Set<ErpPosting>().Count());                                    // povraćaj ne aktivira ERP interfejs
    }

    [SkippableFact(DisplayName = "poravnanje: gubitak skida sa sublot-a, dobitak pravi novi sublot")]
    public async Task Tok06()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var stock = sp.GetRequiredService<StockService>(); var plant = sp.GetRequiredService<SimulatedPlant>();
        var t1 = store.Set<Tank>().First(t => t.Name == "T1"); plant.TankVolumes[t1.Id] -= 350;
        Eq(-350m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
        stock.ReconcileLoss(store.Set<Sublot>().First(x => x.TankId == t1.Id).Id, 350, Id<Company>(sp, c => c.Types.HasFlag(CompanyType.Internal)), null, "test");
        Eq(0m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
        plant.TankVolumes[t1.Id] += 120; stock.ReconcileGain(t1.Id, 120, "test");
        Eq(0m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
        Eq(2, store.Set<StockAdjustment>().Count());
    }

    [SkippableFact(DisplayName = "transfer: Start/Stop knjiži razliku merenja, skida sa izvornog sublot-a i pravi novi u odredišnom")]
    public async Task Tok07()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var transfers = sp.GetRequiredService<TransferService>(); var stock = sp.GetRequiredService<StockService>(); var plant = sp.GetRequiredService<SimulatedPlant>();
        var t1 = store.Set<Tank>().First(t => t.Name == "T1"); var t3 = store.Set<Tank>().First(t => t.Name == "T3"); var t6 = store.Set<Tank>().First(t => t.Name == "T6");
        var sublot = store.Set<Sublot>().First(x => x.TankId == t1.Id);
        TankTransfer New(int destination, decimal qty) => new() { OwnerId = t1.OwnerId, MaterialId = t1.MaterialId, OrderedQuantity = qty, SourceTankId = t1.Id, SourceSublotId = sublot.Id, DestinationTankId = destination };
        Throws<TmsException>(() => transfers.Save(New(t6.Id, 1000)), "nije ispravan");                 // u rezervoar sa benzinom ne ide dizel
        Throws<TmsException>(() => transfers.Save(New(t3.Id, 5_000_000)), "nije ispravan");            // više nego što sublot ima
        var t = transfers.Save(New(t3.Id, 50_000));
        await transfers.StartAsync(t.Id, null);
        await ThrowsAsync(() => transfers.StopAsync(t.Id), "ne pokazuju");                              // ništa još nije prepumpano
        plant.TankVolumes[t1.Id] -= 50_000; plant.TankVolumes[t3.Id] += 49_980;                         // odredišni rezervoar meri 20 L manje
        await transfers.StopAsync(t.Id);
        Eq(TransferStatus.Completed, t.Status); Eq(49_980m, t.TransferredQuantity);                     // knjiži se po odredišnom rezervoaru
        Eq(1_200_000m - 49_980m, sublot.RemainingQuantity); Eq(49_980m, stock.Booked(t3.Id));
        var manual = transfers.Save(New(t3.Id, 10_000)); transfers.Manual(manual.Id, 9_990);
        True(manual.Manual && manual.Status == TransferStatus.Completed, "ručni unos nije zaključio transfer"); Eq(49_980m + 9_990m, stock.Booked(t3.Id));
    }

    [SkippableFact(DisplayName = "vagoni - istovar: bruto vaganje, zbirni segment, tara, obračun po vagi, reklamacija, ERP")]
    public async Task Tok08()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var rail = sp.GetRequiredService<RailService>(); var stock = sp.GetRequiredService<StockService>();
        var s = store.Set<Shipment>().First(x => x.Type == ShipmentType.RailReceipt);
        var control = s.Segments.Single(x => x.IsControl); Eq(180_000m, control.OrderedQuantity); Eq(3, s.Originals().Count());
        var arm = Id<Arm>(sp, a => a.Name == "FC-VP-1"); var t2 = store.Set<Tank>().First(t => t.Name == "T2"); var before = stock.Booked(t2.Id);
        s.InternalNumber = "PR-77";
        await ThrowsAsync(() => rail.StartUnloadingAsync(s.Id, control.Number, arm, null), "Bruto vaganje");           // vaganje prethodi istovaru
        await ThrowsAsync(() => rail.WeighAsync(s.Id, 1, WeighingKind.Tare, null, null, null), "Završno vaganje");     // tara tek posle istovara
        await ThrowsAsync(() => rail.WeighAsync(s.Id, 1, WeighingKind.Gross, 1, 9, null), "Pozicija");                 // kolosek 1 ima 5 mesta
        foreach (var seg in s.Originals().ToList()) await rail.WeighAsync(s.Id, seg.Number, WeighingKind.Gross, 1, seg.CompartmentNo, null);
        await ThrowsAsync(() => rail.StartUnloadingAsync(s.Id, 1, arm, null), "zbirnog");                              // zadaje se zbirni, ne pojedinačni segment
        await ThrowsAsync(() => rail.StartUnloadingAsync(s.Id, control.Number, Id<Arm>(sp, a => a.Name == "FC-VP-2"), null), "nije predviđena");
        await rail.StartUnloadingAsync(s.Id, control.Number, arm, null);
        Eq(198_000m, store.Set<MeterAuthorization>().Single(a => a.Open).PresetQuantity);                               // zbir + 10 %
        await Pump(sp, 600);
        Eq(ShipmentStatus.Loaded, s.Status); Eq(before, stock.Booked(t2.Id));                                           // merilo je kontrolno: zalihe se još ne menjaju
        await ThrowsAsync(() => rail.FinalizeAsync(s.Id), "bruto i taru");
        foreach (var seg in s.Originals().ToList()) await rail.WeighAsync(s.Id, seg.Number, WeighingKind.Tare, null, null, null);
        await rail.FinalMeasurementAsync(s.Id);
        rail.SetClaim(s.Id, 2, ClaimKind.Supplier, 49_800, 59_640, "manjak utvrđen vaganjem");
        var summary = rail.Summary(s.Id);
        True(summary.AllWeighed && summary.WeighedNetTotalKg is > 149_000 and < 151_000, $"neto po vagi: {summary.WeighedNetTotalKg}");
        Eq(50_100m + 49_800m + 50_100m, summary.PostMassTotalKg); Eq(60_000m + 59_640m + 60_000m, summary.PostVolumeTotalL15);      // deklarisano, osim vagona sa reklamacijom
        await rail.FinalizeAsync(s.Id);
        Eq(ShipmentStatus.Processed, s.Status);
        Eq(3, store.Set<Sublot>().Count(x => x.TankId == t2.Id && x.Origin!.StartsWith("Prijem VP")));                 // svaki vagon je zaseban zapis na skladištu
        Eq(before + summary.WeighedVolumeTotalL15!.Value, stock.Booked(t2.Id));                                         // na stanje ide količina po vagi
        await ThrowsAsync(() => sp.GetRequiredService<ShipmentService>().SetStatusAsync(s.Id, ShipmentStatus.Loaded), "nije dozvoljena");     // proknjižen nalog se ne vraća ručno
        var posting = store.Set<ErpPosting>().Single(); Eq("RailGoodsReceipt", posting.Kind); True(!posting.Payload.Contains("manjak"), "komentar reklamacije ne sme u ERP");
    }

    [SkippableFact(DisplayName = "vagoni - utovar: tara, pozicija, utovar vagon po vagon, bruto, knjiženje po vagi")]
    public async Task Tok09()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var rail = sp.GetRequiredService<RailService>(); var stock = sp.GetRequiredService<StockService>();
        var s = store.Set<Shipment>().First(x => x.Type == ShipmentType.RailLoading);
        var arm = Id<Arm>(sp, a => a.Name == "FKIC-VP-B"); var t6 = store.Set<Tank>().First(t => t.Name == "T6"); var before = stock.Booked(t6.Id);
        True(!s.Segments.Any(x => x.IsControl), "kod utovara se vagoni toče pojedinačno");
        await ThrowsAsync(() => rail.StartLoadingAsync(s.Id, 1, arm), "taru");
        await rail.WeighAsync(s.Id, 1, WeighingKind.Tare, 1, 1, null); await rail.WeighAsync(s.Id, 2, WeighingKind.Tare, 2, 1, null);
        await ThrowsAsync(() => rail.StartLoadingAsync(s.Id, 1, Id<Arm>(sp, a => a.Name == "FKIC-VP-D")), "ne može da toči");
        await rail.StartLoadingAsync(s.Id, 1, arm);
        await ThrowsAsync(() => rail.StartLoadingAsync(s.Id, 2, arm), "jedan po jedan");
        await Pump(sp, 300); Eq(ShipmentStatus.PartiallyLoaded, s.Status);
        await rail.StartLoadingAsync(s.Id, 2, arm); await Pump(sp, 300);
        Eq(ShipmentStatus.Loaded, s.Status); Eq(before, stock.Booked(t6.Id));
        foreach (var n in new[] { 1, 2 }) await rail.WeighAsync(s.Id, n, WeighingKind.Gross, null, null, null);
        await rail.FinalizeAsync(s.Id);
        var net = s.Originals().Sum(x => x.BookedMassKg!.Value); var volume = s.Originals().Sum(x => x.BookedVolumeL15!.Value);
        True(net is > 89_000 and < 90_000, $"neto masa po vagi: {net}");                                                  // 120.000 L benzina gustine 745
        Eq(before - volume, stock.Booked(t6.Id));
        Eq(OrderStatus.Loaded, store.Set<Order>().First(o => o.ExternalId == "SO-9101").Status); Eq("RailGoodsIssue", store.Set<ErpPosting>().Single().Kind);
        Eq(1, store.Set<Document>().Count(d => d.ShipmentId == s.Id && d.Type == DocumentType.RailReport));
    }

    [SkippableFact(DisplayName = "prijem aditiva: automatska dodela rezervoara, provera kapaciteta, primljeno po merama rezervoara")]
    public async Task Tok10()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var svc = sp.GetRequiredService<AdditiveReceiptService>(); var stock = sp.GetRequiredService<StockService>(); var plant = sp.GetRequiredService<SimulatedPlant>();
        var additive = store.Set<Material>().First(m => m.Code == "M-ADD"); var diesel = store.Set<Material>().First(m => m.Code == "M-ED");
        await ThrowsAsync(() => svc.CreateAsync(new AdditiveReceipt { MaterialId = diesel.Id, DeclaredVolumeL = 1000 }), "nije aditiv");
        await ThrowsAsync(() => svc.CreateAsync(new AdditiveReceipt { MaterialId = additive.Id, DeclaredVolumeL = 25_000 }), "Smanjite");      // rezervoar ima 20.000 L
        var r = await svc.CreateAsync(new AdditiveReceipt { MaterialId = additive.Id, DeclaredVolumeL = 1000, DeclaredMassKg = 900 });
        var tank = store.Get<Tank>(r.TankId); True(tank.Name != "ADD1", "bira se rezervoar sa najviše slobodnog mesta");       // ADD1 već ima 5.000 L
        await svc.StartAsync(r.Id);
        await ThrowsAsync(() => svc.StopAsync(r.Id), "ne pokazuju");
        plant.TankVolumes[tank.Id] = plant.TankVolumes.GetValueOrDefault(tank.Id) + 996;
        await svc.StopAsync(r.Id);
        Eq(996m, r.ReceivedVolumeL); Eq(996m, stock.Booked(tank.Id)); Eq(0, store.Set<ErpPosting>().Count());                 // knjiženje aditiva u ERP je ručno
        True(store.Get<Document>(r.DocumentId!.Value).Html.Contains("900"), "izveštaj nema deklarisanu masu");
    }

    [SkippableFact(DisplayName = "ERP: nevažeći nalog se poništava i uklanja iz reda; nepoznati podaci se odbijaju")]
    public async Task Tok11()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var erp = sp.GetRequiredService<ErpInboundService>(); var queue = sp.GetRequiredService<QueueService>();
        var item = new ErpLoadingItem("SO-7777", "2002", null, "Niš", "ED", 7000, 1, false);
        var created = await erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90001", false, "3002", "NI 456-BB", "Jovan Ilić", null, new() { item }));
        Eq(ShipmentStatus.Created, created.Status);
        await queue.EnqueueAsync(created.Id, false);
        await erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90001", true, null, null, null, null, null));
        Eq(ShipmentStatus.Cancelled, created.Status); True(queue.OpenEntryFor(created.Id) is null, "poništen nalog je ostao u redu");
        await ThrowsAsync(() => erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90002", false, "9999", "XX", null, null, new() { item })), "nije prihvaćen");
    }

    [SkippableFact(DisplayName = "korisnici: prvi administrator, prijava, kratka lozinka, poslednji administrator")]
    public Task Tok12()
    {
        using var sp = Build(); var users = sp.GetRequiredService<UserService>(); var store = sp.GetRequiredService<ITmsStore>();
        var generated = users.EnsureInitialSetup(null);
        True(generated is { Length: >= 12 }, "početna lozinka nije generisana"); True(users.EnsureInitialSetup(null) is null, "drugi poziv ne sme da pravi novog korisnika");
        var admin = users.Authenticate("ADMIN", generated);
        Eq(Permissions.All.Count, admin.Permissions.Count);
        Throws<TmsException>(() => users.Authenticate("admin", "pogresna"), "nisu ispravni");
        var viewer = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0);
        Throws<TmsException>(() => users.Save(0, new UserInput("pera", "Pera", "Perić", viewer.Id, true, "kratka")), "najmanje");
        var pera = users.Save(0, new UserInput("pera", "Pera", "Perić", viewer.Id, true, "DovoljnoDuga-1"));
        Eq(0, pera.Permissions.Count);
        Throws<TmsException>(() => users.Save(0, new UserInput("PERA", "P", "P", viewer.Id, true, "DovoljnoDuga-2")), "već postoji");
        Throws<TmsException>(() => users.Save(admin.Id, new UserInput("admin", "A", "B", viewer.Id, true, null)), "poslednji");
        Throws<TmsException>(() => users.Save(admin.Id, new UserInput("admin", "A", "B", admin.RoleId, false, null)), "poslednji");
        users.Save(pera.Id, new UserInput("pera", "Pera", "Perić", viewer.Id, false, null));
        Throws<TmsException>(() => users.Authenticate("pera", "DovoljnoDuga-1"), "nisu ispravni");      // neaktivan korisnik ne može da se prijavi
        Throws<TmsException>(() => users.SaveRole(new Role { Name = "X", Permissions = { "nepostojece.pravo" } }), "Nepoznata prava");
        return Task.CompletedTask;
    }

    [SkippableFact(DisplayName = "produkcioni režim: port bez adaptera vraća jasnu grešku")]
    public async Task Tok13()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation", ["Integration:Erp"] = "Production" }).Build();
        using var sp = new ServiceCollection().AddLogging().AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
        True(sp.GetRequiredService<IErpGateway>() is Tms.Infrastructure.Production.SapErpGateway, "ERP port nije u produkcionom režimu");
        True(sp.GetRequiredService<IPresetController>() is SimulatedPresetController, "ostali portovi ostaju u simulaciji");
        var store = sp.GetRequiredService<ITmsStore>();
        var posting = await sp.GetRequiredService<ErpOutbox>().PostAsync("GoodsIssue", store.Add(new Shipment { Number = "X" }), new { });
        Eq(0, await sp.GetRequiredService<ErpOutbox>().SendPendingAsync());
        Eq(ErpPostingStatus.Failed, posting.Status); True(posting.Error!.Contains("nije implementiran"), posting.Error);
        True(posting.NextAttemptUtc > DateTime.UtcNow.AddSeconds(5), "neuspelo slanje mora dobiti odloženi sledeći pokušaj");
        Eq(0, await sp.GetRequiredService<ErpOutbox>().SendPendingAsync());                // pre isteka razmaka se ne pokušava ponovo
        Eq(1, posting.Attempts);
    }


    [SkippableFact(DisplayName = "izmena zapisa: zamena naloga, komora i prava se čuva u celosti i vidi iz druge operacije")]
    public async Task Tok14()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var master = sp.GetRequiredService<MasterDataService>();
        var shipments = sp.GetRequiredService<ShipmentService>(); var users = sp.GetRequiredService<UserService>();
        var unit = store.Set<TransportUnit>().First(u => u.RegistrationNumber == "NI 456-BB");
        master.Save(new TransportUnit { Id = unit.Id, Name = unit.Name, CarrierId = unit.CarrierId, RegistrationNumber = unit.RegistrationNumber, Kind = unit.Kind, TareKg = unit.TareKg, GrossKg = unit.GrossKg,
            BottomLoading = true, TagSerial = unit.TagSerial, AdrValidUntil = unit.AdrValidUntil, Compartments = { new Compartment { Number = 1, CapacityL = 12000 }, new Compartment { Number = 2, CapacityL = 11000 } } });
        var s = store.Set<Shipment>().First(x => x.ExternalId == "SAP-70002"); var order = store.Set<Order>().First(o => o.ExternalId == "SO-9005");
        shipments.Update(new Shipment { Id = s.Id, CarrierId = s.CarrierId, VehicleId = s.VehicleId, DriverId = s.DriverId, Note = "izmenjen", Segments = { new Segment { CompartmentNo = 1, OrderId = order.Id, OrderedQuantity = 9000 } } });
        users.EnsureInitialSetup("PocetnaLozinka-1");
        var viewer = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0);
        users.SaveRole(new Role { Id = viewer.Id, Name = viewer.Name, Permissions = { Permissions.Devices } });
        await store.SaveChangesAsync();

        using var scope = sp.CreateScope(); var fresh = scope.ServiceProvider.GetRequiredService<ITmsStore>();      // nad bazom: nova veza i novo čitanje
        var unit2 = fresh.Find<TransportUnit>(unit.Id)!; Eq(2, unit2.Compartments.Count); Eq(12000m, unit2.Compartments[0].CapacityL);
        var s2 = fresh.Find<Shipment>(s.Id)!; Eq(1, s2.Segments.Count); Eq(9000m, s2.Segments[0].OrderedQuantity); Eq("izmenjen", s2.Note); Eq("SAP-70002", s2.ExternalId);
        Eq(1, fresh.Find<Role>(viewer.Id)!.Permissions.Count);
    }
}

public class MemoryWorkflowTests : WorkflowTests
{
    protected override ServiceProvider Build() => Create(new());
}

/// <summary>Isti tokovi nad pravim PostgreSQL-om. Svaki test dobija svoju bazu, napravljenu iz jednom migriranog šablona.</summary>
public class PostgresWorkflowTests : WorkflowTests, IDisposable
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("TMS_TEST_POSTGRES");
    private static readonly Lazy<string> Template = new(CreateTemplate);
    private readonly List<string> _databases = new();

    private static void Execute(string sql)
    {
        using var connection = new Npgsql.NpgsqlConnection($"{Server};Database=postgres;Pooling=false");
        connection.Open();
        using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }
    private static string CreateTemplate()
    {
        const string name = "tms_test_template";
        Execute($"DROP DATABASE IF EXISTS {name} WITH (FORCE)"); Execute($"CREATE DATABASE {name}");
        var options = new DbContextOptionsBuilder<TmsDbContext>().UseNpgsql($"{Server};Database={name};Pooling=false").UseSnakeCaseNamingConvention().Options;
        using var db = new TmsDbContext(options);
        db.Database.Migrate();
        return name;
    }
    protected override ServiceProvider Build()
    {
        Skip.If(string.IsNullOrWhiteSpace(Server), "Promenljiva TMS_TEST_POSTGRES nije zadata; testovi nad bazom se preskaču.");
        var name = $"tms_test_{Guid.NewGuid():N}";
        Execute($"CREATE DATABASE {name} TEMPLATE {Template.Value}");
        _databases.Add(name);
        return Create(new() { ["Persistence:Provider"] = "Postgres", ["ConnectionStrings:Tms"] = $"{Server};Database={name};Pooling=false" });
    }
    public void Dispose() { foreach (var name in _databases) Execute($"DROP DATABASE IF EXISTS {name} WITH (FORCE)"); }

    [SkippableFact(DisplayName = "transakcija: poništena operacija ne ostavlja trag u bazi, potvrđena ostaje")]
    public async Task Transakcija()
    {
        using var sp = Build();
        int tankId; decimal capacity;
        using (var scope = sp.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); var master = scope.ServiceProvider.GetRequiredService<MasterDataService>();
            await store.BeginAsync();
            master.Save(new Company { Name = "Privremena d.o.o.", Types = CompanyType.Customer });
            var tank = store.Set<Tank>().OrderBy(t => t.Id).First(); tankId = tank.Id; capacity = tank.CapacityL; tank.CapacityL = 1;
            True(store.Set<Company>().Any(c => c.Name == "Privremena d.o.o."), "unutar operacije se dodati zapis mora videti");
            await store.RollbackAsync();
        }
        using (var scope = sp.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); var master = scope.ServiceProvider.GetRequiredService<MasterDataService>();
            True(!store.Set<Company>().Any(c => c.Name == "Privremena d.o.o."), "poništena kompanija je ostala u bazi");
            Eq(capacity, store.Find<Tank>(tankId)!.CapacityL); True(!store.Set<LogEntry>().Any(l => l.Message.Contains("Privremena")), "poništen zapis dnevnika je ostao");
            await store.BeginAsync(); master.Save(new Company { Name = "Trajna d.o.o.", Types = CompanyType.Customer }); await store.CommitAsync();
        }
        using var check = sp.CreateScope();
        True(check.ServiceProvider.GetRequiredService<ITmsStore>().Set<Company>().Any(c => c.Name == "Trajna d.o.o."), "potvrđena kompanija nije sačuvana");
    }
}
