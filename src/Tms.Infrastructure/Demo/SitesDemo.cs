using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkciju: više terminala i bezbednost za velike kupce.</summary>
internal static class SitesDemo
{
    /// <summary>Dva izmišljena terminala koja se „javljaju“ centru i jedan nalog za koji na prvom nema robe. Označeni su kao primer i ne šalju se nikome.</summary>
    public static void Run(IServiceProvider sp, string language)
    {
        var store = sp.GetRequiredService<ITmsStore>(); if (store.Set<CenterSite>().Any()) return; var now = sp.GetRequiredService<Journal>().Now; var en = language == "en";
        var products = store.Set<Product>().OrderBy(p => p.Id).Take(2).ToList(); if (products.Count < 2) return;
        string Code(Product p) => string.IsNullOrWhiteSpace(p.Code) ? p.Name : p.Code; List<SiteGoods> Goods(decimal first, decimal second) => new() { new() { Code = Code(products[0]), Name = products[0].Name, AvailableL15 = first }, new() { Code = Code(products[1]), Name = products[1].Name, AvailableL15 = second } };
        List<CenterTank> Tanks(decimal first, decimal second) => new() { new() { Name = "R1", Material = products[0].Name, VolumeL = first, CapacityL = 2_000_000 }, new() { Name = "R2", Material = products[1].Name, VolumeL = second, CapacityL = 1_500_000 } };
        store.Add(new CenterSite { Code = "primer-ravnica", Name = en ? "Ravnica (example)" : "Ravnica (primer)", LastSeenUtc = now, OpenShipments = 9, InQueue = 6, LoadsToday = 14, LoadedTodayL15 = 412_000, Tanks = Tanks(96_000, 640_000) });
        store.Add(new CenterSite { Code = "primer-jezero", Name = en ? "Jezero (example)" : "Jezero (primer)", LastSeenUtc = now, OpenShipments = 4, InQueue = 1, LoadsToday = 11, LoadedTodayL15 = 335_000, Tanks = Tanks(1_240_000, 880_000) });
        store.Add(new SiteReport { Site = "primer-ravnica", AtUtc = now, Demo = true, Days = 7, Loads = 96, LoadMinutes = 47, PumpMinutes = 27, LoadL15 = 29_500, Interrupted = 5, Waits = 94, WaitMinutes = 52, Bays = 2, AtBays = 2, LossDays = 7, LossL = -5_400, ThroughputL = 2_832_000, LossCause = LossCause.Meter, LossCauseL = -3_600, ProblemsNow = 1, ProblemsToday = 2, Goods = Goods(18_000, 410_000) });
        store.Add(new SiteReport { Site = "primer-jezero", AtUtc = now, Demo = true, Days = 7, Loads = 78, LoadMinutes = 33, PumpMinutes = 25, LoadL15 = 30_200, Interrupted = 1, Waits = 78, WaitMinutes = 18, Bays = 3, AtBays = 1, LossDays = 6, UnmeasuredDays = 1, LossL = -1_100, ThroughputL = 2_356_000, LossCause = LossCause.Evaporation, LossCauseL = -700, ProblemsToday = 1, Goods = Goods(1_050_000, 720_000) });
        var order = new ErpLoadingOrder("PRIMER-4711", false, "PREVOZ-1", "BG 001-AA", null, now.Date.AddDays(7), new() { new("PRIMER-P-88", "KUPAC-1", null, null, Code(products[0]), 28_000, 1, false) });
        store.Add(new CenterOrder { Key = "primer-4711", Site = "primer-ravnica", ShipmentNumber = order.ShipmentNumber, Payload = JsonSerializer.Serialize(order, CenterOutbox.Json), CreatedUtc = now.AddHours(-2) });
    }
}
