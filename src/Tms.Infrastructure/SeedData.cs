using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>
/// Izmišljen terminal za prikaz i probu: šest vrsta uređaja, četiri vozila, naloge za drum i železnicu. Nazivi i osobe ne postoje.
/// Raspored opreme je isti na oba jezika, pa se na njega oslanjaju i testovi i probni OPC UA server (tools/Tms.PlantEmulator).
/// </summary>
public static class SeedData
{
    public static void Run(IServiceProvider sp, string language = "sr")
    {
        string X(string sr, string en) => language == "sr" ? sr : en;
        var master = sp.GetRequiredService<MasterDataService>(); var orders = sp.GetRequiredService<OrderService>();
        var shipments = sp.GetRequiredService<ShipmentService>(); var stock = sp.GetRequiredService<StockService>(); var store = sp.GetRequiredService<ITmsStore>();
        var now = DateTime.UtcNow;

        Company C(string name, CompanyType types, string ext, int? priority = null, params (string, string)[] locations) =>
            master.Save(new Company { Name = name, Types = types, ExternalId = ext, Priority = priority, Locations = locations.Select(l => new CompanyLocation { Name = l.Item1, Address = l.Item2 }).ToList() });
        var nis = C(X("Naftni terminal a.d.", "Harbour Terminals Ltd"), CompanyType.Internal | CompanyType.Supplier | CompanyType.Customer, "1000");
        var retail = C(X("Maloprodaja - benzinske stanice", "Retail - filling stations"), CompanyType.Customer | CompanyType.Receiver, "2001", null, (X("Stanica 1", "Station 1"), X("Glavna ulica 12", "12 Main Street")), (X("Stanica 2", "Station 2"), X("Obilaznica 40", "40 Ring Road")));
        var jug = C(X("Jug Petrol d.o.o.", "Southgate Petroleum Ltd"), CompanyType.Customer, "2002");
        var vip = C(X("VIP kupac d.o.o.", "Embassy Fuel Supply"), CompanyType.Customer, "2003", 1);
        var morava = C(X("Transport Morava d.o.o.", "Riverside Haulage Ltd"), CompanyType.Carrier, "3001");
        var cisterne = C(X("Cisterne Jug d.o.o.", "Northline Tankers Ltd"), CompanyType.Carrier, "3002");
        var bio = C(X("Bio Energija d.o.o.", "Greenfield Biofuels Ltd"), CompanyType.Supplier, "4001");

        Material M(string name, string code, MaterialGroup group, decimal density) => master.Save(new Material { Name = name, Code = code, OwnerId = nis.Id, Group = group, Density15 = density });
        var mEd = M(X("Dizel ED (bazni)", "Diesel base stock"), "M-ED", MaterialGroup.Diesel, 835); var mBmb = M(X("Benzin BMB-95 (bazni)", "Petrol 95 base stock"), "M-BMB95", MaterialGroup.Gasoline, 745);
        var mEel = M(X("Gasno ulje EEL", "Heating oil EL"), "M-EEL", MaterialGroup.HeatingOil, 840); var mJet = M(X("Mlazno gorivo JET A-1", "Jet A-1 fuel"), "M-JET", MaterialGroup.JetFuel, 795);
        var mFame = M("FAME", "M-FAME", MaterialGroup.Biocomponent, 883); var mEth = M(X("Etanol", "Ethanol"), "M-ETOH", MaterialGroup.Biocomponent, 794);
        var mAdd = M(X("Aditiv za dizel", "Diesel additive"), "M-ADD", MaterialGroup.Additive, 900); var mAdb = M(X("Aditiv za benzin", "Petrol additive"), "M-ADB", MaterialGroup.Additive, 880);
        var mNma = M(X("Marker NM-A", "Marker A"), "M-NMA", MaterialGroup.Marker, 950); var mNmb = M(X("Marker NM-B", "Marker B"), "M-NMB", MaterialGroup.Marker, 950);

        Product P(string name, string code, int recipe, Material main, Material? additive, decimal dosage) => master.Save(new Product
        {
            Name = name, Code = code, OwnerId = nis.Id, Density15 = main.Density15, RecipeNumber = recipe,
            Components = new[] { new ProductComponent { MaterialId = main.Id, Percent = 100 } }
                .Concat(additive is null ? Array.Empty<ProductComponent>() : new[] { new ProductComponent { MaterialId = additive.Id, IsAdditive = true, DosageMlPerM3 = dosage } }).ToList()
        });
        var pEd = P(X("Evro dizel (ED)", "Diesel EN 590"), "ED", 1, mEd, mAdd, 300); var pBmb = P(X("Evro premijum BMB-95", "Petrol 95 EN 228"), "BMB95", 2, mBmb, mAdb, 400);
        var pEel = P(X("Gasno ulje EEL", "Heating oil EL"), "EEL", 3, mEel, mNma, 50); var pJet = P("JET A-1", "JET", 4, mJet, null, 0);

        var tanks = new Dictionary<string, Tank>();
        void T(string name, Material m, decimal capacity, decimal initial)
        {
            var t = master.Save(new Tank { Name = name, MaterialId = m.Id, OwnerId = nis.Id, CapacityL = capacity });
            tanks[name] = t;
            if (initial > 0) stock.CreateSublot(t, initial, X("Početno stanje", "Opening stock"));
        }
        var main = new (Material, decimal)[] { (mEd, 1_200_000), (mEd, 900_000), (mEd, 0), (mEd, 0), (mEd, 0), (mBmb, 800_000), (mBmb, 400_000), (mBmb, 0), (mBmb, 0),
            (mEel, 300_000), (mEel, 0), (mJet, 250_000), (mFame, 60_000), (mEth, 40_000) };
        for (var i = 0; i < main.Length; i++) T($"T{i + 1}", main[i].Item1, 5_000_000, main[i].Item2);
        for (var i = 1; i <= 4; i++) T($"ADB{i}", mAdb, 20_000, i == 1 ? 5_000 : 0);
        for (var i = 1; i <= 4; i++) T($"ADD{i}", mAdd, 20_000, i == 1 ? 5_000 : 0);
        T("M1", mNma, 5_000, 2_000); T("M2", mNmb, 5_000, 0);

        Bay B(string name, string station, BayKind kind) => master.Save(new Bay { Name = name, Station = station, Kind = kind, QueueEnabled = kind == BayKind.TruckLoading, MaxVehicles = 1 });
        List<TankAssignment> Assign(Product p) => p.Components.Select(c => new TankAssignment
        {
            MaterialId = c.MaterialId,
            TankId = (c.MaterialId == mEd.Id ? tanks["T1"] : c.MaterialId == mBmb.Id ? tanks["T6"] : c.MaterialId == mEel.Id ? tanks["T10"] : c.MaterialId == mJet.Id ? tanks["T12"]
                : c.MaterialId == mAdd.Id ? tanks["ADD1"] : c.MaterialId == mAdb.Id ? tanks["ADB1"] : tanks["M1"]).Id
        }).ToList();
        void Island(string name, FillType fill, params Product[] products)
        {
            var bay = B(name, "LS1", BayKind.TruckLoading);
            for (var i = 0; i < products.Length; i++)
                master.Save(new Arm { Name = $"FKIC {name}-{i + 1}", BayId = bay.Id, Fill = fill, MeteringSystem = $"MS-{name}-{i + 1}", ProductId = products[i].Id, Tanks = Assign(products[i]) });
        }
        Island("A1L", FillType.Top, pEd, pEd, pBmb, pEel);
        Island("A1D", FillType.Bottom, pEd, pEd, pBmb, pBmb);
        Island("A2", FillType.Bottom, pEd, pEd, pEel, pBmb);
        Island("A3", FillType.Bottom, pEd, pEd, pBmb, pJet);
        var bayB = B("B", "ULS1", BayKind.TruckUnloading);
        master.Save(new Arm { Name = "FQIC-B1", BayId = bayB.Id, Fill = FillType.Hose, MeteringSystem = "MS-B1", MaterialId = mFame.Id });
        master.Save(new Arm { Name = "FQIC-B2", BayId = bayB.Id, Fill = FillType.Hose, MeteringSystem = "MS-B2", MaterialId = mEth.Id });
        var bayAc = B(X("Istovar AC", "Truck unloading"), "RLS1", BayKind.TruckUnloading);
        master.Save(new Arm { Name = "FC-AC-1", BayId = bayAc.Id, Fill = FillType.Hose, MeteringSystem = "MS-VP-1" });

        Person D(string first, string last, Company carrier, string pin, DateTime adr) => master.Save(new Person { FirstName = first, LastName = last, CarrierId = carrier.Id, Type = PersonType.TruckDriver, AdrValidUntil = adr }, pin);
        var marko = D(X("Marko", "Mark"), X("Petrović", "Peterson"), morava, "1234", now.AddYears(1)); var jovan = D(X("Jovan", "John"), X("Ilić", "Ellis"), cisterne, "4321", now.AddMonths(6));
        var dragan = D(X("Dragan", "Daniel"), X("Simić", "Simmons"), morava, "1111", now.AddDays(-10));

        Vehicle V(string reg, Company carrier, string tag, bool top, bool bottom, params decimal[] compartments)
        {
            var unit = master.Save(new TransportUnit
            {
                Name = X($"Cisterna {reg}", $"Tanker {reg}"), CarrierId = carrier.Id, RegistrationNumber = reg, Kind = TransportUnitKind.Truck, TareKg = 14_000, GrossKg = 40_000, TopLoading = top, BottomLoading = bottom,
                AdrValidUntil = now.AddYears(1), TagSerial = tag, Compartments = compartments.Select((c, i) => new Compartment { Number = i + 1, CapacityL = c }).ToList()
            });
            return master.Save(new Vehicle { CarrierId = carrier.Id, TruckId = unit.Id });
        }
        var v1 = V(X("NI 123-AA", "TK 123-AA"), morava, "TAG-1001", true, true, 8000, 8000, 6000, 8000);
        var v2 = V(X("NI 456-BB", "TK 456-BB"), cisterne, "TAG-1002", false, true, 10000, 10000, 10000);
        var v3 = V(X("NI 789-CC", "TK 789-CC"), morava, "TAG-1003", true, false, 9000, 9000);
        var v4 = V(X("BG 321-DD", "TK 321-DD"), cisterne, "TAG-1004", true, true, 30000);

        Order SO(string ext, Company customer, Product p, decimal qty, bool exact = false, string? address = null) => orders.Save(new Order
            { Type = OrderType.Sales, ExternalId = ext, PartnerId = customer.Id, ProductId = p.Id, Quantity = qty, ExactQuantity = exact, DeliveryAddress = address, ReceiverId = customer == retail ? retail.Id : null });
        var o1 = SO("SO-9001", retail, pEd, 8000, false, X("Glavna ulica 12", "12 Main Street")); var o2 = SO("SO-9002", jug, pEd, 5000); var o3 = SO("SO-9003", vip, pEd, 3000, true);
        var o4 = SO("SO-9004", retail, pBmb, 6000, false, X("Obilaznica 40", "40 Ring Road")); var o5 = SO("SO-9005", jug, pBmb, 10000); var o6 = SO("SO-9006", jug, pEel, 10000); var o7 = SO("SO-9007", jug, pEd, 9000);

        Segment S(int compartment, Order o) => new() { CompartmentNo = compartment, OrderId = o.Id, OrderedQuantity = o.Quantity };
        shipments.Create(new Shipment { Type = ShipmentType.TruckLoading, ExternalId = "SAP-70001", CarrierId = morava.Id, VehicleId = v1.Id, DriverId = marko.Id, Segments = { S(1, o1), S(2, o2), S(2, o3), S(3, o4) } });
        shipments.Create(new Shipment { Type = ShipmentType.TruckLoading, ExternalId = "SAP-70002", CarrierId = cisterne.Id, VehicleId = v2.Id, DriverId = jovan.Id, Segments = { S(1, o5), S(2, o6) } });
        shipments.Create(new Shipment { Type = ShipmentType.TruckLoading, ExternalId = "SAP-70003", CarrierId = morava.Id, VehicleId = v3.Id, DriverId = dragan.Id, Segments = { S(1, o7) } });

        var po = orders.Save(new Order { Type = OrderType.Purchase, ExternalId = "PO-5001", PartnerId = bio.Id, MaterialId = mFame.Id, Quantity = 28000, InternalProcurement = true });
        shipments.Create(new Shipment
        {
            Type = ShipmentType.TruckReceipt, ExternalId = "SAP-80001", SupplierDocumentNumber = "OTP-55871", SupplierDocumentDate = now.Date, CarrierId = cisterne.Id, VehicleId = v4.Id, DriverId = jovan.Id,
            Segments = { new Segment { CompartmentNo = 1, OrderId = po.Id, OrderedQuantity = 28000, DeclaredMassKg = 24724, DeclaredDensity = 883, TankId = tanks["T13"].Id } }
        });
        // ----- Železnica: vagon pretakalište, kompozicije i dva demo naloga -----
        var rail = sp.GetRequiredService<RailService>();
        var zeleznica = C(X("Železnički prevoznik d.o.o.", "Continental Rail Freight"), CompanyType.Carrier, "3003");
        var bayRailOut = B(X("VP utovar", "Rail loading"), "RLS1", BayKind.RailLoading);
        foreach (var (suffix, p) in new[] { ("D", pEd), ("B", pBmb), ("E", pEel), ("M", pJet) })
            master.Save(new Arm { Name = $"FKIC-VP-{suffix}", BayId = bayRailOut.Id, Fill = FillType.Top, MeteringSystem = $"MS-VP-{suffix}", ProductId = p.Id, Tanks = Assign(p) });
        var bayRailIn = B(X("VP istovar", "Rail unloading"), "RLS1", BayKind.RailUnloading);
        foreach (var (n, m) in new[] { (1, mEd), (2, mBmb), (3, mEel), (5, mJet) })
            master.Save(new Arm { Name = $"FC-VP-{n}", BayId = bayRailIn.Id, Fill = FillType.Hose, MeteringSystem = $"MS-VP-{n}", MaterialId = m.Id });
        TransportUnit Rail(string reg, TransportUnitKind kind, decimal tare) => master.Save(new TransportUnit
        {
            Name = kind == TransportUnitKind.Locomotive ? X($"Lokomotiva {reg}", $"Locomotive {reg}") : X($"Vagon cisterna {reg}", $"Tank wagon {reg}"), CarrierId = zeleznica.Id, RegistrationNumber = reg, Kind = kind, TareKg = tare, GrossKg = kind == TransportUnitKind.Locomotive ? 120_000 : 90_000,
            AdrValidUntil = now.AddYears(1), Compartments = kind == TransportUnitKind.Wagon ? new() { new Compartment { Number = 1, CapacityL = 75_000 } } : new()
        });
        var loco1 = Rail("661-101", TransportUnitKind.Locomotive, 108_000); var loco2 = Rail("661-102", TransportUnitKind.Locomotive, 108_000);
        var wagons = new[] { "33 72 7840 001-1", "33 72 7840 002-9", "33 72 7840 003-7", "33 72 7840 004-5", "33 72 7840 005-2" }.Select((r, i) => Rail(r, TransportUnitKind.Wagon, 23_500 + i * 60)).ToList();
        Consist K(string name, TransportUnit loco, params TransportUnit[] units) => master.Save(new Consist { Name = name, CarrierId = zeleznica.Id, LocomotiveId = loco.Id, Wagons = units.Select((u, i) => new ConsistWagon { Sequence = i + 1, UnitId = u.Id }).ToList() });
        var inbound = K(X("Kompozicija - prijem", "Inbound train"), loco1, wagons[0], wagons[1], wagons[2]); var outbound = K(X("Kompozicija - otprema", "Outbound train"), loco2, wagons[3], wagons[4]);
        var poRail = orders.Save(new Order { Type = OrderType.Purchase, SubType = TransportMode.Rail, ExternalId = "PO-6001", PartnerId = nis.Id, MaterialId = mEd.Id, Quantity = 180_000, InternalProcurement = true });
        rail.Create(new Shipment
        {
            Type = ShipmentType.RailReceipt, ExternalId = "SAP-81001", SupplierDocumentNumber = "RNP-204417", SupplierDocumentDate = now.Date, ConsistId = inbound.Id,
            Segments = wagons.Take(3).Select(w => new Segment { WagonId = w.Id, OrderId = poRail.Id, OrderedQuantity = 60_000, DeclaredMassKg = 50_100, DeclaredGrossKg = w.TareKg + 50_100, DeclaredTareKg = w.TareKg, DeclaredDensity = 835, TankId = tanks["T2"].Id }).ToList()
        });
        var soRail = orders.Save(new Order { Type = OrderType.Sales, SubType = TransportMode.Rail, ExternalId = "SO-9101", PartnerId = jug.Id, ProductId = pBmb.Id, Quantity = 120_000 });
        rail.Create(new Shipment { Type = ShipmentType.RailLoading, ExternalId = "SAP-71001", ConsistId = outbound.Id, Segments = wagons.Skip(3).Select(w => new Segment { WagonId = w.Id, OrderId = soRail.Id, OrderedQuantity = 60_000 }).ToList() });

        store.Add(new QueueSettings());
        store.Add(new LogEntry { AtUtc = now, Category = LogCategory.System, Message = X("Učitan izmišljen terminal za prikaz.", "Učitan izmišljen terminal za prikaz.") });
    }
}
