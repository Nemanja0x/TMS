using Tms.Domain;

namespace Tms.Application;

/// <summary>Prijava nalogom firme preko OpenID Connect-a (odeljak Security:Oidc). Bez adrese i oznake klijenta je isključena. Tajna se čita samo iz okruženja (TMS_OIDC_CLIENT_SECRET).</summary>
public class CompanyOptions
{
    /// <summary>Adresa izdavača, npr. https://login.microsoftonline.com/{oznaka firme}/v2.0.</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Šta piše na dugmetu pri prijavi.</summary>
    public string Name { get; set; } = "";
    public string GroupsClaim { get; set; } = "groups";
    /// <summary>Drugu potvrdu traži izdavač naloga, pa je servis ne traži ponovo. Uključiti samo ako je tamo obavezna.</summary>
    public bool SecondFactorAtProvider { get; set; }
    public bool Enabled => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientId);
}
/// <param name="GroupsMissing">Izdavač je javio da grupa ima previše i da ih ne šalje.</param>
/// <param name="Methods">Kako je nalog potvrđen kod izdavača (amr), ako je to poslao.</param>
public record CompanyAccount(string Issuer, string Subject, string? Email, string? Name, List<string> Groups, bool GroupsMissing, List<string> Methods);
public record CompanyEntry(User? User, string? Problem, bool FactorDone);
public record LinkInput(int IdentityId, int? UserId, int Version);

/// <summary>Povezuje nalog firme sa korisnikom TMS-a. Nalog koji nije povezan ne ulazi, ni kada mu je mejl isti kao kod nekog korisnika.</summary>
public class CompanySignInService
{
    public const int MaxUnlinked = 200;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly SignInLog _log; private readonly SecuritySettingsService _settings; private readonly CompanyOptions _options; private readonly IOperatorContext _operator;
    public CompanySignInService(ITmsStore store, Journal journal, Audit audit, SignInLog log, SecuritySettingsService settings, Microsoft.Extensions.Options.IOptions<CompanyOptions> options, IOperatorContext op) { _store = store; _journal = journal; _audit = audit; _log = log; _settings = settings; _options = options.Value; _operator = op; }
    private static string? Cut(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > 200 ? s.Trim()[..200] : s.Trim();

    public CompanyEntry Enter(CompanyAccount a)
    {
        if (string.IsNullOrWhiteSpace(a.Issuer) || string.IsNullOrWhiteSpace(a.Subject)) return new(null, "failed", false);
        var x = _store.Set<CompanyIdentity>().FirstOrDefault(i => i.Issuer == a.Issuer && i.Subject == a.Subject); var now = _journal.Now;
        if (x is null)
        {
            // Nepovezanih naloga se čuva ograničen broj, da ih neko iz firme ne bi gomilao.
            foreach (var old in _store.Set<CompanyIdentity>().Where(i => i.UserId == null).OrderByDescending(i => i.Id).Skip(MaxUnlinked - 1).ToList()) _store.Remove(old);
            x = _store.Add(new CompanyIdentity { Issuer = a.Issuer, Subject = a.Subject, FirstSeenUtc = now });
        }
        x.LastSeenUtc = now; x.Email = Cut(a.Email); x.Name = Cut(a.Name); x.Groups = a.Groups.Take(50).ToList();
        CompanyEntry No(string code, string reason, User? u = null) { _log.Record(SignInEventKind.Failed, u?.Id, u?.Username ?? x.Email, reason); return new(null, code, false); }
        if (_store.Find<User>(x.UserId) is not { } user) return No("unlinked", "nalog firme nije povezan sa korisnikom");
        if (!user.Active || user.CompanyId is not null) return No("inactive", "nalog nije aktivan", user);
        var rules = _settings.Current().Groups;
        if (rules.Count > 0)
        {
            if (rules.FirstOrDefault(g => a.Groups.Contains(g.Group, StringComparer.OrdinalIgnoreCase)) is not { } rule) return No("group", a.GroupsMissing ? "izdavač nije poslao grupe, jer ih je previše" : "nalog firme nije ni u jednoj grupi koja otvara TMS", user);
            if (rule.RoleId != user.RoleId)
            {
                if (_store.Find<Role>(rule.RoleId) is not { } role) return No("group", "uloga iz pravila za grupe ne postoji", user);
                if (!role.Permissions.Contains(Permissions.UsersManage) && _settings.Holders(Permissions.UsersManage) is [var last] && last.Id == user.Id) return No("lastadmin", "grupa bi poslednjem administratoru oduzela prava", user);
                var before = Audit.Copy(user); user.RoleId = role.Id; _audit.Updated(before, user); _journal.Write(LogCategory.System, $"Korisniku {user.Username} je uloga postavljena na '{role.Name}' po grupi naloga firme.");
            }
        }
        user.LastLoginUtc = now; _log.Record(SignInEventKind.SignedIn, user.Id, user.Username, "nalogom firme"); _journal.Write(LogCategory.System, $"Prijavljen korisnik {user.Username} (nalog firme).");
        return new(user, null, _options.SecondFactorAtProvider && (a.Methods.Count == 0 || a.Methods.Contains("mfa")));
    }

    public List<CompanyIdentity> List() => _store.Set<CompanyIdentity>().OrderByDescending(i => i.Id).Take(500).ToList();
    /// <summary>Povezuje nalog firme sa korisnikom, ili ga odvaja (prazan korisnik).</summary>
    public CompanyIdentity Link(LinkInput r)
    {
        var x = _store.Get<CompanyIdentity>(r.IdentityId); Concurrency.Check(x, r.Version); var before = Audit.Copy(x);
        if (r.UserId is { } id)
        {
            var user = _store.Get<User>(id); if (user.CompanyId is not null) throw TmsException.Conflict("Nalog firme se povezuje samo sa zaposlenim na terminalu, ne sa korisnikom portala.");
            if (_store.Set<CompanyIdentity>().Any(i => i.UserId == id && i.Id != x.Id)) throw TmsException.Conflict("Korisnik je već povezan sa drugim nalogom firme. Prvo odvojite taj nalog.");
            x.UserId = id; x.LinkedUtc = _journal.Now; x.LinkedBy = _operator.Name; _journal.Write(LogCategory.Operator, $"Korisnik {user.Username} je povezan sa nalogom firme {x.Email ?? x.Subject}.");
        }
        else { x.UserId = null; x.LinkedUtc = null; x.LinkedBy = null; _journal.Write(LogCategory.Operator, $"Nalog firme {x.Email ?? x.Subject} je odvojen od korisnika."); }
        _audit.Updated(before, x); return x;
    }
}
