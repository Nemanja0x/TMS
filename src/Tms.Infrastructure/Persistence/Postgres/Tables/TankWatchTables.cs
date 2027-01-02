using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: nadzor rezervoara i alarmi.</summary>
internal static class TankWatchTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<TankLimits>("tank_limits", e => e.HasIndex(x => x.TankId).IsUnique());
        model.Map<TankWatchSettings>("tank_watch_settings", e => e.OwnsMany(x => x.Priorities, o => o.ToJson()));
        model.Map<TankAlarm>("tank_alarms", e => { e.HasIndex(x => x.RaisedUtc); e.HasIndex(x => new { x.TankId, x.ClearedUtc }); });
        model.Map<OverfillTest>("overfill_tests", e => e.HasIndex(x => x.TankId));
    }
}
