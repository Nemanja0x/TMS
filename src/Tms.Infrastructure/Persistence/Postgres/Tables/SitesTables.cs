using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: više terminala i bezbednost za velike kupce.</summary>
internal static class SitesTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<UserFactor>("sites_user_factors", e => e.HasIndex(x => x.UserId).IsUnique());
        model.Map<CompanyIdentity>("sites_company_identities", e => { e.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique(); e.HasIndex(x => x.UserId); });
        model.Map<SecuritySettings>("sites_security_settings", e => e.OwnsMany(x => x.Groups, o => o.ToJson()));
        model.Map<ApprovalRequest>("sites_approvals", e => { e.OwnsMany(x => x.Changes, o => o.ToJson()); e.HasIndex(x => x.Status); });
        model.Map<DeviceKeySeen>("sites_device_keys");
        model.Map<AuditSeal>("sites_audit_seals", e => e.HasIndex(x => x.EntryId).IsUnique());
        model.Map<SiteReport>("sites_reports", e => { e.OwnsMany(x => x.Goods, o => o.ToJson()); e.HasIndex(x => x.Site).IsUnique(); });
        model.Map<SiteRules>("sites_rules");
        model.Map<SiteReroute>("sites_reroutes", e => e.HasIndex(x => x.Status));
    }
}
