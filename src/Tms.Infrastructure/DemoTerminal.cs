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
    }
}
