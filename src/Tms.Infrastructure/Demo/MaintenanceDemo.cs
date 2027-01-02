using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Izmišljen primer održavanja: nekoliko komada opreme, pregledi, nalozi, delovi i jedan zahtev za dozvolu. Ništa se ne zatvara, da probni terminal radi.</summary>
internal static class MaintenanceDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        var store = sp.GetRequiredService<ITmsStore>(); var service = sp.GetRequiredService<MaintenanceService>(); var permits = sp.GetRequiredService<PermitService>(); var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        if (store.Set<MaintenanceAsset>().Any()) return; string T(string sr, string en) => language == "sr" ? sr : en;
        service.Save(new MaintenanceSettings { HourlyRate = 25m }); service.AddFromMaster(); var arm = store.Set<Arm>().OrderBy(a => a.Id).FirstOrDefault(); if (arm is null) return; var start = now.AddDays(-400);
        foreach (var a in store.Set<MaintenanceAsset>().ToList()) { a.CreatedUtc = start; a.Manufacturer ??= T("Probni proizvođač", "Sample manufacturer"); }
        MaintenanceAsset Add(AssetKind kind, string name, string location, string serial, params WorkPlace[] affects) { var a = service.Save(new MaintenanceAsset { Kind = kind, Name = name, Location = location, SerialNumber = serial, Manufacturer = T("Probni proizvođač", "Sample manufacturer"), Affects = affects.ToList() }); a.CreatedUtc = start; return a; }
        var place = new WorkPlace { Kind = PlaceKind.Arm, PlaceId = arm.Id };
        var pump = Add(AssetKind.Pump, T("Pumpa P-01", "Pump P-01"), T("Pumpna stanica", "Pump station"), "PP-0101"); var filter = Add(AssetKind.Filter, T("Filter F-01", "Filter F-01"), arm.Name, "FF-0101", place); var compressor = Add(AssetKind.Compressor, T("Kompresor K-01", "Compressor K-01"), T("Tehnička zgrada", "Utility building"), "KK-0101");

        service.Save(new MaintenancePlan { AssetId = filter.Id, Name = T("Zamena uloška filtera", "Replace filter element"), EveryDays = 180, EveryVolumeL = 5_000_000m, LastDoneUtc = now.AddDays(-172), NeedsShutdown = true, Checklist = { T("Uložak je zamenjen", "Element replaced"), T("Poklopac ne propušta", "Cover does not leak") } });
        service.Save(new MaintenancePlan { AssetId = pump.Id, Name = T("Podmazivanje i provera vibracija", "Lubrication and vibration check"), EveryDays = 90, LastDoneUtc = now.AddDays(-97), Checklist = { T("Ležajevi podmazani", "Bearings lubricated"), T("Pumpa radi bez neobičnog zvuka", "Pump runs without unusual noise") } });
        service.Save(new MaintenancePlan { AssetId = compressor.Id, Name = T("Zamena ulja", "Oil change"), EveryDays = 365, LastDoneUtc = now.AddDays(-120), Checklist = { T("Ulje zamenjeno", "Oil replaced") } });
        var seal = service.Save(new SparePart { Name = T("Zaptivka pumpe", "Pump seal"), Code = "ZP-10", Unit = T("kom", "pcs"), Stock = 1, Minimum = 2, UnitPrice = 85m, Shelf = "A-3" }); service.Save(new SparePart { Name = T("Uložak filtera", "Filter element"), Code = "UF-22", Unit = T("kom", "pcs"), Stock = 6, Minimum = 2, UnitPrice = 42m, Shelf = "A-1" });

        // Tri ranija kvara iste pumpe: iz njih nastaje upozorenje da oprema slabi.
        var past = new[] { (Days: 74, Title: T("Curi zaptivka", "Seal leaks"), Hours: 3m), (Days: 41, Title: T("Jaka vibracija", "Strong vibration"), Hours: 2m), (Days: 12, Title: T("Ponovo curi zaptivka", "Seal leaks again"), Hours: 4m) };
        foreach (var p in past)
        {
            var o = service.Open(new(pump.Id, null, null, WorkOrderKind.Fault, p.Title, null, T("Radionica", "Workshop"), null, true)).Order; o.ReportedBy = "Petra Lukić"; o.ReportedUtc = now.AddDays(-p.Days); o.DownFromUtc = o.StartedUtc = o.ReportedUtc; o.DownToUtc = o.ClosedUtc = o.ReportedUtc.AddHours((double)p.Hours + 2); o.ClosedBy = "Ivan Horvat"; o.Status = WorkOrderStatus.Closed; o.HourlyRate = 25m;
            o.Finding = T("Zamenjena zaptivka, pumpa isprobana.", "Seal replaced, pump tested."); o.Entries = new() { new WorkEntry { AtUtc = o.ClosedUtc.Value, By = "Ivan Horvat", Hours = p.Hours } }; o.Parts = new() { new WorkPart { PartId = seal.Id, Name = seal.Name, Quantity = 1, UnitPrice = seal.UnitPrice } };
        }
        var open = service.Open(new(compressor.Id, null, null, WorkOrderKind.Repair, T("Zamena kaiša", "Replace belt"), T("Kaiš je istrošen; kompresor još radi.", "The belt is worn; the compressor still runs."), T("Radionica", "Workshop"), service.Today.AddDays(5), false)).Order; open.ReportedBy = "Ivan Horvat";

        permits.AddExamples(); var type = permits.Types().First(t => t.Kind == WorkPermitKind.Height);
        var permit = permits.Request(new(0, type.Id, null, T("Zamena svetiljke iznad ostrva", "Replace light above the bay"), store.Find<Bay>(arm.BayId)?.Name ?? arm.Name, new() { place }, T("Izvođač Primer d.o.o.", "Sample Contractor Ltd"), "Marko Kovač", now.AddDays(1), now.AddDays(1).AddHours(6), null, null));
        permit.RequestedBy = "Petra Lukić"; permit.RequestedByUserId = null; permit.Events = permit.Events.Select(e => new PermitEvent { AtUtc = e.AtUtc, Status = e.Status, By = "Petra Lukić", ValidToUtc = e.ValidToUtc }).ToList();
    }
}
