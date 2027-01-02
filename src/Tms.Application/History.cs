using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Zaštita od istovremene izmene: klijent uz izmenu vraća verziju koju je pročitao.</summary>
public static class Concurrency
{
    /// <summary>Odbija izmenu ako je zapis u međuvremenu promenjen. Verzija 0 znači da pozivalac nije čitao zapis (unutrašnji pozivi) i ne proverava se.</summary>
    public static void Check(Entity stored, int presentedVersion)
    {
        if (presentedVersion != 0 && presentedVersion != stored.Version) throw Stale(stored);
    }
    public static TmsException Stale(Entity stored) =>
        TmsException.Conflict($"Zapis je u međuvremenu izmenjen ({Audit.TypeName(stored)} '{Audit.Label(stored)}'). Učitajte ga ponovo, pa ponovite izmenu.");
    /// <summary>Izmena preko API-ja mora da nosi verziju; bez nje se ne zna da li klijent menja ono što je video.</summary>
    public static void Require(int presentedVersion)
    {
        if (presentedVersion <= 0) throw new TmsException("Nedostaje verzija zapisa (polje 'version'). Učitajte zapis, pa uz izmenu vratite verziju koju ste dobili.");
    }
}

/// <summary>
/// Istorija izmena (3.11.1): za svaku izmenu koju napravi korisnik beleži ko, kada, koji zapis i koja polja, sa starom i novom vrednošću.
/// Sistemske promene u toku rada (točenje, statusi, zalihe) nisu ovde; njih prate dnevnik i transakcije.
/// </summary>
public class Audit
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };
    /// <summary>Polja koja se ne prate: tehnička, izvedena ili ih sistem sam menja.</summary>
    private static readonly HashSet<string> Ignored = new() { nameof(Entity.Id), nameof(Entity.Version), nameof(Shipment.OrderIds), nameof(User.PasswordHistory) };
    private const string Hidden = "(skriveno)";

    private readonly ITmsStore _store; private readonly TimeProvider _clock; private readonly IOperatorContext _operator;
    public Audit(ITmsStore store, TimeProvider clock, IOperatorContext op) { _store = store; _clock = clock; _operator = op; }

    public static string TypeName(Entity e) => e switch
    {
        Company => "Kompanija", Material => "Materijal", Product => "Proizvod", Person => "Osoba", TransportUnit => "Transportna jedinica", Vehicle => "Vozilo",
        Consist => "Kompozicija", Tank => "Rezervoar", Bay => "Ostrvo", Arm => "Utakačka ruka", Order => "Porudžbina", Shipment => "Nalog", Sublot => "Sublot",
        User => "Korisnik", Role => "Uloga", QueueSettings => "Podešavanja reda čekanja", TankTransfer => "Transfer",
        QualitySpec => "Zahtev kvaliteta", QualityTest => "Ispitivanje", Attachment => "Fajl", Quota => "Kvota", CreditAccount => "Kreditni račun", LiftingWaiver => "Izuzetak",
        SlotSchedule => "Raspored termina", Appointment => "Termin", TerminalSettings => "Podešavanja terminala",
        OwnershipTransfer => "Prenos vlasništva", ServiceContract => "Ugovor", ServiceStatement => "Obračun", LoadRequest => "Zahtev za utovar", _ => Names.Of(e.GetType().Name)
    };
    public static string Label(Entity e) => e switch
    {
        Company c => c.Name, Material m => m.Name, Product p => p.Name, Person p => p.FullName, TransportUnit u => u.RegistrationNumber, Consist c => c.Name,
        MaintenanceAsset a => a.Name, MaintenancePlan p => p.Name, WorkOrder o => o.Number, SparePart p => p.Name, WorkPermitType t => t.Name, WorkPermit p => p.Number,
        Tank t => t.Name, Bay b => b.Name, Arm a => a.Name, Order o => o.ExternalId ?? $"#{o.Id}", Shipment s => s.Number, Sublot s => s.Number,
        User u => u.Username, Role r => r.Name, QueueSettings => "red čekanja", TankTransfer t => t.Number, QualitySpec q => q.Name, QualityTest q => q.Number, Attachment a => a.FileName, SlotSchedule x => x.Name, Appointment a => a.Number, TerminalSettings t => t.Name,
        CredentialType t => t.Name, Credential x => x.Number ?? $"#{x.Id}", TruckCheck x => x.Name, ExciseDocument x => x.Number, ExciseRate x => x.FiscalCode, BioLot x => x.Number, BioClaim x => x.Number,
        Vessel v => v.Name, Berth b => b.Name, VesselCall c => c.Number, BulkMovement m => m.Number, ChecklistTemplate t => t.Name, Pipeline p => p.Name, PipelineBatch b => b.Number,
        NotificationRule n => n.Name, PrinterDevice p => p.Name, OwnershipTransfer t => t.Number, ServiceContract c => c.Number, ServiceStatement s => s.Number, LoadRequest r => r.Number, Meter m => m.Name, MeterCalibration c => c.CertificateNumber ?? $"#{c.Id}", DailyBalance b => $"{b.Day:yyyy-MM-dd}", _ => $"#{e.Id}"
    };

    /// <summary>Nezavisna kopija zapisa; uzima se pre izmene "živog" zapisa da bi posle imalo sa čim da se uporedi.</summary>
    public static T Copy<T>(T entity) where T : Entity => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(entity, Json), Json)!;

    public void Created<T>(T entity) where T : Entity => Write(entity, AuditAction.Created, Describe(entity).Select(d => new AuditChange { Field = d.Field, New = d.Value }).ToList());
    public void Deleted<T>(T entity) where T : Entity => Write(entity, AuditAction.Deleted, Describe(entity).Select(d => new AuditChange { Field = d.Field, Old = d.Value }).ToList());
    /// <summary>Upoređuje stanje pre i posle; ako se ništa nije promenilo, ne upisuje ništa.</summary>
    public void Updated<T>(T before, T after) where T : Entity
    {
        var changes = Diff(before, after);
        if (changes.Count > 0) Write(after, AuditAction.Updated, changes);
    }
    /// <summary>Kada je razlika izračunata pre nego što je skladište prepisalo stari zapis novim.</summary>
    public void Updated<T>(T after, List<AuditChange> changes) where T : Entity
    {
        if (changes.Count > 0) Write(after, AuditAction.Updated, changes);
    }

    private void Write(Entity entity, AuditAction action, List<AuditChange> changes) => _store.Add(new AuditEntry
    {
        AtUtc = _clock.GetUtcNow().UtcDateTime, UserId = _operator.UserId, Operator = _operator.Name, EntityType = entity.GetType().Name, EntityId = entity.Id,
        Label = Label(entity), Action = action, Changes = changes
    });

    public List<AuditEntry> Query(string? entityType, int? entityId, int? userId, DateTime? from, DateTime? to, int take, bool includeUsers)
    {
        var q = _store.Set<AuditEntry>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(a => a.EntityType == entityType);
        if (entityId is not null) q = q.Where(a => a.EntityId == entityId);
        if (userId is not null) q = q.Where(a => a.UserId == userId);
        if (from is not null) { var f = Utc(from.Value); q = q.Where(a => a.AtUtc >= f); }
        if (to is not null) { var t = Utc(to.Value); q = q.Where(a => a.AtUtc <= t); }
        // Izmene korisnika i uloga vidi samo onaj ko sme da upravlja korisnicima.
        if (!includeUsers) q = q.Where(a => a.EntityType != nameof(User) && a.EntityType != nameof(Role));
        return q.OrderByDescending(a => a.Id).Take(Math.Clamp(take, 1, 1000)).ToList();
    }
    internal static DateTime Utc(DateTime v) => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc);

    // ----- Opis i poređenje -----
    /// <summary>Sva popunjena polja zapisa (za dodavanje i brisanje): bez praznih vrednosti, nula i isključenih oznaka.</summary>
    public static List<(string Field, string Value)> Describe(Entity entity)
    {
        var result = new List<(string, string)>();
        Walk("", entity, entity.GetType());
        return result;

        void Walk(string path, object? value, Type declared)
        {
            if (value is null) return;
            var type = Nullable.GetUnderlyingType(declared) ?? declared;
            if (IsScalar(type))
            {
                if (!IsBlank(value) && Format(value) is { } text) result.Add((path, text));
            }
            else if (value is IEnumerable list)
            {
                var items = list.Cast<object?>().ToList();
                if (items.Count == 0) return;
                var element = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
                result.Add((path, IsScalar(Nullable.GetUnderlyingType(element) ?? element) ? string.Join(", ", items.Select(Format)) : Text(items, element)));
            }
            else foreach (var p in Properties(type))
            {
                var name = path.Length == 0 ? Camel(p.Name) : $"{path}.{Camel(p.Name)}";
                if (IsSecret(p)) { if (p.GetValue(value) is not (null or "")) result.Add((name, Hidden)); }
                else Walk(name, p.GetValue(value), p.PropertyType);
            }
        }
    }

    public static List<AuditChange> Diff<T>(T before, T after) where T : Entity
    {
        var changes = new List<AuditChange>();
        Compare("", before, after, typeof(T), changes);
        return changes;
    }

    private static void Compare(string path, object? a, object? b, Type declared, List<AuditChange> changes)
    {
        var type = Nullable.GetUnderlyingType(declared) ?? declared;
        if (IsScalar(type))
        {
            var x = Format(a); var y = Format(b);
            if (x != y) changes.Add(new AuditChange { Field = path, Old = x, New = y });
            return;
        }
        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            var la = (a as IEnumerable)?.Cast<object?>().ToList() ?? new(); var lb = (b as IEnumerable)?.Cast<object?>().ToList() ?? new();
            var element = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
            if (IsScalar(Nullable.GetUnderlyingType(element) ?? element))
            {
                var x = la.Count == 0 ? null : string.Join(", ", la.Select(Format)); var y = lb.Count == 0 ? null : string.Join(", ", lb.Select(Format));
                if (x != y) changes.Add(new AuditChange { Field = path, Old = x, New = y });
            }
            // Ista dužina: stavka po stavka, da se vidi koje je polje promenjeno. Različita dužina: cela lista, jer se stavke pomeraju.
            else if (la.Count == lb.Count) for (var i = 0; i < la.Count; i++) Compare($"{path}[{i + 1}]", la[i], lb[i], element, changes);
            else changes.Add(new AuditChange { Field = path, Old = la.Count == 0 ? null : Text(la, element), New = lb.Count == 0 ? null : Text(lb, element) });
            return;
        }
        if (a is null && b is null) return;
        if (a is null || b is null) { changes.Add(new AuditChange { Field = path, Old = a is null ? null : Text(a, type), New = b is null ? null : Text(b, type) }); return; }
        foreach (var p in Properties(type))
        {
            var name = path.Length == 0 ? Camel(p.Name) : $"{path}.{Camel(p.Name)}";
            if (IsSecret(p))
            {
                if (!Equals(p.GetValue(a), p.GetValue(b))) changes.Add(new AuditChange { Field = name, Old = p.GetValue(a) is null or "" ? null : Hidden, New = p.GetValue(b) is null or "" ? null : Hidden });
                continue;
            }
            Compare(name, p.GetValue(a), p.GetValue(b), p.PropertyType, changes);
        }
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && !Ignored.Contains(p.Name)
            && !p.IsDefined(typeof(SystemMaintainedAttribute), true));          // polja koja sistem sam održava nisu izmene korisnika
    /// <summary>Vrednost koja ništa ne govori u opisu zapisa: prazno, nula ili isključena oznaka.</summary>
    private static bool IsBlank(object? value) => value switch
    {
        null or "" or false => true,
        string or bool or DateTime or Enum or Guid => false,
        IConvertible number => Convert.ToDecimal(number, CultureInfo.InvariantCulture) == 0,
        _ => false
    };
    /// <summary>Polja čija se vrednost ne upisuje u istoriju, samo to da su promenjena (heš lozinke, heš PIN-a).</summary>
    private static bool IsSecret(PropertyInfo p) => p.IsDefined(typeof(SecretAttribute), true);
    private static bool IsScalar(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(Guid);
    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static string? Format(object? value) => value switch
    {
        null => null,
        string s => s.Length == 0 ? null : s,
        bool b => b ? "da" : "ne",
        decimal d => d.ToString("0.############", CultureInfo.InvariantCulture),            // 10.000 iz baze i 10 iz zahteva su ista vrednost
        DateTime t => Utc(t).ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    /// <summary>Sažet zapis ugnežđenog objekta ili liste: "polje=vrednost" po stavkama, bez tehničkih, skrivenih i praznih polja.</summary>
    private static string Text(object value, Type type)
    {
        if (value is IEnumerable list and not string) return string.Join("; ", list.Cast<object?>().Select((item, i) => $"{i + 1}) {(item is null ? "-" : Text(item, item.GetType()))}"));
        if (IsScalar(Nullable.GetUnderlyingType(type) ?? type)) return Format(value) ?? "";
        return string.Join(", ", Properties(type).Select(p => (p, v: p.GetValue(value))).Where(x => !IsBlank(x.v) && !IsSecret(x.p) && x.v is not ICollection { Count: 0 })
            .Select(x => $"{Camel(x.p.Name)}={(IsScalar(Nullable.GetUnderlyingType(x.p.PropertyType) ?? x.p.PropertyType) ? Format(x.v) : "{" + Text(x.v!, x.p.PropertyType) + "}")}"));
    }
}

/// <summary>Kada su periodična merenja rezervoara sledeći put na redu (jedno stanje za ceo servis).</summary>
public class TankHistoryClock
{
    public DateTime? NextSnapshotUtc { get; set; }
    public DateTime? NextCleanupUtc { get; set; }
    /// <summary>Poslednja greška periodičnog snimanja; ista greška se u dnevnik upisuje jednom, ne na svaki razmak.</summary>
    public string? LastError { get; set; }
}

public record TankSnapshotRow(int TankId, string Tank, TankSnapshot? Snapshot);

/// <summary>
/// Merenja rezervoara kroz vreme: periodično snimanje svih rezervoara, merenja uz operacije (početak i kraj istovara, transfera)
/// i ručno snimanje. Uz izmereno stanje čuva se i knjiženo, pa se razlika može pratiti unazad.
/// </summary>
public class TankHistoryService
{
    private readonly ITmsStore _store; private readonly ITankGauging _gauging; private readonly StockService _stock; private readonly Journal _journal;
    private readonly TmsOptions _options; private readonly TankHistoryClock _clock;
    public TankHistoryService(ITmsStore store, ITankGauging gauging, StockService stock, Journal journal, IOptions<TmsOptions> options, TankHistoryClock clock)
    { _store = store; _gauging = gauging; _stock = stock; _journal = journal; _options = options.Value; _clock = clock; }

    /// <summary>Čita merenje rezervoara i čuva ga u istoriji. Koristi se svuda gde merenje označava događaj (početak ili kraj operacije).</summary>
    public async Task<TankReading> MeasureAsync(Tank tank, string note, CancellationToken ct = default)
    {
        var reading = await _gauging.ReadAsync(tank, ct);
        Record(tank, reading, TankSnapshotSource.Operation, note);
        return reading;
    }

    public TankSnapshot Record(Tank tank, TankReading reading, TankSnapshotSource source, string? note) => _store.Add(new TankSnapshot
    {
        TankId = tank.Id, AtUtc = _journal.Now, Source = source, LevelMm = reading.LevelMm, TemperatureC = reading.TemperatureC, Density15 = reading.Density15, VolumeL = reading.VolumeL,
        BookedL = _stock.Booked(tank.Id), UnassignedL = _stock.Unassigned(tank.Id), Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
        Operator = source == TankSnapshotSource.Periodic ? null : _journal.Operator
    });

    public async Task<TankSnapshot> RecordAsync(int tankId, TankSnapshotSource source, string? note, CancellationToken ct = default)
    {
        var tank = _store.Get<Tank>(tankId);
        return Record(tank, await _gauging.ReadAsync(tank, ct), source, note);
    }

    /// <summary>Snima sve rezervoare u istom trenutku (npr. na kraju smene ili dana).</summary>
    public async Task<List<TankSnapshot>> RecordAllAsync(TankSnapshotSource source, string? note, CancellationToken ct = default)
    {
        var tanks = _store.Set<Tank>().OrderBy(t => t.Id).ToList();
        // Prvo sva čitanja, pa upis: ako merni sistem ne odgovori za neki rezervoar, ne ostaje polovičan presek.
        var readings = new List<(Tank Tank, TankReading Reading)>();
        foreach (var tank in tanks) readings.Add((tank, await _gauging.ReadAsync(tank, ct)));
        return readings.Select(r => Record(r.Tank, r.Reading, source, note)).ToList();
    }

    /// <summary>Poziva se iz takta servisa: periodično snimanje na okrugla vremena i brisanje periodičnih merenja starijih od roka čuvanja.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var interval = _options.TankSnapshotIntervalMinutes;
        if (interval <= 0) return;
        var now = _journal.Now;
        if (_clock.NextSnapshotUtc is null)
        {
            // Po pokretanju: ako je poslednje periodično merenje starije od jednog razmaka (ili ga nema), snima se odmah.
            var last = _store.Set<TankSnapshot>().Where(s => s.Source == TankSnapshotSource.Periodic).OrderByDescending(s => s.Id).Select(s => (DateTime?)s.AtUtc).FirstOrDefault();
            _clock.NextSnapshotUtc = last is null || last.Value.AddMinutes(interval) <= now ? now : NextBoundary(now, interval);
        }
        if (now >= _clock.NextSnapshotUtc)
        {
            _clock.NextSnapshotUtc = NextBoundary(now, interval);
            try
            {
                await RecordAllAsync(TankSnapshotSource.Periodic, null, ct);
                if (_clock.LastError is not null) { _clock.LastError = null; _journal.Write(LogCategory.System, "Periodična merenja rezervoara se ponovo snimaju."); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_clock.LastError != ex.Message) _journal.Write(LogCategory.System, $"Periodična merenja rezervoara se ne snimaju: {ex.Message}");
                _clock.LastError = ex.Message;
            }
        }
        if (_options.TankSnapshotRetentionDays > 0 && now >= (_clock.NextCleanupUtc ?? now))
        {
            _clock.NextCleanupUtc = now.AddDays(1);
            var cutoff = now.AddDays(-_options.TankSnapshotRetentionDays);
            var removed = _store.RemoveWhere<TankSnapshot>(s => s.Source == TankSnapshotSource.Periodic && s.AtUtc < cutoff);
            if (removed > 0) _journal.Write(LogCategory.System, $"Obrisano {removed} periodičnih merenja rezervoara starijih od {_options.TankSnapshotRetentionDays} dana.");
        }
    }

    /// <summary>Sledeće okruglo vreme posle zadatog (npr. za razmak od 15 minuta: :00, :15, :30, :45).</summary>
    public static DateTime NextBoundary(DateTime now, int intervalMinutes)
    {
        var step = TimeSpan.FromMinutes(intervalMinutes).Ticks;
        return new DateTime((now.Ticks / step + 1) * step, DateTimeKind.Utc);
    }

    public List<TankSnapshot> Query(int tankId, DateTime? from, DateTime? to, TankSnapshotSource? source, int take)
    {
        _store.Get<Tank>(tankId);
        var q = _store.Set<TankSnapshot>().Where(s => s.TankId == tankId);
        if (from is not null) { var f = Audit.Utc(from.Value); q = q.Where(s => s.AtUtc >= f); }
        if (to is not null) { var t = Audit.Utc(to.Value); q = q.Where(s => s.AtUtc <= t); }
        if (source is not null) q = q.Where(s => s.Source == source);
        return q.OrderByDescending(s => s.AtUtc).ThenByDescending(s => s.Id).Take(Math.Clamp(take, 1, 5000)).ToList();
    }

    /// <summary>Stanje svih rezervoara u zadatom trenutku: poslednje merenje svakog rezervoara do tog trenutka.</summary>
    public List<TankSnapshotRow> At(DateTime time)
    {
        var at = Audit.Utc(time);
        return _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(tank => new TankSnapshotRow(tank.Id, tank.Name,
            _store.Set<TankSnapshot>().Where(s => s.TankId == tank.Id && s.AtUtc <= at).OrderByDescending(s => s.AtUtc).ThenByDescending(s => s.Id).FirstOrDefault())).ToList();
    }
}
