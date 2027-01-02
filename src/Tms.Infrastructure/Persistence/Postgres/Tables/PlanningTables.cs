using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: planiranje unapred.</summary>
internal static class PlanningTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<PlanningSettings>("planning_settings");
        model.Map<PlanningSupplyRule>("planning_supply_rules", e => e.HasIndex(x => x.MaterialId).IsUnique());
        model.Map<PlanningDemandDay>("planning_demand_days", e => { e.OwnsMany(x => x.Lines, o => o.ToJson()); e.HasIndex(x => x.Day).IsUnique(); });
        model.Map<PlanningForecastDay>("planning_forecast_days", e => { e.OwnsMany(x => x.Made, o => o.ToJson()); e.HasIndex(x => new { x.MaterialId, x.Day }).IsUnique(); });
        model.Map<PlanningRun>("planning_runs");
        model.Map<PlanningDayPlan>("planning_day_plans", e => { e.OwnsMany(x => x.Tasks, o => o.ToJson()); e.HasIndex(x => x.Day).IsUnique(); });
    }
}
