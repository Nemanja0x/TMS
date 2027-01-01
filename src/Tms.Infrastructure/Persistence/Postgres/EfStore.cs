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
    private readonly NodeState? _node;
    public EfStore(TmsDbContext db, NodeState? node = null) { _db = db; _node = node; }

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

    public async Task BeginAsync(CancellationToken ct = default)
    {
        if (_transaction is not null) return;
        _transaction = await _db.Database.BeginTransactionAsync(ct);
        // U paru servera: operacija važi samo u smeni u kojoj je počela. Zaključan broj smene zadržava preuzimanje dok se ona ne završi.
        if (_node is { Epoch: > 0 and var epoch } && (await _db.Database.SqlQueryRaw<long>("SELECT epoch AS \"Value\" FROM tms_node_epoch WHERE id = 1 FOR SHARE").ToListAsync(ct)).SingleOrDefault() != epoch)
        {
            await _transaction.RollbackAsync(ct); await _transaction.DisposeAsync(); _transaction = null;
            throw NodeState.Refused();
        }
    }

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
        // Stariji program nad bazom koju je noviji već izmenio bi je mogao pokvariti.
        var known = db.Database.GetMigrations().ToHashSet(); if ((await db.Database.GetAppliedMigrationsAsync(ct)).FirstOrDefault(m => !known.Contains(m)) is { } newer) throw new InvalidOperationException($"Baza je novija od programa (migracija {newer}). Postavite istu verziju programa na oba servera.");
        if (_config.GetValue("Persistence:AutoMigrate", true))
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            if (pending.Count > 0) _log.LogInformation("Primenjujem migracije baze: {Migrations}", string.Join(", ", pending));
            await db.Database.MigrateAsync(ct);
        }
        else if (!await db.Database.CanConnectAsync(ct)) throw new InvalidOperationException("Baza nije dostupna. Proverite ConnectionStrings:Tms.");
        await HashLegacyPinsAsync(db, ct);
    }

    private sealed class LegacyPin { public int Id { get; set; } public string Pin { get; set; } = ""; }

    /// <summary>
    /// Baza napravljena dok se PIN čuvao čitljiv: migracija je kolonu samo preimenovala u pin_legacy, jer se heš ne može izračunati u SQL-u.
    /// Ovde se svaki takav PIN prevodi u heš, a kolona sa čitljivim vrednostima se briše. Sve u jednoj transakciji; posle toga ovaj korak ne radi ništa.
    /// </summary>
    private async Task HashLegacyPinsAsync(TmsDbContext db, CancellationToken ct)
    {
        var present = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'persons' AND column_name = 'pin_legacy'").SingleAsync(ct);
        if (present == 0) return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var legacy = await db.Database.SqlQueryRaw<LegacyPin>("SELECT id AS \"Id\", pin_legacy AS \"Pin\" FROM persons WHERE pin_legacy IS NOT NULL AND btrim(pin_legacy) <> ''").ToListAsync(ct);
        foreach (var row in legacy)
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE persons SET pin_hash = {PasswordHasher.Hash(row.Pin.Trim())}, version = version + 1 WHERE id = {row.Id}", ct);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE persons DROP COLUMN pin_legacy", ct);
        await transaction.CommitAsync(ct);
        // Na novoj bazi nema šta da se prevede (kolona je bila prazna), pa nema ni upozorenja.
        if (legacy.Count > 0)
            _log.LogWarning("PIN-ovi osoba se više ne čuvaju čitljivi: {Count} postojećih je prevedeno u heš, a kolona sa čitljivim vrednostima je obrisana. Starije rezervne kopije baze ih i dalje sadrže.", legacy.Count);
    }
    public void Flush() { }
}
