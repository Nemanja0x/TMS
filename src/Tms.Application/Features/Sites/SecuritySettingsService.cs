using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Bezbednosna podešavanja. Dok ih niko ne sačuva, prijava i izmene rade kao i ranije.</summary>
public class SecuritySettingsService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly CompanyOptions _company; private readonly IConfiguration? _config;
    public SecuritySettingsService(ITmsStore store, Journal journal, Audit audit, IOptions<CompanyOptions> company, IServiceProvider sp) { _store = store; _journal = journal; _audit = audit; _company = company.Value; _config = (IConfiguration?)sp.GetService(typeof(IConfiguration)); }

    public SecuritySettings Current() => _store.Set<SecuritySettings>().OrderBy(x => x.Id).FirstOrDefault() ?? new SecuritySettings();

    /// <summary>Podaci ostaju posle ponovnog pokretanja, a ključevi za zaštitu možda ne: tada bi svi ostali bez druge potvrde.</summary>
    public bool KeysDurable => !(string.Equals(_config?["Persistence:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(_config?["Persistence:SnapshotFile"])) || !string.IsNullOrWhiteSpace(_config?["Security:KeysFolder"]);
    public void RequireDurableKeys() { if (!KeysDurable) throw TmsException.Conflict("Pre druge potvrde na serveru treba podesiti folder za ključeve (Security:KeysFolder); bez njega bi posle ponovnog pokretanja niko ne bi mogao da se prijavi."); }

    public List<User> Holders(string permission)
    {
        var roles = _store.Set<Role>().ToList().Where(r => r.Permissions.Contains(permission)).Select(r => r.Id).ToHashSet();
        return _store.Set<User>().Where(u => u.Active && u.CompanyId == null).ToList().Where(u => roles.Contains(u.RoleId)).ToList();
    }

    public SecuritySettings Save(SecuritySettings input)
    {
        var old = _store.Set<SecuritySettings>().OrderBy(x => x.Id).FirstOrDefault(); if (old is not null) Concurrency.Check(old, input.Version);
        input.SecondFactorRoles = input.SecondFactorRoles.Distinct().Order().ToList(); input.Approvals = input.Approvals.Distinct().Order(StringComparer.Ordinal).ToList(); input.LocalUsers = input.LocalUsers.Distinct().Order().ToList();
        foreach (var role in input.SecondFactorRoles.Concat(input.Groups.Select(g => g.RoleId)).Distinct()) _store.Get<Role>(role);
        if (input.SecondFactorRoles.Count > 0 || input.SecondFactorPortal) RequireDurableKeys();
        if (input.ApprovalHours is < 1 or > 720) throw new TmsException("Rok za odobrenje je od 1 do 720 sati.");
        if (input.InactiveDays < 1 || input.KeyMaxAgeDays < 1) throw new TmsException("Broj dana mora biti veći od nule.");
        if (input.Approvals.FirstOrDefault(k => ApprovalKinds.All.All(x => x.Key != k)) is { } unknown) throw new TmsException($"Nepoznata vrsta izmene '{unknown}'.");
        if (input.Approvals.Count > 0 && !input.Approvals.Contains(ApprovalKinds.Access)) throw new TmsException("Uz odobravanje mora biti uključeno i odobravanje korisnika i uloga; inače bi neko mogao da napravi drugi nalog i odobri sam sebi.");
        foreach (var kind in ApprovalKinds.All.Where(k => input.Approvals.Contains(k.Key)))
            if (Holders(kind.Permission).Count < 2) throw TmsException.Conflict($"Za odobravanje su potrebna bar dva aktivna zaposlena sa pravom: {Permissions.All.First(p => p.Key == kind.Permission).Description}.");
        foreach (var g in input.Groups) { Guard.Required(g.Group, "Grupa"); g.Group = g.Group.Trim(); g.Note = string.IsNullOrWhiteSpace(g.Note) ? null : g.Note.Trim(); }
        if (input.Groups.GroupBy(g => g.Group, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new TmsException("Ista grupa je uneta dvaput.");
        foreach (var id in input.LocalUsers) _store.Get<User>(id);
        if (input.LocalRestricted)
        {
            if (!_company.Enabled) throw TmsException.Conflict("Prijava nalogom firme nije podešena, pa lokalna ne može da se ograniči.");
            if (!Holders(Permissions.UsersManage).Any(u => input.LocalUsers.Contains(u.Id))) throw TmsException.Conflict("Bar jedan administrator mora da zadrži prijavu lozinkom, za slučaj da nalog firme ne radi.");
        }
        if (old is null) { input.Id = 0; _store.Add(input); _audit.Created(input); }
        else { input.Id = old.Id; var changes = Audit.Diff(old, input); _store.Update(input); _audit.Updated(_store.Get<SecuritySettings>(old.Id), changes); }
        _journal.Write(LogCategory.Operator, "Izmenjena bezbednosna podešavanja."); return Current();
    }
}
