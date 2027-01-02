using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Izlaz u hitnom slučaju, samo iz podešavanja na serveru (Security:TwoFactor, Security:Approvals). Dok je uključen, stoji kao nalaz u pregledu bezbednosti.</summary>
public class EmergencyOptions
{
    /// <summary>Korisnička imena koja se prijavljuju bez druge potvrde.</summary>
    public List<string> Exempt { get; set; } = new();
    /// <summary>Izmene se ne zadržavaju, npr. kada je drugi administrator otišao.</summary>
    public bool ApprovalsOff { get; set; }
}

/// <summary>
/// Da li prijava sme da radi. Čita se pri svakom zahtevu sa kolačićem, na jednom mestu za lozinku, karticu, portal i nalog firme,
/// pa nijedan način prijave ne može da preskoči drugu potvrdu.
/// </summary>
public sealed class SessionGuard
{
    public const string UserClaim = "uid", FactorClaim = "mfa", CompanyClaim = "company", ProviderFactor = "provider", RequiredCode = "SECOND_FACTOR_REQUIRED", Code = "Code", Setup = "Setup";
    private readonly ITmsStore _store; private readonly SecuritySettingsService _settings; private readonly EmergencyOptions _emergency; private readonly CompanyOptions _company; private readonly SignInLog _log;
    public SessionGuard(ITmsStore store, SecuritySettingsService settings, IOptions<EmergencyOptions> emergency, IOptions<CompanyOptions> company, SignInLog log) { _store = store; _settings = settings; _emergency = emergency.Value; _company = company.Value; _log = log; }

    /// <summary>Šta prijavi nedostaje: <see cref="Code"/>, <see cref="Setup"/> ili ništa.</summary>
    public string? Needs { get; private set; }
    public bool ViaCompany { get; private set; }
    /// <summary>Razlog zbog kog prijava ne otvara rute; prazno kada je sve u redu.</summary>
    public TmsException? Stop { get; private set; }

    public UserFactor? Active(int userId) => _store.Set<UserFactor>().FirstOrDefault(f => f.UserId == userId && f.ActivatedUtc != null);
    public bool Required(User u) => u.CompanyId is null ? _settings.Current().SecondFactorRoles.Contains(u.RoleId) : _settings.Current().SecondFactorPortal;
    public bool Exempt(User u) => _emergency.Exempt.Contains(u.Username, StringComparer.OrdinalIgnoreCase);
    private string? Missing(User u, string? factor, bool company)
    {
        if (Exempt(u) || company && _company.SecondFactorAtProvider && factor == ProviderFactor) return null;
        if (Active(u.Id) is { } f) return factor == f.Stamp ? null : Code;
        return Required(u) ? Setup : null;
    }
    private bool LocalRefused(User u) => u.CompanyId is null && _company.Enabled && _settings.Current() is { LocalRestricted: true } s && !s.LocalUsers.Contains(u.Id);
    private static TmsException Refused() => new("Prijavite se nalogom firme. Lozinkom i karticom se prijavljuju samo izabrani nalozi.", 403) { KeepChanges = true };

    public void Read(User u, ClaimsPrincipal principal)
    {
        ViaCompany = principal.HasClaim(c => c.Type == CompanyClaim); Needs = Missing(u, principal.FindFirst(FactorClaim)?.Value, ViaCompany);
        Stop = !ViaCompany && LocalRefused(u) ? new("Prijavite se nalogom firme. Lozinkom i karticom se prijavljuju samo izabrani nalozi.", 401)
            : Needs is not null ? new("Prijava čeka drugu potvrdu.", 403, new[] { RequiredCode }) : null;
    }
    /// <summary>Posle ispravne lozinke ili kartice, a pre kolačića: odbija naloge koji smeju samo nalogom firme i ne otkriva prava dok druga potvrda nije data.</summary>
    public UserInfo Entering(UserInfo info)
    {
        var u = _store.Get<User>(info.Id);
        if (LocalRefused(u)) { _log.Record(SignInEventKind.Failed, u.Id, u.Username, "dozvoljena je samo prijava nalogom firme"); throw Refused(); }
        if (Missing(u, null, false) is not { } missing) return info;
        if (_store.Set<SignInEvent>().Where(e => e.UserId == u.Id && e.Kind == SignInEventKind.SignedIn).OrderByDescending(e => e.Id).FirstOrDefault() is { } entry) entry.Reason = entry.Reason is null ? "čeka drugu potvrdu" : entry.Reason + ", čeka drugu potvrdu";
        return info with { Permissions = Array.Empty<string>(), CardSerial = null, SecondFactor = missing };
    }
    /// <summary>Ko se prijavio nalogom firme ne mora da menja lozinku koju ne koristi.</summary>
    public UserInfo Shape(UserInfo info) => ViaCompany ? info with { MustChangePassword = false, PasswordExpiresUtc = null, PasswordNotice = null } : info;
}

public record FactorState(string? Needs, bool Active, DateTime? ActivatedUtc, int CodesLeft, bool Required);
/// <param name="Secret">Tajna za ručni unos u aplikaciju; prikazuje se samo sada.</param>
public record FactorSetup(string Secret, string Uri);
/// <param name="Stamp">Oznaka koju dobija prijava; ne šalje se klijentu.</param>
public record FactorResult(string Stamp, List<string> Codes);

/// <summary>Druga potvrda pri prijavi: aplikacija na telefonu koja pravi kod, i rezervni kodovi ako telefona nema.</summary>
public class SecondFactorService
{
    public const int MaxFailures = 5, LockMinutes = 5, CodeCount = 10; private const int CodeLength = 12, Iterations = 210_000;
    private static readonly TimeSpan SetupTime = TimeSpan.FromMinutes(15);
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly SignInLog _log; private readonly SignInThrottle _throttle; private readonly IOperatorContext _operator; private readonly SessionGuard _session; private readonly TerminalService _terminal; private readonly IDataProtector _protector; private readonly SecuritySettingsService _settings;
    public SecondFactorService(ITmsStore store, Journal journal, Audit audit, SignInLog log, SignInThrottle throttle, IOperatorContext op, SessionGuard session, TerminalService terminal, IDataProtectionProvider protection, SecuritySettingsService settings)
    { _store = store; _journal = journal; _audit = audit; _log = log; _throttle = throttle; _operator = op; _session = session; _terminal = terminal; _protector = protection.CreateProtector("Tms.SecondFactor"); _settings = settings; }

    private User Me => _operator.UserId is { } id ? _store.Get<User>(id) : throw new TmsException("Drugu potvrdu podešava samo prijavljen korisnik.", 403);
    private UserFactor? Mine(int userId) => _store.Set<UserFactor>().FirstOrDefault(f => f.UserId == userId);
    private byte[] Open(string secret)
    {
        try { return _protector.Unprotect(Convert.FromBase64String(secret)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { throw TmsException.Conflict("Druga potvrda ne može da se proveri, jer servis više nema ključ kojim je zaštićena. Administrator treba da je poništi."); }
    }

    public FactorState State() { var me = Me; var f = _session.Active(me.Id); return new(_session.Needs, f is not null, f?.ActivatedUtc, f?.Codes.Count ?? 0, _session.Required(me)); }

    /// <summary>Pravi novu tajnu. Ko već ima drugu potvrdu mora prvo da je dokaže, inače bi je ukradena lozinka zamenila svojom.</summary>
    public FactorSetup Begin(string? code)
    {
        var me = Me; var f = Mine(me.Id);
        if (_session.Needs == SessionGuard.Code) throw new TmsException("Prijava čeka drugu potvrdu.", 403, new[] { SessionGuard.RequiredCode });
        if (f?.ActivatedUtc is not null) Prove(f, me, code);
        _settings.RequireDurableKeys();
        var secret = RandomNumberGenerator.GetBytes(Totp.SecretBytes); f ??= _store.Add(new UserFactor { UserId = me.Id });
        f.Pending = Convert.ToBase64String(_protector.Protect(secret)); f.PendingUtc = _journal.Now;
        var text = Totp.ToBase32(secret); string issuer = Uri.EscapeDataString("TMS " + _terminal.Current().Name), account = Uri.EscapeDataString(me.Username);
        return new(text, $"otpauth://totp/{issuer}:{account}?secret={text}&issuer={issuer}&algorithm=SHA1&digits={Totp.Digits}&period={Totp.StepSeconds}");
    }

    public FactorResult Enable(string? code)
    {
        var me = Me; var f = Mine(me.Id); if (_session.Needs == SessionGuard.Code) throw new TmsException("Prijava čeka drugu potvrdu.", 403, new[] { SessionGuard.RequiredCode });
        if (f?.Pending is null || f.PendingUtc is not { } since || since + SetupTime < _journal.Now) throw TmsException.Conflict("Podešavanje je isteklo. Počnite ponovo.");
        Limit(f);
        if (Totp.Match(Open(f.Pending), Clean(code), _journal.Now, 0) is not { } step) throw Fail(f, me);
        var before = Audit.Copy(f);
        f.Secret = f.Pending; f.Pending = null; f.PendingUtc = null; f.ActivatedUtc = _journal.Now; f.Stamp = Guid.NewGuid().ToString("N"); f.LastStep = step; f.Failures = 0; f.LockedUntilUtc = null;
        var codes = NewCodes(f); _audit.Updated(before, f); _journal.Write(LogCategory.Operator, $"Korisnik {me.Username} je uključio drugu potvrdu."); return new(f.Stamp, codes);
    }

    /// <summary>Kod uz prijavu. Vraća oznaku kojom prijava postaje potpuna.</summary>
    public string Verify(string? code)
    {
        var me = Me; var f = _session.Active(me.Id) ?? throw TmsException.Conflict("Druga potvrda nije uključena.");
        var backup = Prove(f, me, code); _log.Record(SignInEventKind.SignedIn, me.Id, me.Username, backup ? "druga potvrda, rezervni kod" : "druga potvrda");
        if (backup) _journal.Write(LogCategory.System, $"Korisnik {me.Username} je iskoristio rezervni kod; preostalo ih je {f.Codes.Count}.");
        return f.Stamp;
    }
    public List<string> RenewCodes(string? code)
    {
        var me = Me; var f = _session.Active(me.Id) ?? throw TmsException.Conflict("Druga potvrda nije uključena."); Prove(f, me, code);
        var codes = NewCodes(f); _journal.Write(LogCategory.Operator, $"Korisnik {me.Username} je napravio nove rezervne kodove."); return codes;
    }
    public void Disable(string? code)
    {
        var me = Me; var f = _session.Active(me.Id) ?? throw TmsException.Conflict("Druga potvrda nije uključena.");
        if (_session.Required(me)) throw TmsException.Conflict("Vašoj ulozi je druga potvrda obavezna i ne može da se isključi.");
        Prove(f, me, code); Remove(f); _journal.Write(LogCategory.Operator, $"Korisnik {me.Username} je isključio drugu potvrdu.");
    }
    /// <summary>Administrator poništava tuđu drugu potvrdu, npr. kada je telefon izgubljen. Ako je obavezna, korisnik je pri sledećoj prijavi podešava ponovo.</summary>
    public void Reset(int userId)
    {
        if (_operator.UserId is not { } admin) throw new TmsException("Drugu potvrdu poništava samo prijavljen administrator.", 403);
        if (admin == userId) throw TmsException.Conflict("Svoju drugu potvrdu isključite kodom, na svom nalogu.");
        var user = _store.Get<User>(userId); Remove(Mine(userId) ?? throw TmsException.Conflict("Druga potvrda nije uključena."));
        _journal.Write(LogCategory.Operator, $"Korisniku {user.Username} je poništena druga potvrda.");
    }
    private void Remove(UserFactor f) { _audit.Deleted(f); _store.Remove(f); }

    // ----- Provera koda -----
    private static string Clean(string? code) => new string((code ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    private void Limit(UserFactor f)
    {
        _throttle.Check(_operator.ClientAddress);
        if (f.LockedUntilUtc > _journal.Now) throw new TmsException($"Previše pogrešnih kodova. Pokušajte ponovo za {Math.Ceiling((f.LockedUntilUtc.Value - _journal.Now).TotalMinutes):0} min.", 429);
    }
    /// <summary>Prima kod iz aplikacije ili rezervni kod; vraća da li je bio rezervni. Svaki važi jednom.</summary>
    private bool Prove(UserFactor f, User user, string? code)
    {
        Limit(f); var given = Clean(code); var backup = false;
        if (given.Length == Totp.Digits && Totp.Match(Open(f.Secret!), given, _journal.Now, f.LastStep) is { } step) f.LastStep = step;
        else if (given.Length == CodeLength && f.Codes.FirstOrDefault(c => CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(c), Hash(given, f.CodeSalt))) is { } used) { f.Codes = f.Codes.Where(c => c != used).ToList(); backup = true; }
        else throw Fail(f, user);
        f.Failures = 0; f.LockedUntilUtc = null; return backup;
    }
    /// <summary>Svakih pet pogrešnih kodova prijava stoji: prvo pet minuta, pa svaki put duplo duže, najviše jedan dan.</summary>
    private TmsException Fail(UserFactor f, User user)
    {
        f.Failures++; _throttle.Failed(_operator.ClientAddress); _log.Record(SignInEventKind.Failed, user.Id, user.Username, "pogrešan ili već iskorišćen kod druge potvrde");
        if (f.Failures % MaxFailures == 0)
        {
            var minutes = (int)Math.Min(24 * 60, LockMinutes * Math.Pow(2, Math.Min(20, f.Failures / MaxFailures - 1))); f.LockedUntilUtc = _journal.Now.AddMinutes(minutes);
            _log.Record(SignInEventKind.LockedOut, user.Id, user.Username, $"{f.Failures} pogrešnih kodova; druga potvrda je blokirana {minutes} min");
        }
        return new("Kod nije ispravan ili je već iskorišćen.", 403) { KeepChanges = true };
    }
    private static byte[] Hash(string code, string salt) => Rfc2898DeriveBytes.Pbkdf2(code, Convert.FromBase64String(salt), Iterations, HashAlgorithmName.SHA256, 32);
    private static List<string> NewCodes(UserFactor f)
    {
        // Kodovi su nasumični (60 bita), pa dele so: provera tada radi jedan skup račun, a ne deset.
        f.CodeSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)); var codes = Enumerable.Range(0, CodeCount).Select(_ => Totp.ToBase32(RandomNumberGenerator.GetBytes(8))[..CodeLength]).ToList();
        f.Codes = codes.Select(c => Convert.ToBase64String(Hash(c, f.CodeSalt))).ToList(); return codes.Select(c => $"{c[..4]}-{c[4..8]}-{c[8..]}").ToList();
    }
}
