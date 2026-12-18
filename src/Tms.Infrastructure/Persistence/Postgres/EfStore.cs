using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>
/// Skladište nad PostgreSQL-om. Jedan primerak živi koliko i jedna poslovna operacija (jedan API zahtev ili jedan takt).
/// Da bi ugovor skladišta bio isti kao u memoriji, nezapisane izmene se šalju bazi pre svakog čitanja;
/// sve to je unutar jedne transakcije, pa se pri grešci poništava u celosti.
/// </summary>
public class EfStore : ITmsStore
{
    private readonly TmsDbContext _db;
    private IDbContextTransaction? _transaction;
    public EfStore(TmsDbContext db) => _db = db;

    /// <summary>
    /// Šalje bazi sve nezapisane izmene (bez izmena nema obraćanja bazi). Verzije izmenjenih zapisa uvećava TmsDbContext.
    /// Ako je red u međuvremenu promenio neko drugi (drugi proces, ručna izmena u bazi), baza odbija izmenu i operacija se prekida.
    /// </summary>
    private void Flush()
    {
        // Izmene se traže jednom, ovde; ako ih nema, bazi se ništa ne šalje.
        _db.ChangeTracker.DetectChanges();
        _db.ChangeTracker.AutoDetectChangesEnabled = false;
        try { if (_db.ChangeTracker.HasChanges()) _db.SaveChanges(); }
        catch (DbUpdateConcurrencyException) { throw Overwritten(); }
        finally { _db.ChangeTracker.AutoDetectChangesEnabled = true; }
    }
    private static TmsException Overwritten() => TmsException.Conflict("Zapis je u međuvremenu izmenjen iz drugog izvora. Ponovite radnju.");

    public IQueryable<T> Set<T>() where T : Entity { Flush(); return _db.Set<T>(); }
    public T? Find<T>(int id) where T : Entity { Flush(); return _db.Set<T>().Find(id); }

    public T Add<T>(T entity) where T : Entity
    {
        entity.Id = 0;          // Id uvek dodeljuje baza
        _db.Set<T>().Add(entity);
        Flush();                // odmah, da zapis dobije Id i bude vidljiv narednim upitima
        return entity;
    }

    public void Update<T>(T entity) where T : Entity
    {
        var tracked = Find<T>(entity.Id) ?? throw new InvalidOperationException($"{typeof(T).Name} #{entity.Id} ne postoji.");
        Concurrency.Check(tracked, entity.Version);
        if (ReferenceEquals(tracked, entity)) return;
        entity.Version = tracked.Version;
        var entry = _db.Entry(tracked);
        entry.CurrentValues.SetValues(entity);                       // obična polja i liste prostih vrednosti
        foreach (var navigation in entry.Navigations)                // ugnežđene liste i vrednosni objekti (jsonb)
        {
            var property = navigation.Metadata.PropertyInfo;
            if (property is null) continue;
            var next = property.GetValue(entity);
            // Zamenjuje se samo ono što se zaista razlikuje; inače bi svako čuvanje bez promene prepisalo kolonu i uvećalo verziju.
            if (!StateJson.Same(property.GetValue(tracked), next)) property.SetValue(tracked, next);
        }
        Flush();
        entity.Version = tracked.Version;
    }

    public void Remove<T>(T entity) where T : Entity
    {
        var tracked = Find<T>(entity.Id);
        if (tracked is null) return;
        _db.Set<T>().Remove(tracked);
        Flush();
    }

    public int RemoveWhere<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : Entity
    {
        Flush();
        return _db.Set<T>().Where(predicate).ExecuteDelete();
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Overwritten(); }
    }

    public async Task BeginAsync(CancellationToken ct = default) => _transaction ??= await _db.Database.BeginTransactionAsync(ct);

    public async Task CommitAsync(CancellationToken ct = default)
    {
        await SaveChangesAsync(ct);
        if (_transaction is null) return;
        await _transaction.CommitAsync(ct);
        await _transaction.DisposeAsync(); _transaction = null;
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (_transaction is not null) { await _transaction.RollbackAsync(ct); await _transaction.DisposeAsync(); _transaction = null; }
        _db.ChangeTracker.Clear();      // odbaci sve što je bilo učitano i izmenjeno u poništenoj operaciji
    }
}

/// <summary>Priprema baze pri pokretanju: primena migracija.</summary>
public class EfBootstrap : IStoreBootstrap
{
    private readonly IServiceScopeFactory _scopes; private readonly IConfiguration _config; private readonly ILogger<EfBootstrap> _log;
    public EfBootstrap(IServiceScopeFactory scopes, IConfiguration config, ILogger<EfBootstrap> log) { _scopes = scopes; _config = config; _log = log; }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TmsDbContext>();
        if (_config.GetValue("Persistence:AutoMigrate", true))
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            if (pending.Count > 0) _log.LogInformation("Primenjujem migracije baze: {Migrations}", string.Join(", ", pending));
            await db.Database.MigrateAsync(ct);
        }
        else if (!await db.Database.CanConnectAsync(ct)) throw new InvalidOperationException("Baza nije dostupna. Proverite ConnectionStrings:Tms.");
    }
    public void Flush() { }
}
