using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence;

/// <summary>
/// Skladište u memoriji sa opcionim snimkom u JSON fajl. Namenjeno režimu simulacije i razvoju.
/// Objekti su "živi": izmena entiteta važi odmah, bez vraćanja unazad pri grešci. Za produkciju
/// se isti interfejs implementira nad bazom (EfStore nad PostgreSQL-om), gde transakcija baze daje atomičnost.
/// Verzija zapisa se uvećava kao i nad bazom: pri snimanju se svaki zapis čitan u operaciji uporedi sa
/// stanjem koje je imao posle prethodnog snimanja.
/// </summary>
public class InMemoryStore : ITmsStore, IStoreBootstrap
{
    private readonly Dictionary<Type, IList> _sets = new();
    private readonly Dictionary<Type, int> _nextId = new();
    private readonly string? _snapshotPath;
    private DateTime _lastWrite = DateTime.MinValue;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new JsonStringEnumConverter() } };
    private static readonly Type[] EntityTypes = typeof(Entity).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Entity)) && !t.IsAbstract).ToArray();
    /// <summary>Zapisi koji se samo dodaju ili ih menja jedino sistem; za njih se verzija ne prati (štedi poređenje velikih skupova).</summary>
    private static readonly HashSet<Type> Unversioned = new() { typeof(LogEntry), typeof(Document), typeof(AuditEntry), typeof(TankSnapshot), typeof(SignInEvent), typeof(AttachmentContent) };
    private readonly Dictionary<Entity, string> _baseline = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Type> _touched = new();

    public InMemoryStore(string? snapshotPath = null)
    {
        _snapshotPath = snapshotPath;
        foreach (var t in EntityTypes) { _sets[t] = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(t))!; _nextId[t] = 0; }
        if (_snapshotPath is not null && File.Exists(_snapshotPath)) Load();
    }

    private static bool Versioned(Type t) => !Unversioned.Contains(t);
    private static string State(Entity e) => StateJson.Of(e);

    /// <summary>Uvećava verziju svakom zapisu koji se promenio od prethodnog snimanja.</summary>
    private void BumpChanged()
    {
        foreach (var type in _touched)
            foreach (Entity e in _sets[type])
            {
                var now = State(e);
                if (_baseline.TryGetValue(e, out var before) && before == now) continue;
                if (before is not null) e.Version++;
                _baseline[e] = State(e);
            }
        _touched.Clear();
    }

    public bool IsEmpty => _sets.Values.All(l => l.Count == 0);
    private List<T> List<T>() where T : Entity => (List<T>)_sets[typeof(T)];

    private void Touch<T>() { if (Versioned(typeof(T))) _touched.Add(typeof(T)); }

    public IQueryable<T> Set<T>() where T : Entity { Touch<T>(); return List<T>().AsQueryable(); }
    public T? Find<T>(int id) where T : Entity { Touch<T>(); return List<T>().FirstOrDefault(e => e.Id == id); }
    public T Add<T>(T entity) where T : Entity
    {
        entity.Id = ++_nextId[typeof(T)];   // identifikator se dodeljuje odmah
        entity.Version = 1;
        List<T>().Add(entity);
        if (Versioned(typeof(T))) { _baseline[entity] = State(entity); _touched.Add(typeof(T)); }
        return entity;
    }
    public void Update<T>(T entity) where T : Entity
    {
        var list = List<T>();
        var i = list.FindIndex(e => e.Id == entity.Id);
        if (i < 0) throw new InvalidOperationException($"{typeof(T).Name} #{entity.Id} ne postoji.");
        var stored = list[i];
        Concurrency.Check(stored, entity.Version);
        if (ReferenceEquals(stored, entity)) return;
        entity.Version = stored.Version;
        list[i] = entity;
        // Verzija se uvećava odmah (kao nad bazom), ali samo ako se sadržaj zaista razlikuje od poslednjeg snimljenog stanja.
        if (_baseline.Remove(stored, out var before))
        {
            if (before != State(entity)) entity.Version++;
            _baseline[entity] = State(entity);
        }
    }
    public void Remove<T>(T entity) where T : Entity
    {
        foreach (var e in List<T>().Where(e => e.Id == entity.Id)) _baseline.Remove(e);
        List<T>().RemoveAll(e => e.Id == entity.Id);
    }
    public int RemoveWhere<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : Entity
    {
        var match = predicate.Compile();
        foreach (var e in List<T>().Where(match)) _baseline.Remove(e);
        return List<T>().RemoveAll(e => match(e));
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        BumpChanged();
        if (_snapshotPath is not null && DateTime.UtcNow - _lastWrite > TimeSpan.FromSeconds(5)) Flush();
        return Task.CompletedTask;
    }

    public Task BeginAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task CommitAsync(CancellationToken ct = default) => SaveChangesAsync(ct);
    public Task RollbackAsync(CancellationToken ct = default) { BumpChanged(); return Task.CompletedTask; }      // izmene u memoriji se ne mogu poništiti, pa i one menjaju verziju
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

    public void Flush()
    {
        if (_snapshotPath is null) return;
        var data = EntityTypes.ToDictionary(t => t.Name, t => JsonSerializer.SerializeToElement(_sets[t], _sets[t].GetType(), Json));
        var tmp = _snapshotPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, Json));
        File.Move(tmp, _snapshotPath, true);
        _lastWrite = DateTime.UtcNow;
    }

    /// <summary>Snimak napravljen dok se PIN čuvao čitljiv: pri učitavanju se prevodi u heš, a čitljiva vrednost se više ne upisuje.</summary>
    private static void HashLegacyPins(JsonElement persons, IList loaded)
    {
        foreach (var item in persons.EnumerateArray())
        {
            if (!item.TryGetProperty("Pin", out var pin) || pin.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(pin.GetString())) continue;
            var id = item.GetProperty("Id").GetInt32();
            if (loaded.Cast<Person>().FirstOrDefault(p => p.Id == id) is { HasPin: false } person) person.PinHash = PasswordHasher.Hash(pin.GetString()!.Trim());
        }
    }

    private void Load()
    {
        var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_snapshotPath!), Json) ?? new();
        foreach (var t in EntityTypes)
        {
            if (!data.TryGetValue(t.Name, out var element)) continue;
            var list = (IList)element.Deserialize(typeof(List<>).MakeGenericType(t), Json)!;
            if (t == typeof(Person)) HashLegacyPins(element, list);
            _sets[t] = list;
            _nextId[t] = list.Cast<Entity>().Select(e => e.Id).DefaultIfEmpty(0).Max();
            foreach (Entity e in list)
            {
                if (e.Version == 0) e.Version = 1;          // snimak napravljen pre uvođenja verzija
                if (Versioned(t)) _baseline[e] = State(e);
            }
        }
    }
}

public class OperationGate : IOperationGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    public async Task<IDisposable> EnterAsync(CancellationToken ct = default) { await _semaphore.WaitAsync(ct); return new Releaser(_semaphore); }
    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _s; public Releaser(SemaphoreSlim s) => _s = s;
        public void Dispose() => Interlocked.Exchange(ref _s, null)?.Release();
    }
}
