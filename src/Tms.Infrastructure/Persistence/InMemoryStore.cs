using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence;

/// <summary>
/// Skladište u memoriji sa opcionim snimkom u JSON fajl. Namenjeno režimu simulacije i razvoju.
/// Objekti su "živi": izmena entiteta važi odmah, bez vraćanja unazad pri grešci. Za produkciju
/// se isti interfejs implementira nad bazom (EF Core + SQL Server), gde transakcija baze daje atomičnost.
/// </summary>
public class InMemoryStore : ITmsStore, IStoreBootstrap
{
    private readonly Dictionary<Type, IList> _sets = new();
    private readonly Dictionary<Type, int> _nextId = new();
    private readonly string? _snapshotPath;
    private DateTime _lastWrite = DateTime.MinValue;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new JsonStringEnumConverter() } };
    private static readonly Type[] EntityTypes = typeof(Entity).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Entity)) && !t.IsAbstract).ToArray();

    public InMemoryStore(string? snapshotPath = null)
    {
        _snapshotPath = snapshotPath;
        foreach (var t in EntityTypes) { _sets[t] = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(t))!; _nextId[t] = 0; }
        if (_snapshotPath is not null && File.Exists(_snapshotPath)) Load();
    }

    public bool IsEmpty => _sets.Values.All(l => l.Count == 0);
    private List<T> List<T>() where T : Entity => (List<T>)_sets[typeof(T)];

    public IQueryable<T> Set<T>() where T : Entity => List<T>().AsQueryable();
    public T? Find<T>(int id) where T : Entity => List<T>().FirstOrDefault(e => e.Id == id);
    public T Add<T>(T entity) where T : Entity
    {
        entity.Id = ++_nextId[typeof(T)];   // identifikator se dodeljuje odmah
        List<T>().Add(entity);
        return entity;
    }
    public void Update<T>(T entity) where T : Entity
    {
        var list = List<T>();
        var i = list.FindIndex(e => e.Id == entity.Id);
        if (i < 0) throw new InvalidOperationException($"{typeof(T).Name} #{entity.Id} ne postoji.");
        list[i] = entity;
    }
    public void Remove<T>(T entity) where T : Entity => List<T>().RemoveAll(e => e.Id == entity.Id);

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        if (_snapshotPath is not null && DateTime.UtcNow - _lastWrite > TimeSpan.FromSeconds(5)) Flush();
        return Task.CompletedTask;
    }

    public Task BeginAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task CommitAsync(CancellationToken ct = default) => SaveChangesAsync(ct);
    public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;      // izmene u memoriji se ne mogu poništiti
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

    private void Load()
    {
        var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_snapshotPath!), Json) ?? new();
        foreach (var t in EntityTypes)
        {
            if (!data.TryGetValue(t.Name, out var element)) continue;
            var list = (IList)element.Deserialize(typeof(List<>).MakeGenericType(t), Json)!;
            _sets[t] = list;
            _nextId[t] = list.Cast<Entity>().Select(e => e.Id).DefaultIfEmpty(0).Max();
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
