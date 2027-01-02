using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: mešanje i druge vrste robe.</summary>
internal static class BlendingTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<BlendSettings>("blend_settings");
        model.Map<BlendPropertyRule>("blend_property_rules", e => e.OwnsMany(x => x.Points, o => { o.ToJson(); o.Property(p => p.Value).HasPrecision(18, 6); o.Property(p => p.Index).HasPrecision(18, 6); }));
        model.Map<BlendFormula>("blend_formulas", e => { e.OwnsMany(x => x.Parts, o => o.ToJson()); e.HasIndex(x => x.MaterialId); });
        model.Map<BlendOrder>("blend_orders", e => { e.OwnsMany(x => x.Components, o => o.ToJson()); e.OwnsMany(x => x.Estimates, o => o.ToJson()); e.HasIndex(x => new { x.TankId, x.Status }); });
        model.Map<GoodsConversion>("goods_conversions", e => e.HasIndex(x => new { x.TargetTankId, x.Status }));
        model.Map<CompatibilityRule>("compatibility_rules", e => e.HasIndex(x => new { x.PreviousMaterialId, x.NextMaterialId }));
        model.Map<TankChangeover>("tank_changeovers", e => { e.OwnsMany(x => x.Steps, o => o.ToJson()); e.HasIndex(x => new { x.TankId, x.Status }); });
        model.Map<CargoDeclaration>("cargo_declarations", e => e.HasIndex(x => new { x.UnitId, x.CompartmentNo }));
        model.Map<GoodsProfile>("goods_profiles", e => e.HasIndex(x => x.MaterialId).IsUnique());
        model.Map<TankConditionReading>("tank_condition_readings", e => e.HasIndex(x => x.TankId));
        model.Map<LineReading>("line_readings", e => { e.OwnsMany(x => x.Parts, o => o.ToJson()); e.HasIndex(x => x.TransactionId).IsUnique(); });
        model.Map<VapourFactor>("vapour_factors", e => e.HasIndex(x => x.MaterialId).IsUnique());
        model.Map<VapourRun>("vapour_runs", e => e.HasIndex(x => new { x.Unit, x.FromUtc }));
    }
}
