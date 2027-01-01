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
            // Verzija je i uslov izmene u bazi: red koji je u međuvremenu promenio neko drugi se ne prepisuje.
            e.Property(x => x.Version).IsConcurrencyToken();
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
            e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.Reference); e.HasIndex(x => x.PendingAssignment); e.HasIndex(x => x.EndedUtc);
        });
        Map<Sublot>("sublots", e => { e.HasIndex(x => x.TankId); e.HasIndex(x => x.CreatedUtc); });
        Map<StockAdjustment>("stock_adjustments");
        Map<QueueEntry>("queue_entries", e => { e.OwnsMany(x => x.Plan, o => o.ToJson()); e.HasIndex(x => x.Status); e.HasIndex(x => x.ShipmentId); });
        Map<QueueSettings>("queue_settings");
        Map<LogEntry>("log_entries", e => { e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.AtUtc); });
        Map<Document>("documents", e => e.HasIndex(x => x.ShipmentId));
        Map<ErpPosting>("erp_postings", e => { e.HasIndex(x => new { x.Status, x.NextAttemptUtc }); e.HasIndex(x => x.ShipmentId); });
        Map<MeterAuthorization>("meter_authorizations", e => { e.HasIndex(x => x.Open); e.HasIndex(x => x.Reference); });
        Map<Role>("roles");
        Map<User>("users", e => { e.HasIndex(x => x.Username).IsUnique(); e.HasIndex(x => x.CardSerial).IsUnique(); });
        Map<NotificationRule>("notification_rules"); Map<PrinterDevice>("printers");
        Map<OutboundMessage>("outbound_messages", e => { e.HasIndex(x => new { x.Status, x.NextAttemptUtc }); e.HasIndex(x => new { x.RuleId, x.Once }); });
        Map<TankTransfer>("tank_transfers", e =>
        {
            e.OwnsOne(x => x.SourceStart, o => o.ToJson()); e.OwnsOne(x => x.SourceEnd, o => o.ToJson());
            e.OwnsOne(x => x.DestinationStart, o => o.ToJson()); e.OwnsOne(x => x.DestinationEnd, o => o.ToJson());
        });
        Map<AdditiveReceipt>("additive_receipts", e => { e.OwnsOne(x => x.Start, o => o.ToJson()); e.OwnsOne(x => x.End, o => o.ToJson()); });
        Map<AuditEntry>("audit_entries", e => { e.OwnsMany(x => x.Changes, o => o.ToJson()); e.HasIndex(x => new { x.EntityType, x.EntityId }); e.HasIndex(x => x.AtUtc); e.HasIndex(x => x.UserId); });
        Map<SignInEvent>("sign_in_events", e => { e.HasIndex(x => new { x.UserId, x.AtUtc }); e.HasIndex(x => x.AtUtc); e.HasIndex(x => x.Username); });
        Map<TankSnapshot>("tank_snapshots", e => { e.HasIndex(x => new { x.TankId, x.AtUtc }); e.HasIndex(x => new { x.Source, x.AtUtc }); });
        Map<TerminalSettings>("terminal_settings");
        Map<QualitySpec>("quality_specs", e => { e.OwnsMany(x => x.Limits, o => o.ToJson()); e.HasIndex(x => x.MaterialId); });
        Map<QualityTest>("quality_tests", e => { e.OwnsMany(x => x.Results, o => o.ToJson()); e.HasIndex(x => new { x.TankId, x.SampledUtc }); });
        Map<Attachment>("attachments", e => e.HasIndex(x => new { x.EntityType, x.EntityId }));
        Map<AttachmentContent>("attachment_contents", e => e.HasIndex(x => x.AttachmentId).IsUnique());
        Map<Quota>("quotas", e => e.HasIndex(x => x.CustomerId));
        Map<CreditAccount>("credit_accounts", e => e.HasIndex(x => x.CustomerId).IsUnique());
        Map<LiftingWaiver>("lifting_waivers", e => e.HasIndex(x => x.ShipmentId));
        Map<SlotSchedule>("slot_schedules");
        Map<OwnershipTransfer>("ownership_transfers", e => { e.OwnsMany(x => x.Draws, o => o.ToJson()); e.HasIndex(x => x.AtUtc); });
        Map<ServiceContract>("service_contracts", e => { e.OwnsMany(x => x.Prices, o => { o.ToJson(); o.OwnsMany(p => p.Tiers); }); e.HasIndex(x => x.CustomerId); });
        Map<ServiceStatement>("service_statements", e => { e.OwnsMany(x => x.Lines, o => o.ToJson()); e.OwnsMany(x => x.Details, o => o.ToJson()); e.HasIndex(x => new { x.CustomerId, x.PeriodFrom }); });
        Map<LoadRequest>("load_requests", e => { e.HasIndex(x => x.CompanyId); e.HasIndex(x => x.Status); });
        Map<Meter>("meters", e => e.HasIndex(x => x.ArmId));
        Map<MeterCalibration>("meter_calibrations", e => { e.OwnsMany(x => x.Runs, o => o.ToJson()); e.HasIndex(x => new { x.MeterId, x.AtUtc }); });
        Map<BalanceRule>("balance_rules");
        Map<DailyBalance>("daily_balances", e => { e.OwnsMany(x => x.Parts, o => o.ToJson()); e.HasIndex(x => new { x.TankId, x.Day }).IsUnique(); e.HasIndex(x => x.Status); });
        Map<LateEntry>("late_entries", e => { e.HasIndex(x => x.PaperNumber).IsUnique(); e.HasIndex(x => x.ShipmentId); });
        Map<CenterMessage>("center_messages", e => e.HasIndex(x => x.SentUtc)); Map<CenterInbox>("center_inbox", e => e.HasIndex(x => x.OrderKey).IsUnique());
        Map<CenterSite>("center_sites", e => { e.OwnsMany(x => x.Tanks, o => o.ToJson()); e.HasIndex(x => x.Code).IsUnique(); });
        Map<CenterLoad>("center_loads", e => { e.HasIndex(x => new { x.Site, x.MessageKey }); e.HasIndex(x => x.CompletedUtc); }); Map<CenterOrder>("center_orders", e => e.HasIndex(x => new { x.Site, x.Status }));
        Map<CredentialType>("credential_types"); Map<Credential>("credentials", e => e.HasIndex(x => new { x.TypeId, x.SubjectId }));
        Map<TruckCheck>("truck_checks", e => { e.OwnsMany(x => x.Items, o => o.ToJson()); e.HasIndex(x => x.ShipmentId); });
        Map<ExciseDocument>("excise_documents", e => { e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.Status); }); Map<ExciseRate>("excise_rates", e => e.HasIndex(x => new { x.ProductId, x.ValidFrom }));
        Map<BioLot>("bio_lots", e => e.HasIndex(x => x.Number)); Map<BioClaim>("bio_claims", e => e.OwnsMany(x => x.Parts, o => o.ToJson()));
        Map<AiTask>("ai_tasks", e => { e.OwnsMany(x => x.Sources, o => o.ToJson()); e.HasIndex(x => x.Status); e.HasIndex(x => new { x.UserId, x.Kind }); e.HasIndex(x => x.CreatedUtc); });
        Map<Equipment>("equipment", e => { e.OwnsMany(x => x.Points, o => o.ToJson()); e.HasIndex(x => new { x.Target, x.TargetId }); });
        Map<AiFile>("ai_files"); Map<AiProposal>("ai_proposals", e => { e.HasIndex(x => x.Status); e.HasIndex(x => x.TaskId); }); Map<ShiftHandover>("shift_handovers");
        Map<Berth>("berths"); Map<Vessel>("vessels", e => e.HasIndex(x => x.RegistrationNumber));
        Map<VesselCall>("vessel_calls", e => { e.OwnsMany(x => x.Cargo, o => o.ToJson()); e.OwnsMany(x => x.Checklist, o => o.ToJson()); e.OwnsMany(x => x.Stoppages, o => o.ToJson()); e.HasIndex(x => x.Status); e.HasIndex(x => x.VesselId); });
        Map<ChecklistTemplate>("checklist_templates", e => e.OwnsMany(x => x.Questions, o => o.ToJson()));
        Map<BulkMovement>("bulk_movements", e => { e.OwnsOne(x => x.Start, o => o.ToJson()); e.OwnsOne(x => x.End, o => o.ToJson()); e.HasIndex(x => new { x.Source, x.SourceId }); e.HasIndex(x => new { x.TankId, x.Status }); });
        Map<Pipeline>("pipelines"); Map<PipelineBatch>("pipeline_batches", e => e.HasIndex(x => new { x.PipelineId, x.Status }));
        Map<Appointment>("appointments", e => { e.HasIndex(x => x.StartUtc); e.HasIndex(x => x.ShipmentId); });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        try { StampVersions(); return base.SaveChanges(acceptAllChangesOnSuccess); }
        finally { ChangeTracker.AutoDetectChangesEnabled = true; }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try { StampVersions(); return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
        finally { ChangeTracker.AutoDetectChangesEnabled = true; }
    }

    /// <summary>
    /// Pre svakog upisa: novi zapis dobija verziju 1, a izmenjenom se verzija uvećava. Izmena ugnežđene liste ili vrednosnog objekta
    /// (jsonb) računa se kao izmena zapisa kome pripada. Izmene se traže najviše jednom; osnovni SaveChanges ih ne traži ponovo.
    /// </summary>
    private void StampVersions()
    {
        if (ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();      // pozivalac ih je možda već potražio
        ChangeTracker.AutoDetectChangesEnabled = false;
        var changed = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;
            if (entry.Entity is Entity root)
            {
                // Promena samo polja koja sistem sam održava (brojač, poslednja prijava) ne menja verziju.
                var systemOnly = entry.State == EntityState.Modified && entry.Properties.Where(p => p.IsModified)
                    .All(p => p.Metadata.PropertyInfo?.IsDefined(typeof(SystemMaintainedAttribute), true) == true);
                if (!systemOnly) changed.Add(root);
                continue;
            }
            // Ugnežđeni objekat: nosi ključ zapisa kome pripada.
            var ownership = entry.Metadata.FindOwnership();
            if (ownership is null) continue;
            var key = entry.Property(ownership.Properties[0].Name);
            var ownerId = entry.State == EntityState.Deleted ? key.OriginalValue : key.CurrentValue;
            if (ownerId is not null && Find(ownership.PrincipalEntityType.ClrType, ownerId) is Entity owner) changed.Add(owner);
        }
        foreach (var entity in changed)
        {
            var entry = Entry(entity); var version = entry.Property(x => x.Version);
            if (entry.State == EntityState.Added) version.CurrentValue = 1;
            else if (entry.State != EntityState.Deleted) version.CurrentValue = version.OriginalValue + 1;
        }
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
