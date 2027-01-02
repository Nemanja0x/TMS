using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele funkcije „Održavanje i dozvole za rad“.</summary>
internal static class MaintenanceTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<MaintenanceAsset>("maintenance_assets", e => { e.OwnsMany(x => x.Affects, o => o.ToJson()); e.HasIndex(x => new { x.Kind, x.TargetId }); });
        model.Map<MaintenancePlan>("maintenance_plans", e => e.HasIndex(x => x.AssetId));
        model.Map<WorkOrder>("work_orders", e =>
        {
            e.OwnsMany(x => x.Entries, o => o.ToJson()); e.OwnsMany(x => x.Parts, o => o.ToJson()); e.OwnsMany(x => x.Checks, o => o.ToJson());
            e.Ignore(x => x.IsOpen); e.Ignore(x => x.Hours); e.HasIndex(x => x.Number).IsUnique(); e.HasIndex(x => x.Status); e.HasIndex(x => x.AssetId);
        });
        model.Map<SparePart>("spare_parts");
        model.Map<EquipmentClosure>("equipment_closures", e => e.HasIndex(x => x.ReleasedUtc));
        model.Map<WeaknessDecision>("weakness_decisions", e => e.HasIndex(x => x.SignalKey));
        model.Map<MaintenanceSettings>("maintenance_settings");
        model.Map<WorkPermitType>("work_permit_types", e => e.OwnsMany(x => x.GasLimits, o => o.ToJson()));
        model.Map<WorkPermit>("work_permits", e =>
        {
            e.OwnsMany(x => x.Places, o => o.ToJson()); e.OwnsMany(x => x.Measures, o => o.ToJson()); e.OwnsMany(x => x.Gas, o => o.ToJson()); e.OwnsMany(x => x.Isolations, o => o.ToJson()); e.OwnsMany(x => x.Events, o => o.ToJson());
            e.Ignore(x => x.IsOpen); e.HasIndex(x => x.Number).IsUnique(); e.HasIndex(x => x.Status);
        });
    }
}
