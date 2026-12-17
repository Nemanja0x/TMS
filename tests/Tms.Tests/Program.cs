using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;

var failed = 0; var passed = 0;
async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}"); }
}
void T(string name, Action body) => Test(name, () => { body(); return Task.CompletedTask; }).GetAwaiter().GetResult();
void Eq<TV>(TV expected, TV actual, string what = "") { if (!Equals(expected, actual)) throw new Exception($"{what} očekivano {expected}, dobijeno {actual}"); }
void True(bool condition, string what) { if (!condition) throw new Exception(what); }
void Throws<TE>(Action a, string? contains = null) where TE : Exception
{
    try { a(); } catch (TE ex) { if (contains is not null && !ex.Message.Contains(contains)) throw new Exception($"Poruka '{ex.Message}' ne sadrži '{contains}'"); return; }
    throw new Exception($"Očekivan izuzetak {typeof(TE).Name}");
}
async Task ThrowsAsync(Func<Task> a, string? contains = null)
{
    try { await a(); } catch (TmsException ex) { if (contains is not null && !ex.Message.Contains(contains)) throw new Exception($"Poruka '{ex.Message}' ne sadrži '{contains}'"); return; }
    throw new Exception("Očekivan TmsException");
}

Console.WriteLine("Domenska pravila");
var mats = new Dictionary<int, Material> { [1] = new() { Id = 1, Name = "ED", OwnerId = 1 }, [2] = new() { Id = 2, Name = "Aditiv", OwnerId = 1 }, [3] = new() { Id = 3, Name = "Tuđi", OwnerId = 2 } };
Product Prod(params ProductComponent[] c) => new() { Name = "P", OwnerId = 1, Density15 = 835, Components = c.ToList() };
T("proizvod: zbir udela mora biti 100 %, aditivi se ne računaju", () =>
{
    ProductRules.Validate(Prod(new ProductComponent { MaterialId = 1, Percent = 100 }, new ProductComponent { MaterialId = 2, IsAdditive = true, DosageMlPerM3 = 300 }), mats);
    Throws<DomainException>(() => ProductRules.Validate(Prod(new ProductComponent { MaterialId = 1, Percent = 93 }), mats), "100 %");
});
T("proizvod: svi materijali moraju imati istog vlasnika", () =>
    Throws<DomainException>(() => ProductRules.Validate(Prod(new ProductComponent { MaterialId = 3, Percent = 100 }), mats), "vlasniku"));

T("status: Delimično -> Kreirano samo bez transakcija", () =>
{
    var s = new Shipment { Status = ShipmentStatus.PartiallyLoaded };
    ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Created, 0);
    Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Created, 1), "obrisati");
});
T("status: Delimično -> Utovareno traži bar jednu transakciju; Obrađeno <-> Utovareno", () =>
{
    var s = new Shipment { Status = ShipmentStatus.PartiallyLoaded };
    Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Loaded, 0));
    ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Loaded, 2);
    ShipmentStateMachine.EnsureManualTransition(new Shipment { Status = ShipmentStatus.Processed }, ShipmentStatus.Loaded, 1);
    Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(new Shipment { Status = ShipmentStatus.Created }, ShipmentStatus.Processed, 0));
});

Segment Seg(int n, int comp, decimal qty, bool exact = false, int product = 1) => new() { Number = n, CompartmentNo = comp, OrderedQuantity = qty, ExactQuantity = exact, ProductId = product };
T("kontrolni segment: nalozi za istu komoru se spajaju", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 8000), Seg(2, 2, 5000), Seg(3, 2, 3000, true) } };
    ControlSegments.Build(s);
    var control = s.Segments.Single(x => x.IsControl);
    Eq(8000m, control.OrderedQuantity); Eq(2, control.CompartmentNo);
    Eq(2, s.Loadable().Count()); Eq(3, s.Originals().Count());
    True(s.Segments.Where(x => x.CompartmentNo == 2 && !x.IsControl).All(x => x.ControlNumber == control.Number), "originali nisu vezani za kontrolni");
});
T("kontrolni segment: različiti proizvodi u istoj komori nisu dozvoljeni", () =>
    Throws<DomainException>(() => ControlSegments.Build(new Shipment { Segments = { Seg(1, 1, 5000), Seg(2, 1, 3000, false, 2) } }), "isti proizvod"));
T("raspodela: VIP dobija tačnu količinu, poslednji standardni ostatak", () =>
{
    var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true), Seg(3, 2, 4000) }, 12030, 12060, 10045);
    Eq(5000m, shares[0].NetL15); Eq(3000m, shares[1].NetL15); Eq(4030m, shares[2].NetL15);
    True(shares[2].Corrective && !shares[0].Corrective, "korigujući je poslednji standardni");
    Eq(12030m, shares.Sum(x => x.NetL15));
});
T("raspodela: korigujući je poslednji koji nije VIP, i kada je VIP na kraju", () =>
{
    var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true) }, 7990, 8000, 6670);
    Eq(4990m, shares[0].NetL15); Eq(3000m, shares[1].NetL15);
});
T("raspodela: prekinut utovar puni naloge redom", () =>
{
    var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true), Seg(3, 2, 4000) }, 6000, 6010, 5010);
    Eq(5000m, shares[0].NetL15); Eq(1000m, shares[1].NetL15); Eq(0m, shares[2].NetL15);
});

var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
Sublot Sub(int id, int day, decimal remaining, bool active = true) => new() { Id = id, Number = $"S{id}", TankId = 1, MaterialId = 1, CreatedUtc = t0.AddDays(day), ReceivedQuantity = 10000, RemainingQuantity = remaining, Active = active };
T("sublot: bira se najstariji aktivan sa dovoljno količine", () =>
{
    var list = new[] { Sub(1, 1, 2000), Sub(2, 2, 9000, false), Sub(3, 3, 9000), Sub(4, 4, 9000) };
    Eq(3, SublotAllocator.Pick(list, 1, 1, 5000)!.Id);
    Eq(1, SublotAllocator.Pick(list, 1, 1, 1500)!.Id);
    True(SublotAllocator.Pick(list, 1, 1, 9500) is null, "nema sublot-a sa dovoljno količine");
});
T("sublot: preostala količina ne može ispod nule", () => Throws<DomainException>(() => SublotAllocator.Draw(Sub(1, 1, 100), 101)));

Arm A(int id, int bay, int product, FillType fill = FillType.Bottom) => new() { Id = id, BayId = bay, ProductId = product, Fill = fill, Tanks = { new TankAssignment { MaterialId = 1, TankId = 1 } } };
BayLoad Load(int id, int occupied, int utilization, params Arm[] arms) => new(new Bay { Id = id, Name = $"B{id}", MaxVehicles = 1 }, arms, occupied, utilization);
T("red: ostrvo mora imati ruke za sve proizvode sa naloga", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 5000, false, 1), Seg(2, 2, 5000, false, 2) } };
    var a = QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1)), Load(2, 0, 5, A(2, 2, 1), A(3, 2, 2)) }, false, true, out _);
    Eq(2, a!.BayId);
});
T("red: zauzeto ostrvo se preskače; bira se manje iskorišćeno", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 5000) } };
    Eq(3, QueueAllocator.Choose(s, new[] { Load(1, 1, 0, A(1, 1, 1)), Load(2, 0, 7, A(2, 2, 1)), Load(3, 0, 2, A(3, 3, 1)) }, false, true, out _)!.BayId);
    True(QueueAllocator.Choose(s, new[] { Load(1, 1, 0, A(1, 1, 1)) }, false, true, out var reason) is null && reason!.Contains("slobodno"), "očekivano čekanje na slobodno ostrvo");
});
T("red: vozilo sa donjim punjenjem ne ide na gornje ruke", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 5000) } };
    True(QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1, FillType.Top)) }, false, true, out _) is null, "gornja ruka nije za donje punjenje");
});
T("red: segmenti se raspoređuju na više ruku istog proizvoda", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 5000), Seg(2, 2, 5000), Seg(3, 3, 5000) } };
    var plan = QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1), A(2, 1, 1)) }, false, true, out _)!.Plan;
    Eq("1,2,1", string.Join(",", plan.Select(p => p.ArmId))); Eq("1,1,2", string.Join(",", plan.Select(p => p.Sequence)));
});
T("red: prioritet 1 ide ispred vozila bez prioriteta, isti prioritet po dolasku", () =>
{
    var waiting = new List<QueueEntry> { new() { Priority = 1, Rank = 1000 }, new() { Priority = 9, Rank = 2000 }, new() { Priority = 9, Rank = 3000 } };
    Eq(1500d, QueueAllocator.RankFor(waiting, 1)); Eq(4000d, QueueAllocator.RankFor(waiting, 9)); Eq(0d, QueueAllocator.RankFor(waiting, 0));
});
T("prijava: istekao ADR, blokirano vozilo i prepunjena komora se odbijaju", () =>
{
    var s = new Shipment { Segments = { Seg(1, 1, 9000) } };
    var unit = new TransportUnit { RegistrationNumber = "X", Blocked = true, AdrValidUntil = t0.AddDays(-1), Compartments = { new Compartment { Number = 1, CapacityL = 8000 } } };
    var errors = AdmissionRules.Check(s, new Person { FirstName = "A", LastName = "B", AdrValidUntil = t0.AddDays(-1) }, new[] { unit }, t0);
    Eq(4, errors.Count);
});

T("odstupanje: razlika = deklarisano - izmereno; prekoračenje dozvoljenog se označava", () =>
{
    // Primer iz procedure istovara VC: deklarisano 17.000 L15 / 14.150 kg, dozvoljeno odstupanje 0,15 %.
    Eq(25.5m, DeviationCheck.Allowed(17_000, 0.15m)); Eq(21.225m, DeviationCheck.Allowed(14_150, 0.15m));
    var meter = DeviationCheck.Compare(17_000, 14_150, 16_999, 14_280, 0.15m);
    Eq(1m, meter.DiffL15); Eq(-130m, meter.DiffKg); Eq(0.01m, meter.Percent); Eq(false, meter.ExceedsAllowed);
    var scale = DeviationCheck.Compare(17_000, 14_150, 18_976, 15_750, 0.15m);
    Eq(-1_976m, scale.DiffL15); Eq(-1_600m, scale.DiffKg); Eq(11.62m, scale.Percent); Eq(true, scale.ExceedsAllowed);
});

Console.WriteLine("Korisnici i prava");
T("lozinka: heš se proverava, pogrešna lozinka i oštećen heš se odbijaju", () =>
{
    var hash = PasswordHasher.Hash("TajnaLozinka-1");
    True(hash != PasswordHasher.Hash("TajnaLozinka-1"), "dva heša iste lozinke moraju se razlikovati (so)");
    True(PasswordHasher.Verify("TajnaLozinka-1", hash), "ispravna lozinka nije prošla");
    True(!PasswordHasher.Verify("tajnalozinka-1", hash) && !PasswordHasher.Verify("x", "nije-heš") && !PasswordHasher.Verify("x", ""), "pogrešna lozinka je prošla");
});
Console.WriteLine("Tokovi rada (servisi + simulirana oprema)");
ServiceProvider Build()
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
    var sp = new ServiceCollection().AddLogging().AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
    SeedData.Run(sp); SimulationBootstrap.Sync(sp, false);
    return sp;
}
async Task Pump(ServiceProvider sp, int seconds = 200)
{
    var plant = sp.GetRequiredService<SimulatedPlant>(); var events = sp.GetRequiredService<IFieldEvents>();
    for (var i = 0; i < seconds && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await events.OnMeterTicketAsync(ticket);
}
int Id<TEntity>(ServiceProvider sp, Func<TEntity, bool> match) where TEntity : Entity => sp.GetRequiredService<ITmsStore>().Set<TEntity>().ToList().First(match).Id;

await Test("utovar: od čekaonice do otpremnice, zalihe i ERP", async () =>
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
    Eq(ErpPostingStatus.Sent, store.Set<ErpPosting>().Single().Status);
    True(store.Set<ErpPosting>().Single().Payload.Contains("M-ADD"), "ERP poruka nema utrošak aditiva");
    Eq(OrderStatus.Loaded, store.Set<Order>().First(o => o.ExternalId == "SO-9003").Status);
    await field.OnCardReadAsync(CardReader.ExitGate, "TAG-1001", null);
    True(queue.OpenEntryFor(shipmentId) is null, "vozilo je i dalje u redu");
    var shipments = sp.GetRequiredService<ShipmentService>();
    await shipments.SetStatusAsync(shipmentId, ShipmentStatus.Loaded); await shipments.SetStatusAsync(shipmentId, ShipmentStatus.Processed);
    Eq(1, store.Set<ErpPosting>().Count());                                         // ponovno zaključenje ne šalje otpremu u ERP drugi put
});

await Test("red: drugo vozilo čeka dok se ostrvo ne oslobodi", async () =>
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
});

await Test("utovar: nedovoljno u sublot-u -> transakcija bez sublot-a, pa ručna dodela", async () =>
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
});

await Test("prijem: pogrešan rezervoar je blokiran; istovremena otprema traži premošćenje", async () =>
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
});

await Test("povraćaj: storno vraća robu na stanje i nalog ide ponovo u red po prvom prioritetu", async () =>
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
});

await Test("poravnanje: gubitak skida sa sublot-a, dobitak pravi novi sublot", async () =>
{
    using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var stock = sp.GetRequiredService<StockService>(); var plant = sp.GetRequiredService<SimulatedPlant>();
    var t1 = store.Set<Tank>().First(t => t.Name == "T1"); plant.TankVolumes[t1.Id] -= 350;
    Eq(-350m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
    stock.ReconcileLoss(store.Set<Sublot>().First(x => x.TankId == t1.Id).Id, 350, Id<Company>(sp, c => c.Types.HasFlag(CompanyType.Internal)), null, "test");
    Eq(0m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
    plant.TankVolumes[t1.Id] += 120; stock.ReconcileGain(t1.Id, 120, "test");
    Eq(0m, (await stock.OverviewAsync()).First(o => o.TankId == t1.Id).DifferenceL);
    Eq(2, store.Set<StockAdjustment>().Count());
});

await Test("transfer: Start/Stop knjiži razliku merenja, skida sa izvornog sublot-a i pravi novi u odredišnom", async () =>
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
});

await Test("vagoni - istovar: bruto vaganje, zbirni segment, tara, obračun po vagi, reklamacija, ERP", async () =>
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
});

await Test("vagoni - utovar: tara, pozicija, utovar vagon po vagon, bruto, knjiženje po vagi", async () =>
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
});

await Test("prijem aditiva: automatska dodela rezervoara, provera kapaciteta, primljeno po merama rezervoara", async () =>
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
});

await Test("ERP: nevažeći nalog se poništava i uklanja iz reda; nepoznati podaci se odbijaju", async () =>
{
    using var sp = Build(); var store = sp.GetRequiredService<ITmsStore>(); var erp = sp.GetRequiredService<ErpInboundService>(); var queue = sp.GetRequiredService<QueueService>();
    var item = new ErpLoadingItem("SO-7777", "2002", null, "Niš", "ED", 7000, 1, false);
    var created = await erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90001", false, "3002", "NI 456-BB", "Jovan Ilić", null, new() { item }));
    Eq(ShipmentStatus.Created, created.Status);
    await queue.EnqueueAsync(created.Id, false);
    await erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90001", true, null, null, null, null, null));
    Eq(ShipmentStatus.Cancelled, created.Status); True(queue.OpenEntryFor(created.Id) is null, "poništen nalog je ostao u redu");
    await ThrowsAsync(() => erp.ImportLoadingAsync(new ErpLoadingOrder("SAP-90002", false, "9999", "XX", null, null, new() { item })), "nije prihvaćen");
});

await Test("korisnici: prvi administrator, prijava, kratka lozinka, poslednji administrator", () =>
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
});

await Test("produkcioni režim: port bez adaptera vraća jasnu grešku", async () =>
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation", ["Integration:Erp"] = "Production" }).Build();
    using var sp = new ServiceCollection().AddLogging().AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
    True(sp.GetRequiredService<IErpGateway>() is Tms.Infrastructure.Production.SapErpGateway, "ERP port nije u produkcionom režimu");
    True(sp.GetRequiredService<IPresetController>() is SimulatedPresetController, "ostali portovi ostaju u simulaciji");
    var store = sp.GetRequiredService<ITmsStore>();
    var posting = await sp.GetRequiredService<ErpOutbox>().PostAsync("GoodsIssue", store.Add(new Shipment { Number = "X" }), new { });
    Eq(ErpPostingStatus.Failed, posting.Status); True(posting.Error!.Contains("nije implementiran"), posting.Error);
});

Console.WriteLine($"\nProšlo: {passed}, palo: {failed}");
return failed == 0 ? 0 : 1;
