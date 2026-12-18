using System.Collections.Concurrent;
using System.Security.Cryptography;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Prava koja se dodeljuju rolama. Čitanje podataka je dozvoljeno svakom prijavljenom korisniku.</summary>
public static class Permissions
{
    public const string MasterEdit = "master.edit", OrdersEdit = "orders.edit", ShipmentsEdit = "shipments.edit", ShipmentsStatus = "shipments.status",
        ManualTransaction = "transactions.manual", QueueManage = "queue.manage", LoadingOperate = "loading.operate", ReceiptsOperate = "receipts.operate",
        Override = "override", StockManage = "stock.manage", Devices = "devices", Erp = "erp", UsersManage = "users.manage", Simulator = "simulator";

    public static readonly IReadOnlyList<(string Key, string Description)> All = new[]
    {
        (MasterEdit, "Izmena master podataka i opreme"), (OrdersEdit, "Izmena porudžbina"), (ShipmentsEdit, "Kreiranje i izmena naloga, dodavanje u red"),
        (ShipmentsStatus, "Ručna promena statusa naloga i poništavanje transakcija"), (ManualTransaction, "Ručni unos transakcije"),
        (QueueManage, "Upravljanje redom čekanja i podešavanja reda"), (LoadingOperate, "Odobravanje i prekid utovara"),
        (ReceiptsOperate, "Istovar, knjiženje prijema, povraćaj, transfer"), (Override, "Premošćenje blokada i daljinsko otvaranje rampe"),
        (StockManage, "Sublot-ovi i poravnanje zaliha"), (Devices, "Čekaonica i događaji sa uređaja (kartice, LPR)"),
        (Erp, "Prijem naloga iz ERP-a i ponovno slanje poruka"), (UsersManage, "Korisnici i role"), (Simulator, "Upravljanje simulatorom")
    };
    public static bool Exists(string key) => All.Any(p => p.Key == key);
}

/// <summary>Heš lozinke: PBKDF2-SHA256 sa nasumičnom solju. Format: pbkdf2$iteracije$so$heš (Base64).</summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000, SaltSize = 16, KeySize = 32;
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }
    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]); var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}

public record UserInfo(int Id, string Username, string FirstName, string LastName, int RoleId, string Role, bool Active, DateTime? LastLoginUtc, IReadOnlyList<string> Permissions, int Version);
public record UserInput(string Username, string FirstName, string LastName, int RoleId, bool Active, string? Password, int Version = 0);

/// <summary>Korisnici, role i prijava (3.11.4, 3.11.5).</summary>
public class UserService
{
    public const int MinPasswordLength = 10, MaxFailedAttempts = 5;
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, (int Count, DateTime Until)> Failures = new();
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public UserService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    public UserInfo Info(User u)
    {
        var role = _store.Find<Role>(u.RoleId);
        return new UserInfo(u.Id, u.Username, u.FirstName, u.LastName, u.RoleId, role?.Name ?? "-", u.Active, u.LastLoginUtc, role?.Permissions.ToList() ?? new List<string>(), u.Version);
    }
    public List<UserInfo> List() => _store.Set<User>().OrderBy(u => u.Username).ToList().Select(Info).ToList();

    public UserInfo Authenticate(string? username, string? password)
    {
        var key = (username ?? "").Trim().ToLowerInvariant();
        if (Failures.TryGetValue(key, out var f) && f.Count >= MaxFailedAttempts && f.Until > _journal.Now)
            throw new TmsException("Previše neuspelih pokušaja prijave. Pokušajte ponovo za nekoliko minuta.", 429);
        var user = _store.Set<User>().ToList().FirstOrDefault(u => u.Username.ToLowerInvariant() == key);
        // Heš se proverava i kada korisnik ne postoji, da vreme odgovora ne otkriva koja imena postoje.
        var ok = PasswordHasher.Verify(password ?? "", user?.PasswordHash ?? DummyHash) && user is { Active: true };
        if (!ok)
        {
            Failures.AddOrUpdate(key, _ => (1, _journal.Now + LockTime), (_, old) => (old.Until < _journal.Now ? 1 : old.Count + 1, _journal.Now + LockTime));
            _journal.Write(LogCategory.System, $"Neuspela prijava za korisničko ime '{key}'.");
            throw new TmsException("Korisničko ime ili lozinka nisu ispravni.", 401) { KeepChanges = true };
        }
        Failures.TryRemove(key, out _);
        user!.LastLoginUtc = _journal.Now;
        _journal.Write(LogCategory.System, $"Prijavljen korisnik {user.Username}.");
        return Info(user);
    }
    private static readonly string DummyHash = PasswordHasher.Hash(Guid.NewGuid().ToString());

    private static void CheckPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength) throw new TmsException($"Lozinka mora imati najmanje {MinPasswordLength} znakova.");
    }

    public UserInfo Save(int id, UserInput input)
    {
        Guard.Required(input.Username, "Korisničko ime"); Guard.Required(input.FirstName, "Ime"); Guard.Required(input.LastName, "Prezime");
        var role = _store.Find<Role>(input.RoleId) ?? throw new TmsException("Polje 'Uloga' je obavezno.");
        var username = input.Username.Trim();
        if (_store.Set<User>().ToList().Any(u => u.Id != id && string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase))) throw TmsException.Conflict("Korisničko ime već postoji.");
        User user;
        if (id == 0)
        {
            CheckPassword(input.Password);
            user = _store.Add(new User { Username = username, FirstName = input.FirstName, LastName = input.LastName, RoleId = role.Id, Active = true, PasswordHash = PasswordHasher.Hash(input.Password!) });
            _audit.Created(user);
            _journal.Write(LogCategory.Operator, $"Dodat korisnik {user.Username} (uloga {role.Name}).");
        }
        else
        {
            user = _store.Get<User>(id);
            Concurrency.Check(user, input.Version);
            var before = Audit.Copy(user);
            var losesAdmin = (!input.Active || !role.Permissions.Contains(Permissions.UsersManage)) && IsLastAdmin(user);
            if (losesAdmin) throw TmsException.Conflict("Ovo je poslednji aktivan korisnik sa pravom upravljanja korisnicima.");
            user.Username = username; user.FirstName = input.FirstName; user.LastName = input.LastName; user.RoleId = role.Id; user.Active = input.Active;
            if (!string.IsNullOrEmpty(input.Password)) { CheckPassword(input.Password); user.PasswordHash = PasswordHasher.Hash(input.Password); _journal.Write(LogCategory.Operator, $"Promenjena lozinka korisniku {user.Username}."); }
            _audit.Updated(before, user);
            _journal.Write(LogCategory.Operator, $"Izmenjen korisnik {user.Username}.");
        }
        return Info(user);
    }
    private bool IsLastAdmin(User user)
    {
        bool Admin(User u) => u.Active && (_store.Find<Role>(u.RoleId)?.Permissions.Contains(Permissions.UsersManage) ?? false);
        return Admin(user) && !_store.Set<User>().ToList().Any(u => u.Id != user.Id && Admin(u));
    }

    public void ChangeOwnPassword(int userId, string? current, string? next)
    {
        var user = _store.Get<User>(userId);
        if (!PasswordHasher.Verify(current ?? "", user.PasswordHash)) throw new TmsException("Trenutna lozinka nije ispravna.", 403);
        CheckPassword(next);
        var before = Audit.Copy(user);
        user.PasswordHash = PasswordHasher.Hash(next!);
        _audit.Updated(before, user);
        _journal.Write(LogCategory.Operator, $"Korisnik {user.Username} je promenio svoju lozinku.");
    }

    public Role SaveRole(Role role)
    {
        Guard.Required(role.Name, "Naziv");
        role.Permissions = role.Permissions.Distinct().ToList();
        var unknown = role.Permissions.Where(p => !Permissions.Exists(p)).ToList();
        if (unknown.Count > 0) throw new TmsException("Nepoznata prava: " + string.Join(", ", unknown));
        if (_store.Set<Role>().ToList().Any(r => r.Id != role.Id && string.Equals(r.Name, role.Name, StringComparison.OrdinalIgnoreCase))) throw TmsException.Conflict("Uloga sa tim nazivom već postoji.");
        if (role.Id == 0) { _store.Add(role); _audit.Created(role); }
        else
        {
            var old = _store.Get<Role>(role.Id);
            Concurrency.Check(old, role.Version);
            if (old.Permissions.Contains(Permissions.UsersManage) && !role.Permissions.Contains(Permissions.UsersManage)
                && !_store.Set<User>().ToList().Any(u => u.Active && u.RoleId != role.Id && (_store.Find<Role>(u.RoleId)?.Permissions.Contains(Permissions.UsersManage) ?? false)))
                throw TmsException.Conflict("Bar jedna uloga sa aktivnim korisnikom mora zadržati pravo upravljanja korisnicima.");
            var changes = Audit.Diff(old, role);
            _store.Update(role);
            role = _store.Get<Role>(role.Id);
            _audit.Updated(role, changes);
        }
        _journal.Write(LogCategory.Operator, $"Sačuvana uloga '{role.Name}' ({role.Permissions.Count} prava).");
        return role;
    }
    public void DeleteRole(int id)
    {
        var role = _store.Get<Role>(id);
        if (_store.Set<User>().Any(u => u.RoleId == id)) throw TmsException.Conflict("Uloga je dodeljena korisnicima i ne može se obrisati.");
        _audit.Deleted(role);
        _store.Remove(role);
        _journal.Write(LogCategory.Operator, $"Obrisana uloga '{role.Name}'.");
    }

    /// <summary>Pravi podrazumevane uloge i prvog administratora ako nema nijednog korisnika. Vraća lozinku ako je generisana.</summary>
    public string? EnsureInitialSetup(string? configuredAdminPassword)
    {
        if (!_store.Set<Role>().Any())
        {
            var all = Permissions.All.Select(p => p.Key).ToList();
            var dispatcher = new List<string> { Permissions.OrdersEdit, Permissions.ShipmentsEdit, Permissions.ShipmentsStatus, Permissions.ManualTransaction, Permissions.QueueManage,
                Permissions.LoadingOperate, Permissions.ReceiptsOperate, Permissions.StockManage, Permissions.Devices };
            _store.Add(new Role { Name = "Administrator", Description = "Sva prava", Permissions = all });
            _store.Add(new Role { Name = "Vođa smene", Description = "Operativa i premošćenje blokada", Permissions = dispatcher.Append(Permissions.Override).ToList() });
            _store.Add(new Role { Name = "Dispečer", Description = "Operativa u dispečerskom centru", Permissions = dispatcher });
            _store.Add(new Role { Name = "Operater skladišta", Description = "Istovar i rad sa uređajima", Permissions = new() { Permissions.ReceiptsOperate, Permissions.Devices } });
            _store.Add(new Role { Name = "Pregled", Description = "Samo čitanje", Permissions = new() });
        }
        if (_store.Set<User>().Any()) return null;
        var generated = string.IsNullOrWhiteSpace(configuredAdminPassword);
        var password = generated ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('+', 'x').Replace('/', 'y') : configuredAdminPassword!;
        CheckPassword(password);
        var adminRole = _store.Set<Role>().ToList().First(r => r.Permissions.Contains(Permissions.UsersManage));
        _store.Add(new User { Username = "admin", FirstName = "Administrator", LastName = "sistema", RoleId = adminRole.Id, PasswordHash = PasswordHasher.Hash(password) });
        _journal.Write(LogCategory.System, "Kreiran početni korisnik 'admin'.");
        return generated ? password : null;
    }
}
