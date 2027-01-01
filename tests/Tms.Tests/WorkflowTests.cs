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
    /// <summary>Pravi servise sa podacima izmišljenog terminala nad skladištem koje bira izvedena klasa.</summary>
    protected abstract ServiceProvider Build();

    protected static ServiceProvider Create(Dictionary<string, string?> settings)
    {
        settings["Integration:Mode"] = "Simulation";
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
        sp.GetRequiredService<IStoreBootstrap>().InitializeAsync().GetAwaiter().GetResult();
        // Početni podaci u jednoj transakciji, kao pri pokretanju servisa (nad bazom je tako i višestruko brže).
        var store = sp.GetRequiredService<ITmsStore>();
        store.BeginAsync().GetAwaiter().GetResult();
        SeedData.Run(sp); SimulationBootstrap.Sync(sp, false);
        store.CommitAsync().GetAwaiter().GetResult();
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
        var item = new ErpLoadingItem("SO-7777", "2002", null, "Glavna ulica 12", "ED", 7000, 1, false);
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

        // Merenje nivoa bez adaptera: periodično snimanje ne sme da obori takt (koji šalje i poruke u ERP), a greška se u dnevnik upisuje jednom.
        var gauging = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation", ["Integration:TankGauging"] = "Production" }).Build();
        using var sp2 = new ServiceCollection().AddLogging().AddTmsApplication().AddTmsInfrastructure(gauging).BuildServiceProvider();
        var store2 = sp2.GetRequiredService<ITmsStore>(); store2.Add(new Tank { Name = "T1", CapacityL = 1000 });
        var history = sp2.GetRequiredService<TankHistoryService>(); var clock = sp2.GetRequiredService<TankHistoryClock>();
        await history.TickAsync(); clock.NextSnapshotUtc = DateTime.UtcNow.AddSeconds(-1); await history.TickAsync();
        Eq(0, store2.Set<TankSnapshot>().Count()); Eq(1, store2.Set<LogEntry>().Count(l => l.Message.Contains("se ne snimaju")), "zapisa o grešci merenja");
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

    private static string Num(decimal value) => value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);

    [SkippableFact(DisplayName = "istorija izmena: ko, kada, koji zapis i koja polja; tajne vrednosti se ne upisuju")]
    public async Task Tok15()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var master = sp.GetRequiredService<MasterDataService>(); var audit = sp.GetRequiredService<Audit>();
        var op = sp.GetRequiredService<IOperatorContext>(); op.Name = "Petar Petrović"; op.UserId = 7;
        List<AuditEntry> Of<TE>(int id) where TE : Entity => audit.Query(typeof(TE).Name, id, null, null, null, 100, true);       // najnovije prvo

        // Dodavanje: sva popunjena polja kao nove vrednosti.
        var company = master.Save(new Company { Name = "Nova d.o.o.", Types = CompanyType.Customer, Priority = 2 });
        var created = Of<Company>(company.Id).Single();
        Eq(AuditAction.Created, created.Action); Eq("Petar Petrović", created.Operator); Eq((int?)7, created.UserId); Eq("Nova d.o.o.", created.Label);
        True(created.Changes.Any(c => c.Field == "name" && c.Old is null && c.New == "Nova d.o.o."), "dodavanje nije zabeležilo naziv");
        True(created.Changes.Any(c => c.Field == "priority" && c.New == "2"), "dodavanje nije zabeležilo prioritet");

        // Izmena recepture: samo promenjena polja, sa starom i novom vrednošću.
        var product = store.Set<Product>().ToList().First(p => p.Components.Any(c => c.IsAdditive));
        var edit = Audit.Copy(product); var index = edit.Components.FindIndex(c => c.IsAdditive); var oldDosage = edit.Components[index].DosageMlPerM3; var oldDensity = edit.Density15;
        edit.Components[index].DosageMlPerM3 = oldDosage + 50; edit.Density15 = oldDensity + 1;
        master.Save(edit);
        var updated = Of<Product>(product.Id).First();
        Eq(AuditAction.Updated, updated.Action); Eq(2, updated.Changes.Count, "broj promenjenih polja");
        var dosage = updated.Changes.Single(c => c.Field == $"components[{index + 1}].dosageMlPerM3"); Eq(Num(oldDosage), dosage.Old); Eq(Num(oldDosage + 50), dosage.New);
        var density = updated.Changes.Single(c => c.Field == "density15"); Eq(Num(oldDensity), density.Old); Eq(Num(oldDensity + 1), density.New);
        var count = Of<Product>(product.Id).Count;
        master.Save(Audit.Copy(store.Get<Product>(product.Id)));                                           // čuvanje bez promene ne ostavlja zapis
        Eq(count, Of<Product>(product.Id).Count, "zapisa posle čuvanja bez promene");
        var shorter = Audit.Copy(store.Get<Product>(product.Id)); shorter.Components.RemoveAt(index); master.Save(shorter);
        var removed = Of<Product>(product.Id).First().Changes.Single();                                    // kada se promeni broj stavki, beleži se cela lista
        Eq("components", removed.Field); True(removed.Old!.Contains("dosageMlPerM3=" + Num(oldDosage + 50)) && !removed.New!.Contains("dosageMlPerM3="), "lista komponenti pre i posle nije zabeležena");

        // Izmena kroz radnju (blokada vozila).
        var unit = store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1002");
        master.SetBlocked(unit.Id, true, "istekao ADR");
        var blocked = Of<TransportUnit>(unit.Id).First();
        True(blocked.Changes.Any(c => c.Field == "blocked" && c.Old == "ne" && c.New == "da") && blocked.Changes.Any(c => c.Field == "blockReason" && c.New == "istekao ADR"), "blokada nije zabeležena");

        // PIN vozača i lozinka: beleži se da su promenjeni, ne i vrednost.
        var driver = Audit.Copy(store.Set<Person>().ToList().First(x => x.FullName == "Marko Petrović")); master.Save(driver, "987654");
        var pin = Of<Person>(driver.Id).First().Changes.Single(); Eq("pinHash", pin.Field); Eq("(skriveno)", pin.Old); Eq("(skriveno)", pin.New);
        var users = sp.GetRequiredService<UserService>(); users.EnsureInitialSetup("PocetnaLozinka-1");
        var role = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0);
        var user = users.Save(0, new UserInput("mika", "Mika", "Mikić", role.Id, true, "DugackaLozinka-1")); await store.SaveChangesAsync();
        users.Save(user.Id, new UserInput("mika", "Mika", "Mikić", role.Id, true, "NovaLozinka-12345", store.Get<User>(user.Id).Version));
        var password = Of<User>(user.Id).First().Changes.Single(); Eq("passwordHash", password.Field); Eq("(skriveno)", password.New);
        var everything = audit.Query(null, null, null, null, null, 1000, true);
        True(!everything.SelectMany(a => a.Changes).Any(c => (c.Old + "|" + c.New).Contains("pbkdf2") || (c.Old + "|" + c.New).Contains("987654")), "u istoriji je ostala tajna vrednost");

        // Brisanje čuva ono što je obrisano.
        master.Delete<Company>(company.Id);
        var deleted = Of<Company>(company.Id).First(); Eq(AuditAction.Deleted, deleted.Action);
        True(deleted.Changes.Any(c => c.Field == "name" && c.Old == "Nova d.o.o." && c.New is null), "brisanje nije zabeležilo stare vrednosti");

        // Filteri: po korisniku i vremenu; izmene korisnika i uloga vidi samo ko sme da upravlja korisnicima.
        var mine = audit.Query(null, null, 7, null, null, 1000, true);
        True(mine.Count >= 8 && mine.All(a => a.Operator == "Petar Petrović"), "filter po korisniku");
        Eq(0, audit.Query(null, null, null, DateTime.UtcNow.AddHours(1), null, 1000, true).Count, "filter po vremenu");
        True(everything.Any(a => a.EntityType == nameof(User)) && !audit.Query(null, null, null, null, null, 1000, false).Any(a => a.EntityType is nameof(User) or nameof(Role)), "izmene korisnika su vidljive bez prava");

        await store.SaveChangesAsync();
        using var scope = sp.CreateScope();                                                                 // nad bazom: nova veza i novo čitanje
        var stored = scope.ServiceProvider.GetRequiredService<ITmsStore>().Set<AuditEntry>().Where(a => a.EntityType == nameof(Product) && a.EntityId == product.Id).OrderBy(a => a.Id).ToList();
        Eq(count + 1, stored.Count); Eq(2, stored[^2].Changes.Count); Eq("components", stored[^1].Changes.Single().Field);
    }

    [SkippableFact(DisplayName = "istovremena izmena: izmena zastarele verzije se odbija dok se zapis ponovo ne učita")]
    public async Task Tok16()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var master = sp.GetRequiredService<MasterDataService>(); var queue = sp.GetRequiredService<QueueService>();
        // Dva radna mesta učitaju isti rezervoar.
        var tank = store.Set<Tank>().First(t => t.Name == "T3"); var version = tank.Version;
        True(version >= 1, "zapis nema verziju");
        var a = Audit.Copy(tank); var b = Audit.Copy(tank);
        a.CapacityL += 1000; Eq(version + 1, master.Save(a).Version, "verzija posle prve izmene");
        b.Name = "T3-b"; Throws<TmsException>(() => master.Save(b), "u međuvremenu izmenjen");
        Eq(a.CapacityL, store.Get<Tank>(tank.Id).CapacityL); Eq("T3", store.Get<Tank>(tank.Id).Name);       // prva izmena je ostala, druga nije ništa pregazila
        var again = Audit.Copy(store.Get<Tank>(tank.Id)); again.Name = "T3-b"; Eq(version + 2, master.Save(again).Version, "verzija posle ponovnog učitavanja");
        master.Save(Audit.Copy(store.Get<Tank>(tank.Id))); await store.SaveChangesAsync();
        Eq(version + 2, store.Get<Tank>(tank.Id).Version, "čuvanje bez promene je promenilo verziju");
        var inner = Audit.Copy(store.Get<Tank>(tank.Id)); inner.Version = 0; inner.CapacityL += 1; master.Save(inner);   // unutrašnji poziv bez verzije se ne proverava
        Throws<TmsException>(() => Concurrency.Require(0), "Nedostaje verzija");                              // ali izmena preko API-ja mora da je nosi

        // Izmena kroz radnju takođe menja verziju: forma otvorena pre blokade ne sme da je poništi.
        var unit = store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1002"); var form = Audit.Copy(unit);
        master.SetBlocked(unit.Id, true, "istekao ADR"); await store.SaveChangesAsync();
        form.Name = "izmena iz stare forme"; Throws<TmsException>(() => master.Save(form), "u međuvremenu izmenjen");
        True(store.Get<TransportUnit>(unit.Id).Blocked, "stara forma je poništila blokadu");
        // Izmena ugnežđene liste (komore) je izmena zapisa; čuvanje istog sadržaja nije.
        var before = store.Get<TransportUnit>(unit.Id).Version;
        store.Get<TransportUnit>(unit.Id).Compartments[0].CapacityL += 500; await store.SaveChangesAsync();
        Eq(before + 1, store.Get<TransportUnit>(unit.Id).Version, "izmena komore nije promenila verziju");
        master.Save(Audit.Copy(store.Get<TransportUnit>(unit.Id))); await store.SaveChangesAsync();
        Eq(before + 1, store.Get<TransportUnit>(unit.Id).Version, "čuvanje istih komora je promenilo verziju");

        // Polje koje sistem sam održava (brojač reda) ne obara izmenu podešavanja koju dispečer upravo unosi.
        var settings = Audit.Copy(queue.Settings());
        var shipmentId = queue.CheckIn("TAG-1001").Single().ShipmentId; await queue.ConfirmAsync(shipmentId, "1234"); await store.SaveChangesAsync();
        True(queue.Settings().LastQueueNumber > settings.LastQueueNumber, "brojač reda se nije pomerio");
        settings.CallTimeoutMinutes = 20; Eq(20, queue.SaveSettings(settings).CallTimeoutMinutes); await store.SaveChangesAsync();
        Throws<TmsException>(() => queue.SaveSettings(settings), "u međuvremenu izmenjen");                  // ista forma drugi put: sada je zastarela

        // Nalog, uloga i korisnik idu kroz istu proveru.
        var shipments = sp.GetRequiredService<ShipmentService>(); var users = sp.GetRequiredService<UserService>(); users.EnsureInitialSetup("PocetnaLozinka-1");
        var s = store.Set<Shipment>().First(x => x.ExternalId == "SAP-70002"); var order = store.Set<Order>().First(o => o.ExternalId == "SO-9005");
        Shipment Edit(string note) => new() { Id = s.Id, Version = s.Version, CarrierId = s.CarrierId, VehicleId = s.VehicleId, DriverId = s.DriverId, Note = note, Segments = { new Segment { CompartmentNo = 1, OrderId = order.Id, OrderedQuantity = 9000 } } };
        var first = Edit("prva izmena"); var second = Edit("druga izmena");
        shipments.Update(first); await store.SaveChangesAsync();
        Throws<TmsException>(() => shipments.Update(second), "u međuvremenu izmenjen"); Eq("prva izmena", store.Get<Shipment>(s.Id).Note);
        var viewer = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0); var roleVersion = viewer.Version;
        users.SaveRole(new Role { Id = viewer.Id, Version = roleVersion, Name = viewer.Name, Permissions = { Permissions.Devices } }); await store.SaveChangesAsync();
        Throws<TmsException>(() => users.SaveRole(new Role { Id = viewer.Id, Version = roleVersion, Name = viewer.Name, Permissions = { Permissions.Erp } }), "u međuvremenu izmenjen");
        var user = users.Save(0, new UserInput("mika", "Mika", "Mikić", viewer.Id, true, "DugackaLozinka-1")); await store.SaveChangesAsync();
        var userVersion = store.Get<User>(user.Id).Version;
        users.Save(user.Id, new UserInput("mika", "Milan", "Mikić", viewer.Id, true, null, userVersion)); await store.SaveChangesAsync();
        Throws<TmsException>(() => users.Save(user.Id, new UserInput("mika", "Miki", "Mikić", viewer.Id, true, null, userVersion)), "u međuvremenu izmenjen");
        users.Authenticate("mika", "DugackaLozinka-1"); await store.SaveChangesAsync();                       // prijava (vreme poslednje prijave) ne menja verziju
        Eq(userVersion + 1, store.Get<User>(user.Id).Version, "prijava je promenila verziju korisnika");
    }

    [SkippableFact(DisplayName = "merenja rezervoara kroz vreme: periodično, uz operaciju i ručno; stanje na zadati trenutak; rok čuvanja")]
    public async Task Tok17()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var history = sp.GetRequiredService<TankHistoryService>(); var stock = sp.GetRequiredService<StockService>();
        var clock = sp.GetRequiredService<TankHistoryClock>(); var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TmsOptions>>().Value;
        sp.GetRequiredService<IOperatorContext>().Name = "Petar Petrović";
        var tanks = store.Set<Tank>().Count(); var start = DateTime.UtcNow.AddSeconds(-1);
        Eq(new DateTime(2026, 12, 18, 10, 15, 0, DateTimeKind.Utc), TankHistoryService.NextBoundary(new DateTime(2026, 12, 18, 10, 7, 3, DateTimeKind.Utc), 15));
        Eq(new DateTime(2026, 12, 18, 10, 30, 0, DateTimeKind.Utc), TankHistoryService.NextBoundary(new DateTime(2026, 12, 18, 10, 15, 0, DateTimeKind.Utc), 15));

        // Periodično: prvi takt snima sve rezervoare odmah, sledeći tek kada dođe vreme.
        await history.TickAsync(); await history.TickAsync();
        Eq(tanks, store.Set<TankSnapshot>().Count(), "posle prvog takta");
        True(clock.NextSnapshotUtc > DateTime.UtcNow && clock.NextSnapshotUtc <= DateTime.UtcNow.AddMinutes(options.TankSnapshotIntervalMinutes), "sledeće snimanje nije na okruglom vremenu u okviru razmaka");
        clock.NextSnapshotUtc = DateTime.UtcNow.AddSeconds(-1); await history.TickAsync();
        Eq(2 * tanks, store.Set<TankSnapshot>().Count(s => s.Source == TankSnapshotSource.Periodic), "posle isteka razmaka");
        var t1 = store.Set<Tank>().First(t => t.Name == "T1"); var t3 = store.Set<Tank>().First(t => t.Name == "T3");
        var periodic = history.Query(t1.Id, null, null, TankSnapshotSource.Periodic, 10).First();
        Eq(stock.Booked(t1.Id), periodic.BookedL, "knjiženo stanje u merenju"); True(periodic.VolumeL > 0 && periodic.Operator is null, "periodično merenje nema zapreminu ili nosi operatera");

        // Uz operaciju: transfer beleži početne i završne mere oba rezervoara.
        var transfers = sp.GetRequiredService<TransferService>(); var plant = sp.GetRequiredService<SimulatedPlant>(); var sublot = store.Set<Sublot>().First(x => x.TankId == t1.Id);
        var t = transfers.Save(new TankTransfer { OwnerId = t1.OwnerId, MaterialId = t1.MaterialId, OrderedQuantity = 50_000, SourceTankId = t1.Id, SourceSublotId = sublot.Id, DestinationTankId = t3.Id });
        await transfers.StartAsync(t.Id, null);
        plant.TankVolumes[t1.Id] -= 50_000; plant.TankVolumes[t3.Id] += 50_000;
        await transfers.StopAsync(t.Id);
        var operation = history.Query(t3.Id, null, null, TankSnapshotSource.Operation, 10);
        Eq(2, operation.Count, "merenja odredišnog rezervoara uz transfer"); True(operation.All(x => x.Note!.Contains(t.Number) && x.Operator == "Petar Petrović"), "merenje uz operaciju nema povod ili operatera");
        Eq(50_000m, operation[0].VolumeL - operation[1].VolumeL, "razlika završnog i početnog merenja");

        // Ručno snimanje i stanje na zadati trenutak.
        var manual = await history.RecordAsync(t3.Id, TankSnapshotSource.Manual, " kraj smene "); Eq("kraj smene", manual.Note); Eq(TankSnapshotSource.Manual, manual.Source);
        Eq(tanks, (await history.RecordAllAsync(TankSnapshotSource.Manual, "presek")).Count);
        var now = history.At(DateTime.UtcNow.AddSeconds(1));
        Eq(tanks, now.Count); True(now.All(r => r.Snapshot is { Note: "presek" }), "stanje na trenutak ne vraća poslednje merenje svakog rezervoara");
        True(history.At(start.AddHours(-1)).All(r => r.Snapshot is null), "za trenutak pre prvog merenja ne sme biti stanja");
        Eq(0, history.Query(t3.Id, DateTime.UtcNow.AddHours(1), null, null, 10).Count); True(history.Query(t3.Id, start, DateTime.UtcNow.AddSeconds(1), null, 100).Count >= 5, "upit po periodu");

        // Rok čuvanja: brišu se samo stara periodična merenja; merenja uz operacije i ručna ostaju.
        var old = DateTime.UtcNow.AddDays(-40);
        store.Add(new TankSnapshot { TankId = t1.Id, AtUtc = old, Source = TankSnapshotSource.Periodic, VolumeL = 1 }); store.Add(new TankSnapshot { TankId = t1.Id, AtUtc = old, Source = TankSnapshotSource.Operation, VolumeL = 2, Note = "staro" });
        var total = store.Set<TankSnapshot>().Count();
        options.TankSnapshotRetentionDays = 30; clock.NextCleanupUtc = null; await history.TickAsync();
        Eq(total - 1, store.Set<TankSnapshot>().Count(), "posle čišćenja"); True(store.Set<TankSnapshot>().Any(x => x.Note == "staro"), "obrisano je merenje uz operaciju");
        True(store.Set<LogEntry>().ToList().Any(l => l.Message.Contains("Obrisano 1 periodičnih merenja")), "čišćenje nije upisano u dnevnik");
    }

    [SkippableFact(DisplayName = "PIN vozača: čuva se samo heš, API ga ne vraća i ne prima; može se zameniti ili ukloniti")]
    public async Task Tok18()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var master = sp.GetRequiredService<MasterDataService>(); var queue = sp.GetRequiredService<QueueService>();
        var marko = store.Set<Person>().ToList().First(p => p.FullName == "Marko Petrović");
        True(marko.HasPin && marko.PinHash!.StartsWith("pbkdf2$") && PasswordHasher.Verify("1234", marko.PinHash), "PIN nije sačuvan kao heš");

        // Ono što API šalje i prima: bez heša PIN-a i heša lozinke, samo podatak da PIN postoji.
        var api = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(), ApiJson.HideSecrets) };
        var json = System.Text.Json.JsonSerializer.Serialize(marko, api);
        True(json.Contains("\"hasPin\":true") && !json.Contains("pbkdf2") && !json.Contains("pinHash", StringComparison.OrdinalIgnoreCase), "odgovor API-ja: " + json);
        True(System.Text.Json.JsonSerializer.Deserialize<Person>("{\"firstName\":\"X\",\"pinHash\":\"podmetnut\"}", api)!.PinHash is null, "API je primio heš PIN-a");
        True(!System.Text.Json.JsonSerializer.Serialize(new User { Username = "u", PasswordHash = "pbkdf2$tajna" }, api).Contains("pbkdf2"), "API vraća heš lozinke");

        // Čekaonica: pogrešan ili izostavljen PIN ne prolazi.
        var kiosk = queue.CheckIn("TAG-1001").Single(); True(kiosk.PinRequired, "čekaonica ne traži PIN"); var shipmentId = kiosk.ShipmentId;
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), "PIN nije ispravan"); await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, null), "PIN nije ispravan");

        // Izmena osobe bez novog PIN-a zadržava postojeći, i kada prosleđeni zapis nema heš ili nosi podmetnut.
        var edit = Audit.Copy(marko); edit.PinHash = null; edit.LastName = "Petrović ml.";
        True(PasswordHasher.Verify("1234", master.Save(edit).PinHash!), "izmena osobe je obrisala PIN");
        var forged = Audit.Copy(store.Get<Person>(marko.Id)); forged.PinHash = PasswordHasher.Hash("0000"); master.Save(forged);
        True(PasswordHasher.Verify("1234", store.Get<Person>(marko.Id).PinHash!) && !PasswordHasher.Verify("0000", store.Get<Person>(marko.Id).PinHash!), "podmetnut heš je prihvaćen");

        // Zamena PIN-a i pravila za PIN.
        Person Form() => Audit.Copy(store.Get<Person>(marko.Id));
        foreach (var bad in new[] { "123", "123456789", "12a4", "12 34" }) Throws<TmsException>(() => master.Save(Form(), bad), "4 do 8 cifara");
        Throws<TmsException>(() => master.Save(Form(), "4455", clearPin: true), "ne oba");
        master.Save(Form(), " 987654 ");
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "1234"), "PIN nije ispravan");
        True((await queue.ConfirmAsync(shipmentId, "987654")).QueueNumber > 0, "ispravan novi PIN nije prošao");

        // Uklanjanje PIN-a.
        var jovan = store.Set<Person>().ToList().First(p => p.FullName == "Jovan Ilić"); True(jovan.HasPin, "početni podaci");
        True(!master.Save(Audit.Copy(jovan), null, clearPin: true).HasPin && store.Get<Person>(jovan.Id).PinHash is null, "PIN nije uklonjen");
        // Nova osoba: heš sa prosleđenog zapisa se ne uzima; PIN se zadaje samo kao novi PIN.
        var added = master.Save(new Person { FirstName = "Nov", LastName = "Vozač", CarrierId = marko.CarrierId, PinHash = PasswordHasher.Hash("0000") });
        True(!added.HasPin, "nova osoba je dobila podmetnut heš"); True(master.Save(new Person { FirstName = "Nov", LastName = "Drugi", CarrierId = marko.CarrierId }, "2468").HasPin, "nova osoba nije dobila PIN");
        await store.SaveChangesAsync();
    }

    [SkippableFact(DisplayName = "pravila za lozinku: dužina, vrste znakova, lični podaci, česte lozinke; važe i za početnog administratora")]
    public void Tok19()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var users = sp.GetRequiredService<UserService>(); var policy = users.Policy;
        bool Fails(string password, string because, params string?[] personal) => policy.Problems(password, personal).Any(p => p.Contains(because));
        Eq(0, policy.Problems("DugackaLozinka-1").Count, "ispravna lozinka");
        True(Fails("Kratka-1", "najmanje 10 znakova") && Fails(new string('a', 127) + "A1", "najviše 128"), "dužina");
        True(Fails("samomalaslova1", "veliko slovo") && Fails("SAMOVELIKASLOVA1", "malo slovo") && Fails("BezCifreUopste", "cifru"), "vrste znakova");
        True(Fails("Aa1Aa1Aa1Aa1", "različitih znakova"), "premalo različitih znakova");
        True(Fails("Lozinka12345!", "česta") && Fails("Šifra2026!!", "česta") && Fails("Qwertz123456", "česta") && Fails("1Password1", "česta"), "česte lozinke i varijante");
        True(Fails("Sifrant-ppetrovic1", "korisničko ime", "ppetrovic", "Petar", "Petrović") && Fails("Moj-PETAR-2026", "korisničko ime", "ppetrovic", "Petar", "Petrović"), "lični podaci");
        Eq(0, policy.Problems("Ana-voli-Banane-7", "ana", "Ana", "Ilić").Count, "kratka imena se ne proveravaju");

        // Pri dodavanju korisnika, kada administrator menja lozinku i kada je korisnik menja sam.
        users.EnsureInitialSetup("PocetnaLozinka-1"); var role = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0);
        Throws<TmsException>(() => users.Save(0, new UserInput("mika", "Mika", "Mikić", role.Id, true, "slabasifra")), "Lozinka ne ispunjava pravila: mora sadržati veliko slovo; mora sadržati cifru.");
        Eq(0, store.Set<User>().ToList().Count(u => u.Username == "mika"), "korisnik sa odbijenom lozinkom");
        Throws<TmsException>(() => users.Save(0, new UserInput("mikamikic", "Mika", "Mikić", role.Id, true, "Mikamikic-2026")), "ne sme sadržati korisničko ime");
        var user = users.Save(0, new UserInput("mika", "Mika", "Mikić", role.Id, true, "DugackaLozinka-1")); var hash = store.Get<User>(user.Id).PasswordHash;
        Throws<TmsException>(() => users.Save(user.Id, new UserInput("mika", "Mika", "Mikić", role.Id, true, "Lozinka123456", store.Get<User>(user.Id).Version)), "česta");
        Eq(hash, store.Get<User>(user.Id).PasswordHash, "odbijena lozinka je promenila heš");
        Throws<TmsException>(() => users.ChangeOwnPassword(user.Id, "DugackaLozinka-1", "DugackaLozinka-1"), "različita od trenutne");
        Throws<TmsException>(() => users.ChangeOwnPassword(user.Id, "DugackaLozinka-1", "bezvelikog-slova-1"), "veliko slovo");
        users.ChangeOwnPassword(user.Id, "DugackaLozinka-1", "SasvimDruga-2027"); users.Authenticate("mika", "SasvimDruga-2027");

        // Pravila se podešavaju; dužina ne može ispod 8. Generisana lozinka uvek ispunjava važeća pravila.
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SecurityOptions>>().Value; options.Password.RequireSymbol = true; options.Password.MinLength = 14;
        True(Fails("SasvimDruga2027", "znak koji nije slovo ni cifra") && Fails("Sasvim-D-2027", "najmanje 14"), "podešena pravila"); Eq(0, policy.Problems("Sasvim-Druga-2027").Count);
        for (var i = 0; i < 200; i++) Eq(0, policy.Problems(policy.Generate("admin"), "admin").Count, "generisana lozinka");
        options.Password.MinLength = 4; Eq(8, policy.EffectiveMinLength, "najmanja dozvoljena dužina"); True(policy.Describe().Contains("najmanje 8 znakova"), policy.Describe());

        // Početni administrator: slaba zadata lozinka zaustavlja postavljanje jasnom porukom; bez zadate se pravi lozinka po pravilima.
        var memory = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
        using var fresh = new ServiceCollection().AddLogging().AddTmsApplication().AddTmsInfrastructure(memory).BuildServiceProvider(); var first = fresh.GetRequiredService<UserService>();
        Throws<TmsException>(() => first.EnsureInitialSetup("lozinka123"), "Security:InitialAdminPassword");
        Eq(0, fresh.GetRequiredService<ITmsStore>().Set<User>().Count(), "administrator sa slabom lozinkom");
        var generated = first.EnsureInitialSetup(null); True(generated is { Length: >= 16 }, "lozinka nije generisana"); Eq("admin", first.Authenticate("admin", generated).Username);
    }

    [SkippableFact(DisplayName = "prijave i odjave: uspešne, neuspešne, zaključavanje i odjava ostaju u zapisu sa adresom klijenta")]
    public void Tok20()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var users = sp.GetRequiredService<UserService>(); var log = sp.GetRequiredService<SignInLog>();
        var op = sp.GetRequiredService<IOperatorContext>(); op.ClientAddress = "10.1.2.3"; op.ClientAgent = "ProbniPregledac/1.0";
        users.EnsureInitialSetup("PocetnaLozinka-1"); var role = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0);
        string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];          // brojač neuspelih pokušaja je zajednički za ceo proces
        var name = Unique("u"); var user = users.Save(0, new UserInput(name, "Mika", "Mikić", role.Id, true, "DugackaLozinka-1"));
        List<SignInEvent> Of(SignInEventKind? kind = null) => log.Query(user.Id, null, kind, null, null, 50);

        users.Authenticate(name.ToUpperInvariant(), "DugackaLozinka-1");
        var signedIn = Of().Single(); Eq(SignInEventKind.SignedIn, signedIn.Kind); Eq(name, signedIn.Username); Eq("10.1.2.3", signedIn.ClientAddress); Eq("ProbniPregledac/1.0", signedIn.ClientAgent);
        True(signedIn.Reason is null && signedIn.AtUtc > DateTime.UtcNow.AddMinutes(-1), "uspešna prijava");
        Throws<TmsException>(() => users.Authenticate(name, "pogresna"), "nisu ispravni"); Eq("pogrešna lozinka", Of(SignInEventKind.Failed).Single().Reason);
        var ghost = Unique("g"); Throws<TmsException>(() => users.Authenticate(ghost, "bilo-sta"), "nisu ispravni");
        var unknown = log.Query(null, ghost, null, null, null, 10).Single(); True(unknown.UserId is null && unknown.Kind == SignInEventKind.Failed && unknown.Reason == "nepoznato korisničko ime", "pokušaj sa nepostojećim imenom");
        users.SignOut(user.Id); Eq(SignInEventKind.SignedOut, Of().First().Kind, "odjava");
        users.Save(user.Id, new UserInput(name, "Mika", "Mikić", role.Id, false, null, store.Get<User>(user.Id).Version));
        Throws<TmsException>(() => users.Authenticate(name, "DugackaLozinka-1"), "nisu ispravni"); Eq("nalog nije aktivan", Of(SignInEventKind.Failed).First().Reason);
        Eq(4, Of().Count, "zapisa za korisnika"); True(!Of().Any(e => (e.Reason + e.Username).Contains("DugackaLozinka") || (e.Reason + e.Username).Contains("pogresna")), "lozinka u zapisu");

        // Zaključavanje: peti neuspeh ga beleži jednom; dalji pokušaji se odbijaju i ne pune zapis.
        var locked = Unique("l");
        for (var i = 0; i < UserService.MaxFailedAttempts; i++) Throws<TmsException>(() => users.Authenticate(locked, "x"), "nisu ispravni");
        Throws<TmsException>(() => users.Authenticate(locked, "x"), "Previše neuspelih"); Throws<TmsException>(() => users.Authenticate(locked, "x"), "Previše neuspelih");
        var events = log.Query(null, locked, null, null, null, 50);
        Eq(5, events.Count(e => e.Kind == SignInEventKind.Failed)); Eq(1, events.Count(e => e.Kind == SignInEventKind.LockedOut)); Eq(6, events.Count, "zapisa pri zaključavanju");

        // Uneto ime se skraćuje; filter po vremenu.
        Throws<TmsException>(() => users.Authenticate(new string('x', 300) + Unique("d"), "x"), "nisu ispravni");
        True(store.Set<SignInEvent>().ToList().Any(e => e.Username.Length == 64 && e.Username.All(c => c == 'x')), "dugačko korisničko ime nije skraćeno");
        Eq(0, log.Query(null, null, null, DateTime.UtcNow.AddHours(1), null, 10).Count, "filter po vremenu");

        // Rok čuvanja: bez roka se ništa ne briše; sa rokom se brišu samo stariji zapisi.
        store.Add(new SignInEvent { AtUtc = DateTime.UtcNow.AddDays(-40), Kind = SignInEventKind.SignedIn, Username = "stari" });
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SecurityOptions>>().Value; var clock = sp.GetRequiredService<SignInLogClock>();
        log.Tick(); True(store.Set<SignInEvent>().Any(e => e.Username == "stari"), "bez roka čuvanja je zapis obrisan");
        options.SignInRetentionDays = 30; log.Tick();
        True(!store.Set<SignInEvent>().Any(e => e.Username == "stari") && Of().Count == 4, "čišćenje po roku čuvanja");
        log.Tick(); True(clock.NextCleanupUtc > DateTime.UtcNow.AddHours(23), "čišćenje nije zakazano za sutra");
    }

    [SkippableFact(DisplayName = "čekaonica: posle pet pogrešnih PIN-ova unos se blokira; blokada ističe ili je skida dispečer")]
    public async Task Tok21()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var master = sp.GetRequiredService<MasterDataService>(); var queue = sp.GetRequiredService<QueueService>();
        var audit = sp.GetRequiredService<Audit>(); var pin = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SecurityOptions>>().Value.Pin;
        var marko = store.Set<Person>().ToList().First(p => p.FullName == "Marko Petrović"); var version = marko.Version;
        Person Marko() => store.Get<Person>(marko.Id);
        var shipmentId = queue.CheckIn("TAG-1001").Single().ShipmentId;

        // Četiri pogrešna unosa: poruka kaže koliko je pokušaja ostalo; brojač se čuva uz osobu i ne menja verziju zapisa.
        for (var i = 1; i <= 4; i++) await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), $"PIN nije ispravan. Preostalo pokušaja: {5 - i}.");
        await store.SaveChangesAsync(); Eq(4, Marko().PinFailedAttempts); Eq(version, Marko().Version, "pogrešan PIN je promenio verziju osobe");
        // Peti: blokada. Ni ispravan PIN ne prolazi dok traje.
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, null), "Unos je blokiran na 5 min");
        True(Marko().PinLockedUntilUtc > DateTime.UtcNow.AddMinutes(4) && Marko().PinLockedUntilUtc <= DateTime.UtcNow.AddMinutes(5) && Marko().PinFailedAttempts == 0, "blokada nije postavljena na 5 minuta");
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "1234"), "PIN je blokiran zbog previše pogrešnih unosa");
        True(store.Set<LogEntry>().ToList().Any(l => l.Message.Contains("PIN vozača Marko Petrović je blokiran na 5 min")), "blokada nije u dnevniku");

        // Obična izmena osobe (kako je šalje API: bez podataka o blokadi) ne skida blokadu.
        master.Save(new Person { Id = marko.Id, Version = Marko().Version, FirstName = "Marko", LastName = "Petrović", CarrierId = marko.CarrierId, Type = marko.Type, AdrValidUntil = marko.AdrValidUntil?.AddDays(1) });
        True(Marko().PinLockedUntilUtc > DateTime.UtcNow && Marko().HasPin, "izmena osobe je skinula blokadu ili PIN");

        // Dispečer skida blokadu; to ostaje u istoriji izmena. Brojač kreće ispočetka.
        True(queue.UnlockPin(marko.Id).PinLockedUntilUtc is null, "blokada nije skinuta");
        var unlocked = audit.Query(nameof(Person), marko.Id, null, null, null, 10, true).First().Changes.Single(); Eq("pinLockedUntilUtc", unlocked.Field); True(unlocked.Old is not null && unlocked.New is null, "skidanje blokade u istoriji");
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), "Preostalo pokušaja: 4.");
        True((await queue.ConfirmAsync(shipmentId, "1234")).QueueNumber > 0, "ispravan PIN posle skidanja blokade"); Eq(0, Marko().PinFailedAttempts, "ispravan PIN nije vratio brojač na nulu");

        // Blokada ističe sama: posle isteka pokušaji se broje ispočetka.
        for (var i = 0; i < 5; i++) await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), "PIN nije ispravan");
        Marko().PinLockedUntilUtc = DateTime.UtcNow.AddSeconds(-1); await store.SaveChangesAsync();
        await ThrowsAsync(() => queue.ConfirmAsync(shipmentId, "0000"), "Preostalo pokušaja: 4.");
        // Nov PIN skida blokadu i brojač.
        Marko().PinLockedUntilUtc = DateTime.UtcNow.AddMinutes(5); Marko().PinFailedAttempts = 3; await store.SaveChangesAsync();
        var replaced = master.Save(Audit.Copy(Marko()), "2468"); True(replaced.PinLockedUntilUtc is null && replaced.PinFailedAttempts == 0, "nov PIN nije skinuo blokadu");

        // Podešavanja: drugi broj pokušaja i trajanje; 0 pokušaja isključuje ograničenje.
        var other = queue.CheckIn("TAG-1002").Single().ShipmentId; var jovan = store.Set<Person>().ToList().First(p => p.FullName == "Jovan Ilić");
        pin.MaxAttempts = 2; pin.LockMinutes = 30;
        await ThrowsAsync(() => queue.ConfirmAsync(other, "0000"), "Preostalo pokušaja: 1."); await ThrowsAsync(() => queue.ConfirmAsync(other, "0000"), "Unos je blokiran na 30 min");
        await ThrowsAsync(() => queue.ConfirmAsync(other, "4321"), "Pokušajte ponovo za 30 min");
        queue.UnlockPin(jovan.Id); pin.MaxAttempts = 0;
        for (var i = 0; i < 8; i++) await ThrowsAsync(() => queue.ConfirmAsync(other, "0000"), "PIN nije ispravan.");
        True(store.Get<Person>(jovan.Id).PinLockedUntilUtc is null && store.Get<Person>(jovan.Id).PinFailedAttempts == 0, "ograničenje je isključeno, a PIN je blokiran");
        True((await queue.ConfirmAsync(other, "4321")).QueueNumber > 0, "ispravan PIN bez ograničenja");
    }

    [SkippableFact(DisplayName = "lozinke: promena pri prvoj prijavi, istek sa upozorenjem i istorija prethodnih lozinki")]
    public async Task Tok22()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var users = sp.GetRequiredService<UserService>(); var audit = sp.GetRequiredService<Audit>();
        var op = sp.GetRequiredService<IOperatorContext>(); var policy = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SecurityOptions>>().Value.Password;
        users.EnsureInitialSetup("PocetnaLozinka-1");
        var admin = store.Set<User>().ToList().Single(u => u.Username == "admin");
        User Get(int id) => store.Get<User>(id);

        // Početni administrator: lozinku zna onaj ko je podešavao servis, pa je menja pri prvoj prijavi.
        var first = users.Authenticate("admin", "PocetnaLozinka-1");
        True(first.MustChangePassword && first.PasswordNotice!.Contains("dodeljena"), "početni administrator ne mora da promeni lozinku");
        users.ChangeOwnPassword(admin.Id, "PocetnaLozinka-1", "MojaLozinka-2026");
        var after = users.Info(Get(admin.Id)); True(!after.MustChangePassword && after.PasswordNotice is null && after.PasswordExpiresUtc > DateTime.UtcNow.AddDays(89), "posle promene lozinke");
        var change = audit.Query(nameof(User), admin.Id, null, null, null, 10, true).First().Changes;
        True(change.Select(c => c.Field).OrderBy(x => x).SequenceEqual(new[] { "mustChangePassword", "passwordHash" }) && change.All(c => c.Field != "passwordHash" || c.New == "(skriveno)"), "istorija izmena pri promeni lozinke: " + string.Join(",", change.Select(c => c.Field)));

        // Nov nalog i reset od strane administratora: korisnik mora da promeni lozinku. Kada je menja sam, ne mora ponovo.
        op.UserId = admin.Id; var role = store.Set<Role>().ToList().First(r => r.Permissions.Count == 0); var name = "u" + Guid.NewGuid().ToString("N")[..10];
        var user = users.Save(0, new UserInput(name, "Mika", "Mikić", role.Id, true, "DugackaLozinka-1")); True(user.MustChangePassword, "nov korisnik ne mora da promeni lozinku");
        users.ChangeOwnPassword(user.Id, "DugackaLozinka-1", "Druga-Lozinka-22"); True(!users.MustChange(Get(user.Id)), "posle sopstvene promene");
        users.Save(user.Id, new UserInput(name, "Mika", "Mikić", role.Id, true, "Resetovana-Lozinka-9", Get(user.Id).Version)); True(Get(user.Id).MustChangePassword, "reset od strane administratora");
        op.UserId = user.Id;
        users.Save(user.Id, new UserInput(name, "Mika", "Mikić", role.Id, true, "Sopstvena-Lozinka-7", Get(user.Id).Version)); True(!Get(user.Id).MustChangePassword, "sopstvena promena kroz formu korisnika");

        // Istorija: nova lozinka ne sme biti trenutna ni jedna od zapamćenih; dubina se podešava.
        Throws<TmsException>(() => users.ChangeOwnPassword(user.Id, "Sopstvena-Lozinka-7", "Sopstvena-Lozinka-7"), "različita od trenutne");
        foreach (var old in new[] { "DugackaLozinka-1", "Druga-Lozinka-22", "Resetovana-Lozinka-9" }) Throws<TmsException>(() => users.ChangeOwnPassword(user.Id, "Sopstvena-Lozinka-7", old), "nijedna od prethodnih 5");
        Eq(3, Get(user.Id).PasswordHistory.Count, "zapamćenih lozinki");
        policy.History = 2; users.ChangeOwnPassword(user.Id, "Sopstvena-Lozinka-7", "Peta-Lozinka-2026");
        Eq(2, Get(user.Id).PasswordHistory.Count, "istorija nije skraćena"); Throws<TmsException>(() => users.ChangeOwnPassword(user.Id, "Peta-Lozinka-2026", "Resetovana-Lozinka-9"), "nijedna od prethodnih 2");
        users.ChangeOwnPassword(user.Id, "Peta-Lozinka-2026", "DugackaLozinka-1");                      // najstarija je ispala iz istorije, pa je opet dozvoljena
        policy.History = 0; users.ChangeOwnPassword(user.Id, "DugackaLozinka-1", "Peta-Lozinka-2026"); Eq(0, Get(user.Id).PasswordHistory.Count, "istorija je isključena");
        var api = new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(), ApiJson.HideSecrets) };
        True(!System.Text.Json.JsonSerializer.Serialize(Get(user.Id), api).Contains("History", StringComparison.OrdinalIgnoreCase), "API vraća istoriju lozinki");

        // Istek: upozorenje pred istek, obavezna promena posle isteka.
        Get(user.Id).PasswordChangedUtc = DateTime.UtcNow.AddDays(-80); await store.SaveChangesAsync();
        var soon = users.Info(Get(user.Id)); True(!soon.MustChangePassword && soon.PasswordNotice == "Lozinka ističe za 10 dana.", "upozorenje: " + soon.PasswordNotice);
        Get(user.Id).PasswordChangedUtc = DateTime.UtcNow.AddDays(-89).AddHours(-12); Eq("Lozinka ističe za 1 dan.", users.Info(Get(user.Id)).PasswordNotice);
        Get(user.Id).PasswordChangedUtc = DateTime.UtcNow.AddDays(-50); True(users.Info(Get(user.Id)).PasswordNotice is null, "upozorenje daleko pre isteka");
        Get(user.Id).PasswordChangedUtc = DateTime.UtcNow.AddDays(-91); await store.SaveChangesAsync();
        var expired = users.Authenticate(name, "Peta-Lozinka-2026"); True(expired.MustChangePassword && expired.PasswordNotice!.Contains("Lozinka je istekla (važi 90 dana)"), "istekla lozinka: " + expired.PasswordNotice);
        users.ChangeOwnPassword(user.Id, "Peta-Lozinka-2026", "Sesta-Lozinka-2027"); True(!users.MustChange(Get(user.Id)), "posle promene istekle lozinke");

        // Podešavanja: bez isteka, bez obavezne promene; nalog bez zabeleženog vremena promene (stari snimak) rok dobija pri prvoj prijavi.
        Get(user.Id).PasswordChangedUtc = DateTime.UtcNow.AddDays(-500); policy.MaxAgeDays = 0;
        var never = users.Info(Get(user.Id)); True(!never.MustChangePassword && never.PasswordExpiresUtc is null && never.PasswordNotice is null, "lozinke ne ističu, a ova jeste");
        policy.MaxAgeDays = 30; True(users.MustChange(Get(user.Id)), "kraći rok važenja");
        Get(user.Id).PasswordChangedUtc = null; True(!users.MustChange(Get(user.Id)), "nalog bez vremena promene");
        users.Authenticate(name, "Sesta-Lozinka-2027"); True(Get(user.Id).PasswordChangedUtc > DateTime.UtcNow.AddMinutes(-1), "rok ne teče od prve prijave");
        policy.ChangeOnFirstLogin = false; op.UserId = admin.Id;
        True(!users.Save(0, new UserInput("x" + name, "Pera", "Perić", role.Id, true, "DugackaLozinka-1")).MustChangePassword, "obavezna promena je isključena");
    }
}

public class MemoryWorkflowTests : WorkflowTests
{
    protected override ServiceProvider Build() => Create(new());

    [Fact(DisplayName = "kiosk: greške PIN-a nose oznake po kojima kiosk bira ekran i ispisuje brojeve")]
    public async Task KioskOznakePina()
    {
        using var sp = Build(); var queue = sp.GetRequiredService<QueueService>();
        var shipmentId = queue.CheckIn("TAG-1001").Single().ShipmentId;
        for (var i = 1; i <= 4; i++)
        {
            var wrong = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(shipmentId, "0000", "TAG-1001"));
            Eq(403, wrong.StatusCode); True(wrong.Details.SequenceEqual(new[] { "PIN_INVALID", $"PIN_LEFT_{5 - i}" }), $"pogrešan PIN: oznake su {string.Join(",", wrong.Details)}");
        }
        var fifth = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(shipmentId, "0000", "TAG-1001"));
        True(fifth.Details.SequenceEqual(new[] { "PIN_LOCKED", "PIN_MINUTES_5" }), $"unos kojim se PIN blokira: oznake su {string.Join(",", fifth.Details)}");
        var locked = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(shipmentId, "1234", "TAG-1001"));
        Eq(429, locked.StatusCode); True(locked.Details.SequenceEqual(new[] { "PIN_LOCKED", "PIN_MINUTES_5" }), $"blokiran PIN: oznake su {string.Join(",", locked.Details)}");
        // Nepoznata kartica se prepoznaje po statusu 404.
        Eq(404, Assert.Throws<TmsException>(() => queue.CheckIn("NEMA-TAKVE")).StatusCode);
    }

    [Fact(DisplayName = "kiosk: potvrda važi samo za nalog vozila sa očitane kartice; tuđa kartica ne troši pokušaje PIN-a")]
    public async Task KioskKarticaINalog()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var queue = sp.GetRequiredService<QueueService>();
        var marko = store.Set<Person>().ToList().First(p => p.FullName == "Marko Petrović");
        var shipmentId = queue.CheckIn("TAG-1001").Single().ShipmentId;
        // Tuđa, nepostojeća i prazna kartica: nalog se ne potvrđuje ni sa ispravnim PIN-om, a pogrešan PIN se ne broji.
        foreach (var tag in new[] { "TAG-1002", "NEMA-TAKVE", "", "  " })
        {
            var ex = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(shipmentId, tag == "" ? "1234" : "0000", tag));
            Eq(404, ex.StatusCode, $"kartica '{tag}':"); True(ex.Details.SequenceEqual(new[] { KioskCodes.NotOnCard }), "nema oznake NOT_ON_CARD");
        }
        // Nalog koji ne postoji izgleda isto kao tuđ nalog.
        Eq(404, (await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(999_999, "1234", "TAG-1001"))).StatusCode);
        await store.SaveChangesAsync();
        Eq(0, store.Get<Person>(marko.Id).PinFailedAttempts, "pokušaji PIN-a posle tuđih kartica:"); True(!queue.CheckIn("TAG-1001").Any(k => k.ShipmentId != shipmentId), "spisak naloga se promenio");
        // Sa svojom karticom i PIN-om nalog ulazi u red; drugi put je već u redu.
        var entry = await queue.ConfirmAsync(shipmentId, "1234", " TAG-1001 "); True(entry.QueueNumber > 0, "nalog nije dobio redni broj");
        var again = await Assert.ThrowsAsync<TmsException>(() => queue.ConfirmAsync(shipmentId, "1234", "TAG-1001"));
        Eq(409, again.StatusCode); True(again.Details.SequenceEqual(new[] { KioskCodes.AlreadyQueued }), "nema oznake ALREADY_QUEUED");
    }

    [Fact(DisplayName = "kiosk: podaci za kiosk - spisak kartica ide samo kiosku sa simuliranim čitačem; vremena su u granicama")]
    public void KioskPodaci()
    {
        // Podrazumevano: uređaji se simuliraju, pa se i kartica bira na ekranu.
        using (var sp = Build())
        {
            var info = sp.GetRequiredService<KioskService>().Info();
            True(info.Simulation && info.CardReader == KioskService.ReaderSimulation, "uz simulirane uređaje čitač nije simuliran");
            True(info.DemoCards.Any(c => c.TagSerial == "TAG-1001" && c.Registration == "NI 123-AA"), "nema kartice TAG-1001 u spisku za simulaciju");
            Eq(60, info.IdleSeconds); Eq(20, info.ResultSeconds); Eq("", info.Terminal);
        }
        // Zadat čitač: spisak kartica se ne izdaje, ma šta bilo sa uređajima.
        using (var sp = Create(new() { ["Kiosk:CardReader"] = "keyboard", ["Kiosk:TerminalName"] = " Terminal Proba ", ["Kiosk:IdleSeconds"] = "3", ["Kiosk:ResultSeconds"] = "9000" }))
        {
            var info = sp.GetRequiredService<KioskService>().Info();
            Eq(KioskService.ReaderKeyboard, info.CardReader); Eq(0, info.DemoCards.Count); Eq("Terminal Proba", info.Terminal);
            Eq(15, info.IdleSeconds, "donja granica čekanja"); Eq(120, info.ResultSeconds, "gornja granica završne poruke");
        }
        // Uređaji u produkciji: čitač je pravi i kada nije zadat.
        using (var sp = Create(new() { ["Integration:FieldDevices"] = "Production" }))
        {
            var info = sp.GetRequiredService<KioskService>().Info();
            True(!info.Simulation && info.CardReader == KioskService.ReaderKeyboard && info.DemoCards.Count == 0, "uz prave uređaje kiosk je dobio simulaciju čitača ili spisak kartica");
        }
    }

    [Fact(DisplayName = "memorija: snimak sa čitljivim PIN-om se pri učitavanju prevodi u heš i više se ne upisuje čitljiv")]
    public void StariSnimakSaPinom()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tms-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{"Person":[{"Id":1,"Version":3,"FirstName":"Marko","LastName":"Petrović","CarrierId":1,"Type":"TruckDriver","Pin":"4321","Blocked":false},{"Id":2,"FirstName":"Bez","LastName":"Pina","CarrierId":1,"Type":"TruckDriver","Pin":null}]}""");
        try
        {
            var store = new Tms.Infrastructure.Persistence.InMemoryStore(path);
            var marko = store.Find<Person>(1)!;
            True(marko.HasPin && PasswordHasher.Verify("4321", marko.PinHash!), "PIN iz starog snimka nije preveden u heš"); True(!store.Find<Person>(2)!.HasPin, "osoba bez PIN-a je dobila heš");
            store.Flush();
            var written = File.ReadAllText(path);
            True(written.Contains("pbkdf2$") && !written.Contains("\"Pin\":") && !written.Contains("\"4321\""), "novi snimak i dalje sadrži čitljiv PIN");
        }
        finally { File.Delete(path); }
    }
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

    [SkippableFact(DisplayName = "baza: red koji je u međuvremenu promenjen iz drugog izvora se ne prepisuje")]
    public async Task IzmenaIzDrugogIzvora()
    {
        using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var db = sp.GetRequiredService<TmsDbContext>();
        var tank = store.Set<Tank>().First(t => t.Name == "T3"); var capacity = tank.CapacityL;
        // Drugi proces (ili ručna izmena u bazi) promeni isti red dok je ovde učitan.
        using (var other = new Npgsql.NpgsqlConnection(db.Database.GetConnectionString()))
        {
            other.Open();
            using var command = new Npgsql.NpgsqlCommand($"UPDATE tanks SET capacity_l = capacity_l + 7, version = version + 1 WHERE id = {tank.Id}", other);
            Eq(1, command.ExecuteNonQuery());
        }
        tank.CapacityL = 1;
        await ThrowsAsync(() => store.SaveChangesAsync(), "iz drugog izvora");
        await store.RollbackAsync();
        Eq(capacity + 7, store.Get<Tank>(tank.Id).CapacityL, "tuđa izmena je pregažena");
    }

    [SkippableFact(DisplayName = "baza: čitljivi PIN-ovi iz stare šeme se pri pokretanju prevode u heš, a stara kolona se briše")]
    public async Task PrevodjenjeStarihPinova()
    {
        using var sp = Build(); var db = sp.GetRequiredService<TmsDbContext>(); var store = sp.GetRequiredService<ITmsStore>();
        var marko = store.Set<Person>().ToList().First(p => p.FullName == "Marko Petrović"); var jovan = store.Set<Person>().ToList().First(p => p.FullName == "Jovan Ilić"); var version = marko.Version;
        List<string> Columns() => db.Database.SqlQueryRaw<string>("SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_name = 'persons'").ToList();
        True(!Columns().Contains("pin_legacy") && !Columns().Contains("pin") && Columns().Contains("pin_hash"), "posle pokretanja ne sme ostati kolona sa čitljivim PIN-om");
        // Stanje kakvo migracija ostavlja nad bazom u kojoj su PIN-ovi bili čitljivi.
        db.Database.ExecuteSqlRaw($"ALTER TABLE persons ADD COLUMN pin_legacy text; UPDATE persons SET pin_hash = NULL; UPDATE persons SET pin_legacy = ' 5566 ' WHERE id = {marko.Id}; UPDATE persons SET pin_legacy = '' WHERE id = {jovan.Id}");
        await sp.GetRequiredService<IStoreBootstrap>().InitializeAsync();
        using var scope = sp.CreateScope(); var fresh = scope.ServiceProvider.GetRequiredService<ITmsStore>();
        var converted = fresh.Get<Person>(marko.Id);
        True(converted.HasPin && PasswordHasher.Verify("5566", converted.PinHash!), "PIN nije preveden u heš"); Eq(version + 1, converted.Version, "verzija prevedenog zapisa");
        True(!fresh.Get<Person>(jovan.Id).HasPin, "prazan PIN je postao heš");
        True(!Columns().Contains("pin_legacy"), "kolona sa čitljivim PIN-ovima nije obrisana");
        Eq(0, db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM persons WHERE pin_hash IS NOT NULL AND pin_hash NOT LIKE 'pbkdf2$%'").Single(), "redova sa čitljivim PIN-om u koloni za heš");
        await sp.GetRequiredService<IStoreBootstrap>().InitializeAsync();          // ponovno pokretanje ne radi ništa
    }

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
