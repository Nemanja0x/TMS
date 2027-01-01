using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>
/// Drugi deo izmišljenog terminala: kvalitet, kvote, kredit i termini, sa po jednim primerom onoga što TMS zaustavlja.
/// Granice kvaliteta su samo primer; prave unosi korisnik iz standarda koji za njega važi.
/// </summary>
public static class DemoTerminal
{
    public static void Run(IServiceProvider sp, string language)
    {
        string X(string sr, string en) => language == "sr" ? sr : en;
        var store = sp.GetRequiredService<ITmsStore>(); var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var terminal = sp.GetRequiredService<TerminalService>(); var quality = sp.GetRequiredService<QualityService>(); var lifting = sp.GetRequiredService<LiftingService>(); var appointments = sp.GetRequiredService<AppointmentService>();
        terminal.Save(new TerminalSettings { Name = X("Terminal za prikaz", "Demo Terminal"), TimeZone = language == "sr" ? "Europe/Belgrade" : "Europe/London", Currency = "EUR", DocumentLanguage = language });

        Tank T(string name) => store.Set<Tank>().First(t => t.Name == name);
        Company C(string code) => store.Set<Company>().First(c => c.ExternalId == code);
        var product = store.Set<Product>().ToList().ToDictionary(p => p.Code!);
        foreach (var (code, price) in new[] { ("ED", 1150m), ("BMB95", 1210m), ("EEL", 980m) })
            foreach (var o in store.Set<Order>().Where(o => o.Type == OrderType.Sales && o.ProductId == product[code].Id).ToList()) o.UnitPrice = price;

        // Kvalitet: dizel i benzin su pušteni, mlazno gorivo čeka uzorak pa se iz T12 ne može točiti.
        string density = X("Gustina na 15 °C", "Density at 15 °C"), sulphur = X("Sumpor", "Sulphur"), flash = X("Tačka paljenja", "Flash point");
        quality.Save(new QualitySpec { Name = X("Dizel - primer granica", "Diesel - example limits"), MaterialId = T("T1").MaterialId, Limits = new() { new() { Property = density, Unit = "kg/m3", Min = 820, Max = 845 }, new() { Property = sulphur, Unit = "mg/kg", Max = 10 }, new() { Property = flash, Unit = "°C", Min = 55 } } });
        quality.Save(new QualitySpec { Name = X("Benzin - primer granica", "Petrol - example limits"), MaterialId = T("T6").MaterialId, Limits = new() { new() { Property = density, Unit = "kg/m3", Min = 720, Max = 775 }, new() { Property = sulphur, Unit = "mg/kg", Max = 10 } } });
        void Release(string tank, params (string, decimal)[] results)
        {
            var test = quality.SaveTest(0, new QualityTestInput(T(tank).Id, null, now, X("Laboratorija terminala", "Terminal laboratory"), $"LAB-{tank}-01", null, null, results.Select(r => new QualityResult { Property = r.Item1, Value = r.Item2 }).ToList()));
            quality.Decide(test.Id, true, null, false);
        }
        foreach (var name in new[] { "T1", "T6", "T12" }) T(name).RequiresRelease = true;
        Release("T1", (density, 835.2m), (sulphur, 7.4m), (flash, 61m)); Release("T6", (density, 745.1m), (sulphur, 6.8m));
        quality.SaveTest(0, new QualityTestInput(T("T2").Id, null, now, X("Laboratorija terminala", "Terminal laboratory"), "LAB-T2-01", null, null, new() { new() { Property = density, Value = 834.6m }, new() { Property = sulphur, Value = 12.1m }, new() { Property = flash, Value = 60m } }));

        // Kvota i kredit: četvrti nalog traži više nego što je kupcu ostalo, pa u red ne može bez izuzetka.
        lifting.Save(new CreditAccount { CustomerId = C("2002").Id, Limit = 150_000, Exposure = 80_000 });
        lifting.Save(new Quota { CustomerId = C("2002").Id, ProductId = product["ED"].Id, QuantityL15 = 60_000, Period = QuotaPeriod.Month });
        lifting.Save(new Quota { CustomerId = C("2003").Id, QuantityL15 = 15_000, Period = QuotaPeriod.Month });
        var order = sp.GetRequiredService<OrderService>().Save(new Order { Type = OrderType.Sales, ExternalId = "SO-9008", PartnerId = C("2003").Id, ProductId = product["ED"].Id, Quantity = 20_000, UnitPrice = 1150 });
        var unit = store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1004"); var vehicle = store.Set<Vehicle>().First(v => v.TruckId == unit.Id); var driver = store.Set<Person>().First(p => p.CarrierId == vehicle.CarrierId);
        sp.GetRequiredService<ShipmentService>().Create(new Shipment { Type = ShipmentType.TruckLoading, ExternalId = "SAP-70004", CarrierId = vehicle.CarrierId, VehicleId = vehicle.Id, DriverId = driver.Id, Segments = { new Segment { CompartmentNo = 1, OrderId = order.Id, OrderedQuantity = 20_000 } } });

        // Termini: ceo dan, svakog dana, po četiri vozila na sat; sutra su dva zakazana.
        var schedule = appointments.Save(new SlotSchedule { Name = X("Utovar autocisterni", "Truck loading"), Days = Enum.GetValues<DayOfWeek>().ToList(), StartMinute = 6 * 60, EndMinute = 22 * 60, SlotMinutes = 60, Capacity = 4 });
        var tomorrow = appointments.Slots(DateOnly.FromDateTime(terminal.ToLocal(now)).AddDays(1)).Where(s => s.ScheduleId == schedule.Id).ToList();
        var shipments = store.Set<Shipment>().Where(s => s.Type == ShipmentType.TruckLoading).OrderBy(s => s.Id).ToList();
        foreach (var (s, slot) in shipments.Take(2).Zip(new[] { tomorrow[2], tomorrow[3] })) appointments.Book(new BookRequest(schedule.Id, slot.StartUtc, s.CarrierId!.Value, s.VehicleId, s.Id, null));

        // Roba više vlasnika: dva kupca drže svoj dizel u zajedničkom rezervoaru T1 od pre mesec i po, pa prošli mesec ima šta da se obračuna.
        var stock = sp.GetRequiredService<StockService>(); var earlier = now.AddDays(-45); var t1 = T("T1"); t1.Commingled = true;
        foreach (var (code, quantity) in new[] { ("2002", 180_000m), ("2003", 40_000m) })
            stock.CreateSublot(t1, quantity, X("Početno stanje", "Opening stock"), null, C(code).Id).CreatedUtc = earlier;
        foreach (var o in store.Set<Order>().Where(o => o.ExternalId == "SO-9002").ToList()) o.StockOwnerId = C("2002").Id;
        var month = DateOnly.FromDateTime(terminal.ToLocal(now)); month = new DateOnly(month.Year, month.Month, 1).AddMonths(-1);
        sp.GetRequiredService<BillingService>().Save(new ServiceContract { Number = "UG-2002", CustomerId = C("2002").Id, ValidFrom = month, TaxPercent = 20, Prices = new()
        {
            new() { Service = ServiceKind.Throughput, Price = 6.5m, Tiers = new() { new() { From = 500, Price = 5.8m } } }, new() { Service = ServiceKind.Receipt, Price = 2.2m }, new() { Service = ServiceKind.Storage, Price = 0.12m },
            new() { Service = ServiceKind.AdditiveDosing, Price = 0.9m }, new() { Service = ServiceKind.AdditiveSupply, Price = 4.5m }, new() { Service = ServiceKind.Waiting, Price = 45, Allowance = 2 }, new() { Service = ServiceKind.MonthlyFee, Price = 750 }
        } });
        // Merila: sva imaju baždarenje, jednom rok uskoro ističe, a jednom je prošao.
        var meters = sp.GetRequiredService<MeterService>(); meters.CreateFromArms();
        foreach (var (m, i) in store.Set<Meter>().OrderBy(m => m.Id).ToList().Select((m, i) => (m, i)))
            meters.Calibrate(m.Id, new CalibrationInput(CalibrationKind.Proving, now.AddDays(i switch { 0 => -345, 1 => -380, _ => -30 - i * 9 }), new[] { 0.9990m, 0.9993m, 0.9992m }.Select((x, n) => new CalibrationRun { IndicatedL = 2000, ReferenceL = Math.Round(2000 * (x + i % 5 * 0.0004m), 1), FlowLpm = 1800, TemperatureC = 16 + n }).ToList(),
                null, null, $"{X("UB", "CAL")}-{2000 + i}", X("Ovlašćena laboratorija (primer)", "Approved laboratory (example)"), null));

        // Rezervoar T2 miruje, a svakog dana ostane oko 85 L manje: bilans mora sam da primeti da gubitak ide sa vremenom, a ne sa prometom.
        var balances = sp.GetRequiredService<BalanceService>(); var t2 = T("T2"); var today = DateOnly.FromDateTime(terminal.ToLocal(now)); var level = 900_000m;
        balances.Save(new BalanceRule { TankId = t2.Id, AllowanceL = 60, Note = X("Rezervoar miruje, pa je granica uža.", "The tank is idle, so the limit is tighter.") });
        for (var d = 14; d >= 0; d--)
        {
            store.Add(new TankSnapshot { TankId = t2.Id, AtUtc = terminal.ToUtc(today.AddDays(-d).ToDateTime(TimeOnly.MinValue)), LevelMm = Math.Round(level / t2.CapacityL * 12000m, 0), TemperatureC = 16m + d % 3 * 0.4m, Density15 = 835, VolumeL = level, BookedL = 900_000 });
            level -= 85 + (d % 4 - 1.5m) * 8;
        }
        for (var d = 14; d >= 1; d--) balances.Close(today.AddDays(-d));
        // Jedan štampač i dva obaveštenja: dispečer dobija upozorenja, a kupac svoje otpremnice. Adrese su izmišljene (domen example).
        var outbound = sp.GetRequiredService<OutboundService>();
        outbound.Save(new PrinterDevice { Name = X("Pisarnica", "Document desk"), Address = "ipp://printer.example/ipp/print" });
        outbound.Save(new NotificationRule { Name = X("Upozorenja za dispečera", "Alerts for the dispatcher"), Channel = OutboundChannel.Email, Target = "dispatch@terminal.example", Language = X("sr", "en"), Kinds = new() { NotificationKind.BalanceExceeded, NotificationKind.MeterDue, NotificationKind.ErpFailed } }, null);
        outbound.Save(new NotificationRule { Name = X("Otpremnice za kupca", "Delivery notes for the customer"), Channel = OutboundChannel.Email, Target = "orders@customer.example", CompanyId = C("2002").Id, AttachDocuments = true, Language = X("sr", "en"), Kinds = new() { NotificationKind.ShipmentCompleted, NotificationKind.StatementIssued } }, null);
        store.Add(new LoadRequest { Number = "ZU-000001", CompanyId = C("2002").Id, ProductId = product["ED"].Id, Quantity = 24_000, WantedDay = DateOnly.FromDateTime(terminal.ToLocal(now)).AddDays(2), FromOwnStock = true, Reference = "PO-4471", DeliveryAddress = X("Industrijska zona bb", "7 Industrial Estate"), CreatedUtc = now, CreatedBy = X("Portal", "Portal") });

        // Pristan i cevovod: jedan brod vezan i spreman za istovar, drugi najavljen za vez na koji ne staje, i tri serije dizela i benzina.
        var marine = sp.GetRequiredService<MarineService>(); var diesel = T("T1").MaterialId; var petrol = T("T6").MaterialId;
        var north = marine.Save(new Berth { Name = X("Vez 1", "Berth 1"), MaxLengthM = 185, MaxDraftM = 10.5m, MaxDeadweightT = 40_000 });
        var quay = marine.Save(new Berth { Name = X("Vez 2 (barže)", "Berth 2 (barges)"), MaxLengthM = 110, MaxDraftM = 4.2m, MaxDeadweightT = 3_500, MaterialIds = new() { diesel, petrol } });
        marine.Save(new ChecklistTemplate { Name = X("Pretovar broda - primer", "Ship transfer - example"), Purpose = ChecklistPurpose.Vessel, Questions = new()
        {
            new() { Text = X("Brod je dobro vezan i može da isplovi sopstvenim pogonom.", "The ship is securely moored and can leave under its own power.") }, new() { Text = X("Radio-veza između broda i obale je proverena.", "Radio contact between ship and shore has been tested."), RepeatHours = 4 },
            new() { Text = X("Dogovoren je znak za hitno zaustavljanje.", "The emergency stop signal has been agreed.") }, new() { Text = X("Creva i spojevi su pregledani i ne cure.", "Hoses and couplings have been inspected and are not leaking."), RepeatHours = 4 }
        } });
        Vessel V(string name, string number, VesselKind kind, decimal length, decimal draft, decimal dwt) => marine.Save(new Vessel { Name = name, RegistrationNumber = number, Kind = kind, LengthM = length, DraftM = draft, DeadweightT = dwt, InspectionValidUntil = today.AddMonths(5) });
        var tanker = V("MT Aurora", "9074729", VesselKind.Seagoing, 144, 8.6m, 16_000); var barge = V(X("Barža Tisa", "Barge Thames"), "04810001", VesselKind.Barge, 85, 2.9m, 2_400);
        var arrived = marine.Save(new VesselCall { VesselId = tanker.Id, BerthId = north.Id, Voyage = "26-114", Agent = X("Brodski agent (primer)", "Ship agent (example)"), EtaUtc = now.AddHours(-9), PlannedHours = 30, AllowedHours = 24, DemurragePerDay = 18_000, DespatchPerDay = 9_000,
            Cargo = new() { new() { Direction = TransactionDirection.Receipt, MaterialId = T("T2").MaterialId, OwnerId = T("T2").OwnerId, NominatedL15 = 400_000, BillOfLading = "BL-2201", BillL15 = 400_600, BillKg = 334_500 } } });
        marine.Step(arrived.Id, new(VesselStep.Accept, now.AddDays(-1), null, null)); marine.Step(arrived.Id, new(VesselStep.Ready, now.AddHours(-9), null, null)); marine.Step(arrived.Id, new(VesselStep.Berth, now.AddHours(-5), null, null));
        marine.AddStoppage(arrived.Id, new Stoppage { FromUtc = now.AddHours(-4), ToUtc = now.AddHours(-2.5), Party = StoppageParty.Weather, Reason = X("Jak vetar", "Strong wind"), CountsPercent = 50 });
        marine.Save(new VesselCall { VesselId = tanker.Id, BerthId = quay.Id, EtaUtc = now.AddDays(9), AllowedHours = 24, DemurragePerDay = 18_000, Cargo = new() { new() { Direction = TransactionDirection.Receipt, MaterialId = petrol, OwnerId = T("T6").OwnerId, NominatedL15 = 300_000 } } });
        marine.Save(new VesselCall { VesselId = barge.Id, BerthId = quay.Id, EtaUtc = now.AddDays(2), PlannedHours = 10, AllowedHours = 12, DemurragePerDay = 2_500, Cargo = new() { new() { Direction = TransactionDirection.Dispatch, MaterialId = diesel, OwnerId = C("2002").Id, NominatedL15 = 120_000 } } });
        var lines = sp.GetRequiredService<PipelineService>(); var line = lines.Save(new Pipeline { Name = X("Cevovod Sever", "North pipeline"), RateM3h = 250 });
        foreach (var (tank, quantity, hours) in new[] { ("T2", 350_000m, 3), ("T6", 200_000m, 4), ("T2", 500_000m, 30) })
            lines.Save(new PipelineBatch { PipelineId = line.Id, CarrierNumber = $"N-{hours:00}", Direction = TransactionDirection.Receipt, MaterialId = T(tank).MaterialId, OwnerId = T(tank).OwnerId, NominatedL15 = quantity, TankId = T(tank).Id, PlannedUtc = now.AddHours(hours) });

        // Propisi: dozvole (jedna uskoro ističe, jedna nedostaje), pregled cisterne, stope za primer i potvrde o održivosti.
        var permits = sp.GetRequiredService<CredentialService>(); var day = DateOnly.FromDateTime(now);
        var induction = permits.Save(new CredentialType { Name = X("Obuka za ulazak na terminal", "Site induction"), Subject = CredentialSubject.Driver, ValidMonths = 12 });
        var tightness = permits.Save(new CredentialType { Name = X("Ispitivanje nepropusnosti cisterne", "Tank tightness test"), Subject = CredentialSubject.TransportUnit, UnitKinds = new() { TransportUnitKind.Trailer, TransportUnitKind.SemiTrailer }, WarnDays = 45 });
        var insurance = permits.Save(new CredentialType { Name = X("Osiguranje od odgovornosti", "Liability insurance"), Subject = CredentialSubject.Carrier, Blocking = false });
        foreach (var (who, i) in store.Set<Person>().Where(p => p.Type == PersonType.TruckDriver).OrderBy(p => p.Id).ToList().Select((d, i) => (d, i))) permits.Save(new Credential { TypeId = induction.Id, SubjectId = who.Id, IssuedOn = day.AddMonths(i == 1 ? -12 : -3).AddDays(12) });
        foreach (var (trailer, i) in store.Set<TransportUnit>().Where(u => u.Kind == TransportUnitKind.Trailer || u.Kind == TransportUnitKind.SemiTrailer).OrderBy(u => u.Id).ToList().Select((u, i) => (u, i))) permits.Save(new Credential { TypeId = tightness.Id, SubjectId = trailer.Id, Number = $"TT-{100 + i}", ValidUntil = day.AddMonths(4 + i) });
        foreach (var carrier in store.Set<Company>().ToList().Where(c => c.Types.HasFlag(CompanyType.Carrier)).OrderBy(c => c.Id).Skip(1)) permits.Save(new Credential { TypeId = insurance.Id, SubjectId = carrier.Id, Number = $"P-{carrier.Id:000}", ValidUntil = day.AddMonths(7) });
        marine.Save(new ChecklistTemplate { Name = X("Pregled cisterne - primer", "Truck inspection - example"), Purpose = ChecklistPurpose.Truck, Questions = new() { new() { Text = X("Motor je ugašen i ručna kočnica je povučena.", "The engine is off and the parking brake is set.") }, new() { Text = X("Aparati za gašenje su na vozilu i plombirani su.", "Fire extinguishers are on board and sealed.") }, new() { Text = X("Komore su prazne i bez ostataka druge robe.", "Compartments are empty, with no residue of another product.") } } });
        var excise = sp.GetRequiredService<ExciseService>(); foreach (var (p, i) in store.Set<Product>().Where(p => p.State == MasterState.Valid).OrderBy(p => p.Id).ToList().Select((p, i) => (p, i))) excise.Save(new ExciseRate { ProductId = p.Id, FiscalCode = $"DEMO-{i + 1:00}", RatePer1000 = 400 + 50 * (i % 3), ValidFrom = new DateOnly(day.Year - 1, 1, 1) });
        var base7 = store.Get<Material>(diesel); base7.BioKind = BioKind.Fame; base7.BioPercent = 7;
        sp.GetRequiredService<BioService>().Save(new BioLot { Number = "POS-0001", ReceivedOn = day.AddDays(-20), Kind = BioKind.Fame, OwnerId = T("T2").OwnerId, Feedstock = X("Otpadno jestivo ulje", "Used cooking oil"), Country = "AT", Scheme = X("Primer šeme", "Example scheme"), QuantityL15 = 60_000, MjPerL = 33, GhgGPerMj = 14.5m, DoubleCounting = true });
    }
}
