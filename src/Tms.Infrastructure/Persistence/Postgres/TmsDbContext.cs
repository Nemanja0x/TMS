using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>
/// Mapiranje domena na PostgreSQL. Svaki agregat je jedna tabela; ugnežđene liste i vrednosni objekti
/// (segmenti naloga, komore, sastav proizvoda, mere rezervoara...) čuvaju se u jsonb kolonama, pa se agregat
/// uvek učitava ceo, kao u memorijskom skladištu. Enum vrednosti se čuvaju kao tekst, vremena kao UTC.
/// </summary>
public class TmsDbContext : DbContext
{
    public TmsDbContext(DbContextOptions<TmsDbContext> options) : base(options) { }

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        foreach (var enumType in typeof(Entity).Assembly.GetTypes().Where(t => t.IsEnum))
            builder.Properties(enumType).HaveConversion(typeof(EnumToStringConverter<>).MakeGenericType(enumType));
        builder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        builder.Properties<decimal>().HavePrecision(18, 3);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        void Map<T>(string table, Action<EntityTypeBuilder<T>>? configure = null) where T : Entity
        {
            var e = model.Entity<T>();
            e.ToTable(table); e.HasKey(x => x.Id);
            configure?.Invoke(e);
        }

        Map<Company>("companies", e => { e.OwnsMany(x => x.Locations, o => o.ToJson()); e.HasIndex(x => x.ExternalId); });
        Map<Material>("materials");
        Map<Product>("products", e => e.OwnsMany(x => x.Components, o => o.ToJson()));
        Map<Person>("persons");
        Map<TransportUnit>("transport_units", e => { e.OwnsMany(x => x.Compartments, o => o.ToJson()); e.HasIndex(x => x.TagSerial); e.HasIndex(x => x.RegistrationNumber).IsUnique(); });
        Map<Consist>("consists", e => e.OwnsMany(x => x.Wagons, o => o.ToJson()));
        Map<Vehicle>("vehicles", e => e.HasIndex(x => x.TruckId));
        Map<Tank>("tanks");
        Map<Bay>("bays");
        Map<Arm>("arms", e => { e.OwnsMany(x => x.Tanks, o => o.ToJson()); e.HasIndex(x => x.BayId); });
        Map<Order>("orders", e => e.HasIndex(x => x.ExternalId));
        Map<Shipment>("shipments", e =>
        {
            e.OwnsMany(x => x.Segments, o => o.ToJson());
            e.OwnsOne(x => x.StartMeasurement, o => o.ToJson()); e.OwnsOne(x => x.EndMeasurement, o => o.ToJson());
            e.HasIndex(x => new { x.Type, x.Status }); e.HasIndex(x => x.ExternalId); e.HasIndex(x => x.VehicleId);
            e.HasIndex(x => x.OrderIds).HasMethod("gin");
        });
        Map<Transaction>("transactions", e =>
        {
            e.OwnsMany(x => x.Draws, o => o.ToJson()); e.OwnsMany(x => x.Unassigned, o => o.ToJson());
            e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.Reference); e.HasIndex(x => x.PendingAssignment);
        });
        Map<Sublot>("sublots", e => e.HasIndex(x => x.TankId));
        Map<StockAdjustment>("stock_adjustments");
        Map<QueueEntry>("queue_entries", e => { e.OwnsMany(x => x.Plan, o => o.ToJson()); e.HasIndex(x => x.Status); e.HasIndex(x => x.ShipmentId); });
        Map<QueueSettings>("queue_settings");
        Map<LogEntry>("log_entries", e => { e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.AtUtc); });
        Map<Document>("documents", e => e.HasIndex(x => x.ShipmentId));
        Map<ErpPosting>("erp_postings", e => { e.HasIndex(x => new { x.Status, x.NextAttemptUtc }); e.HasIndex(x => x.ShipmentId); });
        Map<MeterAuthorization>("meter_authorizations", e => { e.HasIndex(x => x.Open); e.HasIndex(x => x.Reference); });
        Map<Role>("roles");
        Map<User>("users", e => e.HasIndex(x => x.Username).IsUnique());
        Map<TankTransfer>("tank_transfers", e =>
        {
            e.OwnsOne(x => x.SourceStart, o => o.ToJson()); e.OwnsOne(x => x.SourceEnd, o => o.ToJson());
            e.OwnsOne(x => x.DestinationStart, o => o.ToJson()); e.OwnsOne(x => x.DestinationEnd, o => o.ToJson());
        });
        Map<AdditiveReceipt>("additive_receipts", e => { e.OwnsOne(x => x.Start, o => o.ToJson()); e.OwnsOne(x => x.End, o => o.ToJson()); });
    }
}

/// <summary>PostgreSQL kolona "timestamp with time zone" prima samo UTC; vreme bez oznake zone tumači se kao UTC.</summary>
public class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter() : base(
        v => v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
}

/// <summary>Koristi ga alat "dotnet ef" pri pravljenju migracija. Adresa baze se čita iz TMS_DESIGN_POSTGRES.</summary>
public class TmsDbContextFactory : IDesignTimeDbContextFactory<TmsDbContext>
{
    public TmsDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("TMS_DESIGN_POSTGRES") ?? "Host=localhost;Database=tms_design;Username=postgres;Password=postgres";
        return new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options);
    }
}
