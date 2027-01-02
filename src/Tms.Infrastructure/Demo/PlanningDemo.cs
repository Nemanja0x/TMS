using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkciju: planiranje unapred. Istorija je izmišljena i označena kao uneta spolja, a rokovi isporuke su primeri.</summary>
internal static class PlanningDemo
{
    private const int Days = 120;
    public static void Run(IServiceProvider sp, string language)
    {
        var store = sp.GetRequiredService<ITmsStore>(); var terminal = sp.GetRequiredService<TerminalService>(); var today = DateOnly.FromDateTime(terminal.ToLocal(sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime));
        if (store.Set<PlanningDemandDay>().Any()) return; int? Material(string tank) => store.Set<Tank>().FirstOrDefault(t => t.Name == tank)?.MaterialId;
        // Prosek po danu, kretanje u toku perioda (%) i rok isporuke za svaku robu.
        var goods = new[] { (Id: Material("T1"), Daily: 175_000m, Trend: 8m, Lead: 7, Lot: 500_000m), (Id: Material("T6"), Daily: 65_000m, Trend: 3m, Lead: 5, Lot: 250_000m), (Id: Material("T10"), Daily: 30_000m, Trend: -12m, Lead: 4, Lot: 100_000m) }.Where(g => g.Id is not null).ToList();
        decimal[] week = { 1.10m, 1.05m, 1.08m, 1.12m, 1.30m, 0.85m, 0.50m }; var random = new Random(12);
        for (var i = Days; i >= 1; i--)
        {
            var day = today.AddDays(-i); var lines = goods.Select(g => new PlanningDemandLine { MaterialId = g.Id!.Value, QuantityL = Math.Round(g.Daily * week[((int)day.DayOfWeek + 6) % 7] * (1 + g.Trend / 100m * (Days - i) / Days) * (0.88m + (decimal)random.NextDouble() * 0.24m)) }).ToList();
            store.Add(new PlanningDemandDay { Day = day, Lines = lines, Vehicles = (int)Math.Ceiling(lines.Sum(l => l.QuantityL) / 30_000m), External = true });
        }
        foreach (var g in goods) store.Add(new PlanningSupplyRule { MaterialId = g.Id!.Value, LeadDays = g.Lead, LotL = g.Lot, Note = language == "sr" ? "Primer" : "Example" });
        store.Add(new PlanningSettings { PeoplePerDay = 2, VehiclesPerPerson = 6 });
        sp.GetRequiredService<PlanningService>().Recalculate();
    }
}
