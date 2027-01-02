using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: vozač na telefonu i utovar bez posade.</summary>
internal static class DriverAppTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<DriverLink>("driver_links", e => { e.HasIndex(x => x.TokenHash).IsUnique(); e.HasIndex(x => x.ShipmentId); });
        model.Map<DriverAppSettings>("driver_app_settings");
        model.Map<SafetyAcknowledgement>("safety_acknowledgements", e => e.HasIndex(x => x.ShipmentId));
        model.Map<DocumentSeal>("document_seals", e => { e.HasIndex(x => x.Code).IsUnique(); e.HasIndex(x => x.DocumentId); });
        model.Map<DocumentSignature>("document_signatures", e => e.HasIndex(x => x.ShipmentId));
        model.Map<TankerLoadLimit>("tanker_load_limits", e => { e.OwnsMany(x => x.Positions, o => o.ToJson()); e.HasIndex(x => x.UnitId).IsUnique(); });
        model.Map<CargoMixBan>("cargo_mix_bans");
        model.Map<UnattendedPlan>("unattended_plans");
        model.Map<UnattendedAlert>("unattended_alerts", e => e.HasIndex(x => x.ShipmentId));
    }
}
