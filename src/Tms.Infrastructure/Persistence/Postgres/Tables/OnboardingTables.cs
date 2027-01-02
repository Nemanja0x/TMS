using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: brzo postavljanje i obuka.</summary>
internal static class OnboardingTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<SetupSkip>("setup_skips", e => e.HasIndex(x => x.Key));
        model.Map<LegacyMovement>("legacy_movements", e => e.HasIndex(x => x.Day));
        model.Map<CutoverConfirmation>("cutover_confirmations", e => e.HasIndex(x => x.Key));
        model.Map<TrainingRun>("training_runs", e => { e.OwnsMany(x => x.Steps, o => o.ToJson()); e.HasIndex(x => x.UserId); e.HasIndex(x => x.Status); });
    }
}
