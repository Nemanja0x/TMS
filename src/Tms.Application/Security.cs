using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Prava koja se dodeljuju rolama. Čitanje podataka je dozvoljeno svakom prijavljenom korisniku.</summary>
public static class Permissions
{
    public const string MasterEdit = "master.edit", OrdersEdit = "orders.edit", ShipmentsEdit = "shipments.edit", ShipmentsStatus = "shipments.status",
        ManualTransaction = "transactions.manual", QueueManage = "queue.manage", LoadingOperate = "loading.operate", ReceiptsOperate = "receipts.operate",
        Override = "override", StockManage = "stock.manage", Devices = "devices", Kiosk = "kiosk", Erp = "erp", UsersManage = "users.manage", Simulator = "simulator",
        QualityManage = "quality.manage", CreditManage = "credit.manage", AppointmentsManage = "appointments.manage", BillingManage = "billing.manage", NotificationsManage = "notifications.manage", BulkOperate = "bulk.operate", EquipmentManage = "equipment.manage", ComplianceManage = "compliance.manage", NodeManage = "node.manage", CenterNode = "center.node", Assistant = "assistant.use";

    public static readonly IReadOnlyList<(string Key, string Description)> All = new (string Key, string Description)[]
    {
        (MasterEdit, "Izmena master podataka i opreme"), (OrdersEdit, "Izmena porudžbina"), (ShipmentsEdit, "Kreiranje i izmena naloga, dodavanje u red"),
        (ShipmentsStatus, "Ručna promena statusa naloga i poništavanje transakcija"), (ManualTransaction, "Ručni unos transakcije"),
        (QueueManage, "Upravljanje redom čekanja i podešavanja reda"), (LoadingOperate, "Odobravanje i prekid utovara"),
        (ReceiptsOperate, "Istovar, knjiženje prijema, povraćaj, transfer"), (Override, "Premošćenje blokada i daljinsko otvaranje rampe"),
        (StockManage, "Sublot-ovi i poravnanje zaliha"), (Devices, "Čekaonica i događaji sa uređaja (kartice, LPR)"),
        (Kiosk, "Kiosk za vozače: samo prijava karticom i potvrda naloga"),
        (Erp, "Prijem naloga iz ERP-a i ponovno slanje poruka"), (UsersManage, "Korisnici i role"), (Simulator, "Upravljanje simulatorom"),
        (QualityManage, "Kvalitet: rezultati ispitivanja i puštanje robe"), (CreditManage, "Kvote i kredit kupaca, odobravanje izuzetaka"), (AppointmentsManage, "Zakazivanje termina"),
        (BillingManage, "Ugovori, cene usluga i obračuni"),
        (NotificationsManage, "Obaveštenja, štampači i neuspela slanja"),
        (BulkOperate, "Pristan i cevovod: najave, pretovar, kontrolna lista i vreme stajanja"),
        (EquipmentManage, "Uređaji: veza, opis signala i puštanje u rad"),
        (ComplianceManage, "Propisi: akciza, poreklo biogoriva, dozvole i obuke"),
        (NodeManage, "Rad bez prekida: predaja posla rezervnom serveru"), (CenterNode, "Terminal: javljanje centru (samo za ključ terminala)"),
        (Assistant, "AI pomoćnik: pitanja, čitanje papira, predlozi i primopredaja smene")
    }.Concat(DeliveryNotesFeature.Permissions).Concat(TankWatchFeature.Permissions).Concat(PlanningFeature.Permissions).Concat(DriverAppFeature.Permissions).Concat(MaintenanceFeature.Permissions).Concat(BlendingFeature.Permissions).Concat(SitesFeature.Permissions).Concat(OnboardingFeature.Permissions).ToList();
    public static bool Exists(string key) => All.Any(p => p.Key == key);
    /// <summary>
    /// Uska prava: ključ uređaja koji ima samo njih (kiosk stoji u čekaonici, pred vozačima) vidi isključivo rute koje to pravo
    /// izričito traže. Čitanja otvorena svakom prijavljenom korisniku (nalozi, matični podaci, dnevnik) mu nisu dostupna.
    /// </summary>
    public static bool IsNarrow(string key) => key is Kiosk or CenterNode;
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

/// <summary>Podešavanja bezbednosti (odeljak Security u podešavanjima).</summary>
public class SecurityOptions
{
    public PasswordPolicy Password { get; set; } = new();
    public PinPolicy Pin { get; set; } = new();
    public SignInPolicy SignIn { get; set; } = new();
    /// <summary>Koliko dana se čuva zapis o prijavama i odjavama; 0 = trajno.</summary>
    public int SignInRetentionDays { get; set; } = 0;
}

/// <summary>Ograničenje po adresi klijenta i prijava operatera karticom.</summary>
public class SignInPolicy
{
    /// <summary>Koliko neuspelih prijava sme da stigne sa jedne adrese u zadatom vremenu, za sva imena zajedno; 0 = bez ograničenja.</summary>
    public int MaxFailuresPerAddress { get; set; } = 20;
    public int WindowMinutes { get; set; } = 10;
    public bool CardEnabled { get; set; }
    /// <summary>Bez PIN-a je dovoljna i nađena kartica, pa se isključuje samo tamo gde ekranima pristupa mali, poznat krug ljudi.</summary>
    public bool CardNeedsPin { get; set; } = true;
}

/// <summary>Broji neuspele prijave i pogrešne ključeve uređaja po adresi klijenta. Uspešna prijava ne briše brojač, da ga napadač ne bi čistio svojim nalogom.</summary>
public class SignInThrottle
{
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _failures = new(); private readonly SignInPolicy _policy; private readonly TimeProvider _clock;
    public SignInThrottle(IOptions<SecurityOptions> options, TimeProvider clock) { _policy = options.Value.SignIn; _clock = clock; }
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
    public void Check(string? address)
    {
        if (_policy.MaxFailuresPerAddress > 0 && address is not null && _failures.TryGetValue(address, out var f) && f.Count >= _policy.MaxFailuresPerAddress && f.Until > Now)
            throw new TmsException("Previše neuspelih pokušaja sa ove adrese. Pokušajte ponovo za nekoliko minuta.", 429);
    }
    public void Failed(string? address)
    {
        if (address is null) return;
        var now = Now; var until = now.AddMinutes(Math.Max(1, _policy.WindowMinutes));
        if (_failures.Count > 10_000) foreach (var old in _failures.Where(f => f.Value.Until <= now).ToList()) _failures.TryRemove(old.Key, out _);
        _failures.AddOrUpdate(address, (1, until), (_, f) => f.Until <= now ? (1, until) : (f.Count + 1, f.Until));
    }
}

/// <summary>Ograničenje pogrešnih unosa PIN-a u čekaonici.</summary>
public class PinPolicy
{
    /// <summary>Posle koliko uzastopnih pogrešnih unosa se PIN blokira; 0 = bez ograničenja.</summary>
    public int MaxAttempts { get; set; } = 5;
    /// <summary>Koliko minuta traje blokada (najmanje 1). Dispečer je može skinuti i ranije.</summary>
    public int LockMinutes { get; set; } = 5;
}

/// <summary>
/// Pravila za lozinke korisnika. Važe pri postavljanju i promeni lozinke; postojeće lozinke ostaju dok se ne promene.
/// Dužina nosi najviše, pa je najmanja dozvoljena vrednost 8 bez obzira na podešavanje.
/// </summary>
public class PasswordPolicy
{
    public const int MaxLength = 128, LowestMinLength = 8, MinDistinct = 5;
    public int MinLength { get; set; } = 10;
    public bool RequireUppercase { get; set; } = true;
    public bool RequireLowercase { get; set; } = true;
    public bool RequireDigit { get; set; } = true;
    public bool RequireSymbol { get; set; } = false;
    /// <summary>Odbija najčešće lozinke i njihove očigledne varijante (kratka ugrađena lista, ne baza procurelih lozinki).</summary>
    public bool RejectCommon { get; set; } = true;
    /// <summary>Korisnik kome je lozinku postavio neko drugi (nov nalog, reset) mora da je promeni pri prvoj prijavi.</summary>
    public bool ChangeOnFirstLogin { get; set; } = true;
    /// <summary>Posle koliko dana lozinka ističe i mora se promeniti; 0 = ne ističe.</summary>
    public int MaxAgeDays { get; set; } = 90;
    /// <summary>Koliko dana pre isteka se korisnik upozorava pri prijavi.</summary>
    public int WarnDays { get; set; } = 14;
    /// <summary>Koliko prethodnih lozinki se pamti i ne sme ponoviti; 0 = bez istorije.</summary>
    public int History { get; set; } = 5;

    public int EffectiveMinLength => Math.Max(LowestMinLength, MinLength);

    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "password", "passw0rd", "lozinka", "sifra", "qwerty", "qwertz", "qwertyuiop", "qwertzuiop", "asdfgh", "asdfghjkl", "zxcvbnm", "admin", "administrator",
        "welcome", "dobrodosli", "letmein", "iloveyou", "volimte", "monkey", "dragon", "master", "superman", "football", "fudbal", "partizan", "zvezda", "crvenazvezda",
        "beograd", "srbija", "terminal", "siterminal", "changeme", "promeni", "promenime", "korisnik", "operater", "dispecer", "test", "testtest", "abc", "abcd", "abcdef",
        "1q2w3e", "1q2w3e4r", "1q2w3e4r5t", "1qaz2wsx", "zaq12wsx", "q1w2e3r4", "aa", "aaa",
        "123456", "1234567", "12345678", "123456789", "1234567890", "0123456789", "987654321", "111111", "000000", "123123", "112233"
    };

    /// <summary>Opis pravila za prikaz korisniku.</summary>
    public string Describe()
    {
        var parts = new List<string> { $"najmanje {EffectiveMinLength} znakova" };
        if (RequireUppercase) parts.Add("veliko slovo");
        if (RequireLowercase) parts.Add("malo slovo");
        if (RequireDigit) parts.Add("cifra");
        if (RequireSymbol) parts.Add("znak koji nije slovo ni cifra");
        parts.Add("bez korisničkog imena, imena i prezimena");
        if (RejectCommon) parts.Add("ne sme biti česta lozinka");
        if (History > 0) parts.Add($"ne sme biti nijedna od prethodnih {History}");
        return string.Join(", ", parts);
    }

    /// <summary>Šta lozinka ne ispunjava; prazna lista znači da je u redu. <paramref name="personal"/> su korisničko ime, ime i prezime.</summary>
    public List<string> Problems(string? password, params string?[] personal)
    {
        var problems = new List<string>(); password ??= "";
        if (password.Length < EffectiveMinLength) problems.Add($"mora imati najmanje {EffectiveMinLength} znakova");
        if (password.Length > MaxLength) problems.Add($"sme imati najviše {MaxLength} znakova");
        if (RequireUppercase && !password.Any(char.IsUpper)) problems.Add("mora sadržati veliko slovo");
        if (RequireLowercase && !password.Any(char.IsLower)) problems.Add("mora sadržati malo slovo");
        if (RequireDigit && !password.Any(char.IsDigit)) problems.Add("mora sadržati cifru");
        if (RequireSymbol && !password.Any(c => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))) problems.Add("mora sadržati znak koji nije slovo ni cifra");
        if (password.Length > 0 && password.Distinct().Count() < MinDistinct) problems.Add($"mora imati bar {MinDistinct} različitih znakova");
        var lower = password.ToLowerInvariant();
        if (personal.Any(x => x?.Trim() is { Length: >= 4 } part && lower.Contains(part.ToLowerInvariant()))) problems.Add("ne sme sadržati korisničko ime, ime ili prezime");
        if (RejectCommon && IsCommon(lower)) problems.Add("ne sme biti česta lozinka ili njena varijanta");
        return problems;
    }

    /// <summary>Česta lozinka ili njena varijanta: poredi se bez znakova i bez cifara na početku i kraju ("Lozinka123!" je "lozinka").</summary>
    private static bool IsCommon(string lower)
    {
        var plain = new string(lower.Where(char.IsLetterOrDigit).Select(c => c switch { 'š' => 's', 'đ' => 'd', 'č' or 'ć' => 'c', 'ž' => 'z', _ => c }).ToArray());
        var core = plain.Trim("0123456789".ToCharArray());
        return Common.Contains(plain) || Common.Contains(core);
    }

    public void Check(string? password, params string?[] personal)
    {
        var problems = Problems(password, personal);
        if (problems.Count > 0) throw new TmsException("Lozinka ne ispunjava pravila: " + string.Join("; ", problems) + ".", 400, problems);
    }

    /// <summary>Nasumična lozinka koja ispunjava pravila (za početnog administratora).</summary>
    public string Generate(params string?[] personal)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789-_#";      // bez znakova koji se lako pomešaju (0/O, 1/l/I)
        var length = Math.Max(16, EffectiveMinLength);
        while (true)
        {
            var candidate = new string(Enumerable.Range(0, length).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
            if (Problems(candidate, personal).Count == 0) return candidate;
        }
    }
}

/// <summary>PIN osobe (vozača): 4 do 8 cifara. Čuva se samo heš.</summary>
public static class PinRules
{
    public static string Check(string? pin)
    {
        var value = (pin ?? "").Trim();
        if (value.Length is < 4 or > 8 || !value.All(c => c is >= '0' and <= '9')) throw new TmsException("PIN mora imati 4 do 8 cifara.");
        return value;
    }
}

/// <summary>Kada je sledeće čišćenje zapisa o prijavama na redu (jedno stanje za ceo servis).</summary>
public class SignInLogClock { public DateTime? NextCleanupUtc { get; set; } }

/// <summary>Zapis o prijavama i odjavama: uspešne prijave, odjave, neuspeli pokušaji i zaključavanja, sa adresom klijenta.</summary>
public class SignInLog
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IOperatorContext _operator; private readonly SecurityOptions _options; private readonly SignInLogClock _clock;
    public SignInLog(ITmsStore store, Journal journal, IOperatorContext op, IOptions<SecurityOptions> options, SignInLogClock clock)
    { _store = store; _journal = journal; _operator = op; _options = options.Value; _clock = clock; }

    private static string? Cut(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();

    /// <summary>Korisničko ime se čuva malim slovima i skraćeno, da se pokušaji za isto ime mogu naći bez obzira na to kako je uneto.</summary>
    public SignInEvent Record(SignInEventKind kind, int? userId, string? username, string? reason = null) => _store.Add(new SignInEvent
    {
        AtUtc = _journal.Now, Kind = kind, UserId = userId, Username = Cut(username, 64)?.ToLowerInvariant() ?? "", ClientAddress = Cut(_operator.ClientAddress, 64), ClientAgent = Cut(_operator.ClientAgent, 200), Reason = reason
    });

    public List<SignInEvent> Query(int? userId, string? username, SignInEventKind? kind, DateTime? from, DateTime? to, int take)
    {
        var q = _store.Set<SignInEvent>().AsQueryable();
        if (userId is not null) q = q.Where(e => e.UserId == userId);
        if (!string.IsNullOrWhiteSpace(username)) { var name = username.Trim().ToLowerInvariant(); q = q.Where(e => e.Username == name); }
        if (kind is not null) q = q.Where(e => e.Kind == kind);
        if (from is not null) { var f = Audit.Utc(from.Value); q = q.Where(e => e.AtUtc >= f); }
        if (to is not null) { var t = Audit.Utc(to.Value); q = q.Where(e => e.AtUtc <= t); }
        return q.OrderByDescending(e => e.Id).Take(Math.Clamp(take, 1, 1000)).ToList();
    }

    /// <summary>Poziva se iz takta servisa: jednom dnevno briše zapise starije od roka čuvanja (ako je rok zadat).</summary>
    public void Tick()
    {
        if (_options.SignInRetentionDays <= 0) return;
        var now = _journal.Now;
        if (now < (_clock.NextCleanupUtc ?? now)) return;
        _clock.NextCleanupUtc = now.AddDays(1);
        var cutoff = now.AddDays(-_options.SignInRetentionDays);
        var removed = _store.RemoveWhere<SignInEvent>(e => e.AtUtc < cutoff);
        if (removed > 0) _journal.Write(LogCategory.System, $"Obrisano {removed} zapisa o prijavama starijih od {_options.SignInRetentionDays} dana.");
    }
}

/// <summary>Pravila za JSON koji API šalje i prima.</summary>
public static class ApiJson
{
    /// <summary>Tajna polja (heš lozinke, heš PIN-a) API ne vraća i ne prima.</summary>
    public static void HideSecrets(JsonTypeInfo info)
    {
        foreach (var property in info.Properties.Where(p => p.AttributeProvider?.IsDefined(typeof(SecretAttribute), true) == true).ToList()) info.Properties.Remove(property);
    }
}

/// <param name="MustChangePassword">Korisnik ne može da nastavi rad dok ne promeni lozinku (postavio ju je neko drugi ili je istekla).</param>
/// <param name="PasswordExpiresUtc">Kada lozinka ističe; prazno ako lozinke ne ističu.</param>
/// <param name="PasswordNotice">Poruka za korisnika o lozinci (mora se promeniti, ističe uskoro); prazno ako nema šta da se kaže.</param>
/// <param name="SecondFactor">Šta prijavi još nedostaje: Code ili Setup; prazno kada je potpuna. Popunjava se samo u odgovoru na prijavu.</param>
public record UserInfo(int Id, string Username, string FirstName, string LastName, int RoleId, string Role, bool Active, DateTime? LastLoginUtc, IReadOnlyList<string> Permissions, int Version,
    bool MustChangePassword = false, DateTime? PasswordExpiresUtc = null, string? PasswordNotice = null, int? CompanyId = null, string? CardSerial = null, bool HasPin = false, string? SecondFactor = null);
public record UserInput(string Username, string FirstName, string LastName, int RoleId, bool Active, string? Password, int Version = 0, int? CompanyId = null, string? CardSerial = null, string? Pin = null);

/// <summary>Korisnici, role i prijava (3.11.4, 3.11.5).</summary>
public class UserService
{
    public const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, (int Count, DateTime Until)> Failures = new();
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly SignInLog _signIns; private readonly PasswordPolicy _policy; private readonly IOperatorContext _operator; private readonly SignInPolicy _signIn; private readonly SignInThrottle _throttle;
    public UserService(ITmsStore store, Journal journal, Audit audit, SignInLog signIns, IOptions<SecurityOptions> options, IOperatorContext op, SignInThrottle throttle)
    { _signIn = options.Value.SignIn; _throttle = throttle; _store = store; _journal = journal; _audit = audit; _signIns = signIns; _policy = options.Value.Password; _operator = op; }

    public PasswordPolicy Policy => _policy;

    public UserInfo Info(User u)
    {
        var role = _store.Find<Role>(u.RoleId);
        return new UserInfo(u.Id, u.Username, u.FirstName, u.LastName, u.RoleId, role?.Name ?? "-", u.Active, u.LastLoginUtc, u.CompanyId is not null ? new List<string>() : role?.Permissions.ToList() ?? new List<string>(), u.Version,
            MustChange(u), PasswordExpiresUtc(u), PasswordNotice(u), u.CompanyId, u.CardSerial, u.HasPin);
    }

    // ----- Lozinka: obavezna promena, istek, istorija -----
    public DateTime? PasswordExpiresUtc(User u) => _policy.MaxAgeDays > 0 && u.PasswordChangedUtc is { } changed ? changed.AddDays(_policy.MaxAgeDays) : null;
    public bool PasswordExpired(User u) => PasswordExpiresUtc(u) is { } expires && expires <= _journal.Now;
    /// <summary>Korisnik ne može da radi ništa osim promene lozinke: postavio mu ju je neko drugi ili je istekla.</summary>
    public bool MustChange(User u) => u.MustChangePassword || PasswordExpired(u);
    public string? PasswordNotice(User u)
    {
        if (u.MustChangePassword) return "Ova lozinka vam je dodeljena. Pre nastavka rada postavite svoju.";
        if (PasswordExpiresUtc(u) is not { } expires) return null;
        var days = (int)Math.Ceiling((expires - _journal.Now).TotalDays);
        return days <= 0 ? $"Lozinka je istekla (važi {_policy.MaxAgeDays} dana). Pre nastavka rada postavite novu."
            : days <= _policy.WarnDays ? $"Lozinka ističe za {days} {(days == 1 ? "dan" : "dana")}." : null;
    }

    /// <summary>
    /// Postavlja lozinku po pravilima: ne sme biti trenutna ni jedna od zapamćenih prethodnih. Kada je postavlja neko drugi
    /// (<paramref name="own"/> = false), korisnik mora da je promeni pri prvoj prijavi.
    /// </summary>
    private void SetPassword(User user, string? password, bool own)
    {
        _policy.Check(password, user.Username, user.FirstName, user.LastName);
        var history = Math.Max(0, _policy.History);
        if (user.PasswordHash.Length > 0)
        {
            if (PasswordHasher.Verify(password!, user.PasswordHash)) throw new TmsException("Nova lozinka mora biti različita od trenutne.");
            if (user.PasswordHistory.Take(history).Any(old => PasswordHasher.Verify(password!, old))) throw new TmsException($"Nova lozinka ne sme biti nijedna od prethodnih {history}.");
            user.PasswordHistory = user.PasswordHistory.Prepend(user.PasswordHash).Take(history).ToList();       // nova lista, da skladište vidi izmenu
        }
        user.PasswordHash = PasswordHasher.Hash(password!);
        user.PasswordChangedUtc = _journal.Now;
        user.MustChangePassword = !own && _policy.ChangeOnFirstLogin;
    }
    public List<UserInfo> List() => _store.Set<User>().OrderBy(u => u.Username).ToList().Select(Info).ToList();

    public UserInfo Authenticate(string? username, string? password)
    {
        var key = (username ?? "").Trim().ToLowerInvariant();
        _throttle.Check(_operator.ClientAddress);
        if (Failures.TryGetValue(key, out var f) && f.Count >= MaxFailedAttempts && f.Until > _journal.Now)
            throw new TmsException("Previše neuspelih pokušaja prijave. Pokušajte ponovo za nekoliko minuta.", 429);
        var user = _store.Set<User>().ToList().FirstOrDefault(u => u.Username.ToLowerInvariant() == key);
        // Heš se proverava i kada korisnik ne postoji, da vreme odgovora ne otkriva koja imena postoje.
        var passwordOk = PasswordHasher.Verify(password ?? "", user?.PasswordHash ?? DummyHash);
        if (!passwordOk || user is not { Active: true })
        {
            _throttle.Failed(_operator.ClientAddress);
            var failures = Failures.AddOrUpdate(key, _ => (1, _journal.Now + LockTime), (_, old) => (old.Until < _journal.Now ? 1 : old.Count + 1, _journal.Now + LockTime)).Count;
            // Razlog ostaje u zapisu (vidi ga samo ko upravlja korisnicima); onome ko se prijavljuje se ne otkriva.
            _signIns.Record(SignInEventKind.Failed, user?.Id, key, user is null ? "nepoznato korisničko ime" : !passwordOk ? "pogrešna lozinka" : "nalog nije aktivan");
            if (failures == MaxFailedAttempts) _signIns.Record(SignInEventKind.LockedOut, user?.Id, key, $"{MaxFailedAttempts} neuspelih pokušaja; prijava je blokirana {LockTime.TotalMinutes:0} min");
            _journal.Write(LogCategory.System, $"Neuspela prijava za korisničko ime '{(key.Length > 64 ? key[..64] : key)}'.");
            throw new TmsException("Korisničko ime ili lozinka nisu ispravni.", 401) { KeepChanges = true };
        }
        Failures.TryRemove(key, out _);
        user.LastLoginUtc = _journal.Now;
        user.PasswordChangedUtc ??= _journal.Now;              // nalog iz vremena pre roka važenja: rok teče od prve prijave
        _signIns.Record(SignInEventKind.SignedIn, user.Id, user.Username);
        _journal.Write(LogCategory.System, $"Prijavljen korisnik {user.Username}.");
        return Info(user);
    }

    public bool CardEnabled => _signIn.CardEnabled;
    public bool CardNeedsPin => _signIn.CardNeedsPin;
    /// <summary>Prijava karticom (i PIN-om). Kartica se ne upisuje u zapis o prijavama, jer je ona deo dokaza identiteta.</summary>
    public UserInfo AuthenticateCard(string? card, string? pin)
    {
        if (!_signIn.CardEnabled) throw new TmsException("Prijava karticom nije uključena.", 403);
        _throttle.Check(_operator.ClientAddress);
        var serial = (card ?? "").Trim(); var user = serial.Length == 0 ? null : _store.Set<User>().FirstOrDefault(u => u.CardSerial == serial); var key = "card:" + (user?.Id.ToString() ?? "-");
        if (user is not null && Failures.TryGetValue(key, out var f) && f.Count >= MaxFailedAttempts && f.Until > _journal.Now) throw new TmsException("Previše neuspelih pokušaja prijave. Pokušajte ponovo za nekoliko minuta.", 429);
        var pinOk = PasswordHasher.Verify((pin ?? "").Trim(), user?.PinHash ?? DummyHash) || !_signIn.CardNeedsPin;
        if (user is not { Active: true } || !pinOk)
        {
            _throttle.Failed(_operator.ClientAddress);
            var failures = user is null ? 0 : Failures.AddOrUpdate(key, _ => (1, _journal.Now + LockTime), (_, old) => (old.Until < _journal.Now ? 1 : old.Count + 1, _journal.Now + LockTime)).Count;
            _signIns.Record(SignInEventKind.Failed, user?.Id, user?.Username, user is null ? "nepoznata kartica" : !user.Active ? "nalog nije aktivan" : user.HasPin ? "pogrešan PIN uz karticu" : "korisnik nema PIN za karticu");
            if (failures == MaxFailedAttempts) _signIns.Record(SignInEventKind.LockedOut, user?.Id, user?.Username, $"{MaxFailedAttempts} neuspelih pokušaja; prijava je blokirana {LockTime.TotalMinutes:0} min");
            _journal.Write(LogCategory.System, "Neuspela prijava karticom.");
            throw new TmsException("Kartica ili PIN nisu ispravni.", 401) { KeepChanges = true };
        }
        Failures.TryRemove(key, out _); user.LastLoginUtc = _journal.Now;
        _signIns.Record(SignInEventKind.SignedIn, user.Id, user.Username, "karticom");
        _journal.Write(LogCategory.System, $"Prijavljen korisnik {user.Username} (kartica).");
        return Info(user);
    }
    /// <summary>Kartica i PIN. Bez kartice nema ni PIN-a; prazan PIN ostavlja postojeći.</summary>
    private void SetCard(User user, UserInput input)
    {
        var serial = string.IsNullOrWhiteSpace(input.CardSerial) ? null : input.CardSerial.Trim();
        if (serial is { Length: < 4 }) throw new TmsException("Serijski broj kartice je prekratak.");
        if (serial is not null && _store.Set<User>().Any(u => u.Id != user.Id && u.CardSerial == serial)) throw TmsException.Conflict("Kartica je već dodeljena drugom korisniku.");
        if (serial != user.CardSerial) Failures.TryRemove("card:" + user.Id, out _);
        user.PinHash = serial is null ? null : string.IsNullOrWhiteSpace(input.Pin) ? user.PinHash : PasswordHasher.Hash(PinRules.Check(input.Pin));
        user.CardSerial = serial;
    }

    /// <summary>Odjava: beleži se u zapis o prijavama. Istek sesije bez odjave se ne može zabeležiti (sesija je u kolačiću).</summary>
    public void SignOut(int userId)
    {
        if (_store.Find<User>(userId) is not { } user) return;
        _signIns.Record(SignInEventKind.SignedOut, user.Id, user.Username);
        _journal.Write(LogCategory.System, $"Odjavljen korisnik {user.Username}.");
    }
    private static readonly string DummyHash = PasswordHasher.Hash(Guid.NewGuid().ToString());


    public UserInfo Save(int id, UserInput input)
    {
        Guard.Required(input.Username, "Korisničko ime"); Guard.Required(input.FirstName, "Ime"); Guard.Required(input.LastName, "Prezime");
        var role = _store.Find<Role>(input.RoleId) ?? throw new TmsException("Polje 'Uloga' je obavezno.");
        var username = input.Username.Trim();
        if (_store.Set<User>().ToList().Any(u => u.Id != id && string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase))) throw TmsException.Conflict("Korisničko ime već postoji.");
        if (input.CompanyId is { } companyId && _store.Find<Company>(companyId)?.Types is not { } types) throw TmsException.NotFound("Kompanija");
        User user;
        if (id == 0)
        {
            user = new User { Username = username, FirstName = input.FirstName, LastName = input.LastName, RoleId = role.Id, CompanyId = input.CompanyId, Active = true };
            SetPassword(user, input.Password, own: false); SetCard(user, input);
            _store.Add(user);
            _audit.Created(user);
            _journal.Write(LogCategory.Operator, $"Dodat korisnik {user.Username} (uloga {role.Name}).");
        }
        else
        {
            user = _store.Get<User>(id);
            Concurrency.Check(user, input.Version);
            var before = Audit.Copy(user);
            var losesAdmin = (!input.Active || input.CompanyId is not null || !role.Permissions.Contains(Permissions.UsersManage)) && IsLastAdmin(user);
            if (losesAdmin) throw TmsException.Conflict("Ovo je poslednji aktivan korisnik sa pravom upravljanja korisnicima.");
            user.Username = username; user.FirstName = input.FirstName; user.LastName = input.LastName; user.RoleId = role.Id; user.CompanyId = input.CompanyId; user.Active = input.Active; SetCard(user, input);
            if (!string.IsNullOrEmpty(input.Password)) { SetPassword(user, input.Password, own: _operator.UserId == user.Id); _journal.Write(LogCategory.Operator, $"Promenjena lozinka korisniku {user.Username}."); }
            _audit.Updated(before, user);
            _journal.Write(LogCategory.Operator, $"Izmenjen korisnik {user.Username}.");
        }
        return Info(user);
    }
    private bool IsLastAdmin(User user)
    {
        bool Admin(User u) => u.Active && u.CompanyId is null && (_store.Find<Role>(u.RoleId)?.Permissions.Contains(Permissions.UsersManage) ?? false);
        return Admin(user) && !_store.Set<User>().ToList().Any(u => u.Id != user.Id && Admin(u));
    }

    public void ChangeOwnPassword(int userId, string? current, string? next)
    {
        var user = _store.Get<User>(userId);
        if (!PasswordHasher.Verify(current ?? "", user.PasswordHash)) throw new TmsException("Trenutna lozinka nije ispravna.", 403);
        var before = Audit.Copy(user);
        SetPassword(user, next, own: true);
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
                && !_store.Set<User>().ToList().Any(u => u.Active && u.CompanyId is null && u.RoleId != role.Id && (_store.Find<Role>(u.RoleId)?.Permissions.Contains(Permissions.UsersManage) ?? false)))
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
                Permissions.LoadingOperate, Permissions.ReceiptsOperate, Permissions.StockManage, Permissions.Devices,
                // Ono što menja granice, pravila i bezbednost ostaje administratoru, dok ga on ne dodeli.
                TankWatchFeature.Operate, PlanningFeature.Manage, DriverAppFeature.ManageLinks, MaintenanceFeature.Report, MaintenanceFeature.PermitRequest, OnboardingFeature.Train };
            _store.Add(new Role { Name = "Administrator", Description = "Sva prava", Permissions = all });
            _store.Add(new Role { Name = "Vođa smene", Description = "Operativa i premošćenje blokada", Permissions = dispatcher.Concat(new[] { Permissions.Override, MaintenanceFeature.Manage, MaintenanceFeature.PermitApprove, BlendingFeature.Manage }).ToList() });
            _store.Add(new Role { Name = "Dispečer", Description = "Operativa u dispečerskom centru", Permissions = dispatcher });
            _store.Add(new Role { Name = "Operater skladišta", Description = "Istovar i rad sa uređajima", Permissions = new() { Permissions.ReceiptsOperate, Permissions.Devices, TankWatchFeature.Operate, MaintenanceFeature.Report, MaintenanceFeature.PermitRequest, OnboardingFeature.Train } });
            _store.Add(new Role { Name = "Pregled", Description = "Samo čitanje", Permissions = new() });
        }
        if (_store.Set<User>().Any()) return null;
        var generated = string.IsNullOrWhiteSpace(configuredAdminPassword);
        var password = generated ? _policy.Generate("admin") : configuredAdminPassword!;
        try { _policy.Check(password, "admin"); }
        catch (TmsException ex) { throw new TmsException("Početna lozinka administratora (Security:InitialAdminPassword) nije prihvaćena. " + ex.Message, 400, ex.Details); }
        var adminRole = _store.Set<Role>().ToList().First(r => r.Permissions.Contains(Permissions.UsersManage));
        // Početnu lozinku zna onaj ko je podešavao servis (stoji u podešavanjima ili u konzoli), pa je administrator menja pri prvoj prijavi.
        var admin = new User { Username = "admin", FirstName = "System", LastName = "Administrator", RoleId = adminRole.Id };
        SetPassword(admin, password, own: false);
        _store.Add(admin);
        _journal.Write(LogCategory.System, "Kreiran početni korisnik 'admin'.");
        return generated ? password : null;
    }
}
