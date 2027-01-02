using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

public enum SecurityLevel { High, Medium, Low }
/// <param name="Advice">Šta uraditi.</param>
/// <param name="Route">Ekran na kome se rešava; prazno kada se menja podešavanje na serveru.</param>
/// <param name="Items">Na koga ili na šta se odnosi.</param>
public record SecurityFinding(string Code, SecurityLevel Level, string Text, string Advice, string? Route, List<string> Items);
public record SecurityOverview(DateTime AtUtc, List<SecurityFinding> Findings, int Users, int WithSecondFactor, bool CompanySignIn, ChainCheck Chain);

/// <summary>Rezultat provere koja je preskupa za svako otvaranje ekrana, i vreme sledećih poslova.</summary>
public class SitesClock
{
    public DateTime NextFastUtc { get; set; } public DateTime NextSlowUtc { get; set; } public DateTime NextReportUtc { get; set; } public DateTime NextChainUtc { get; set; }
    public ChainCheck? Chain { get; set; } public CenterMore? More { get; set; }
    /// <summary>Ključevi provereni od pokretanja servisa (heš), da se spora provera ne ponavlja.</summary>
    public HashSet<string> Keys { get; } = new();
}

/// <summary>Stanje bezbednosti na jednom mestu, po pravilima iz podataka i podešavanja servisa. Ništa ne menja.</summary>
public class SecurityReview
{
    /// <summary>Kraći ključ uređaja se može pogoditi; uputstvo traži bar 32 nasumična znaka.</summary>
    public const int MinKeyLength = 32;
    private sealed class KeyEntry { public string Name { get; set; } = ""; public string Key { get; set; } = ""; public List<string> Permissions { get; set; } = new(); }
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly SecuritySettingsService _settings; private readonly IPortModes? _ports; private readonly IConfiguration? _config; private readonly CompanyOptions _company; private readonly EmergencyOptions _emergency; private readonly AuditChain _chain; private readonly SitesClock _clock; private readonly UserService _users;
    public SecurityReview(ITmsStore store, Journal journal, SecuritySettingsService settings, IOptions<CompanyOptions> company, IOptions<EmergencyOptions> emergency, AuditChain chain, SitesClock clock, UserService users, IServiceProvider sp)
    { _store = store; _journal = journal; _settings = settings; _company = company.Value; _emergency = emergency.Value; _chain = chain; _clock = clock; _users = users; _ports = (IPortModes?)sp.GetService(typeof(IPortModes)); _config = (IConfiguration?)sp.GetService(typeof(IConfiguration)); }

    private static readonly (string Port, string Title)[] Ports = { ("PresetController", "Računar protoka"), ("TankGauging", "Merenje rezervoara"), ("FieldDevices", "Kartice, rampe i vage"), ("RailScale", "Vaga za vagone"), ("Erp", "Veza sa ERP-om"), ("Printer", "Štampači"), ("Webhook", "Obaveštenja na adresu"), ("Email", "Mejl"), ("Excise", "Državni sistem za akcize"), ("DeliveryNotes", "Portal za e-otpremnice") };
    private List<KeyEntry> Keys() => (_config?.GetSection("Security:ApiKeys").Get<List<KeyEntry>>() ?? new()).Where(k => k.Key.Length > 0).ToList();
    private bool Flag(string key) => bool.TryParse(_config?[key], out var v) && v;

    /// <param name="https">Da li je ovaj zahtev stigao šifrovanom vezom; null kada pregled ne traži korisnik.</param>
    public List<SecurityFinding> Findings(bool? https)
    {
        var list = new List<SecurityFinding>(); var now = _journal.Now; var settings = _settings.Current(); var users = _store.Set<User>().Where(u => u.Active).OrderBy(u => u.Id).ToList(); var roles = _store.Set<Role>().ToList().ToDictionary(r => r.Id);
        void Add(string code, SecurityLevel level, string text, string advice, string? route, IEnumerable<string>? items = null) => list.Add(new(code, level, text, advice, route, items?.Take(50).ToList() ?? new()));
        bool Can(User u, string permission) => u.CompanyId is null && roles.GetValueOrDefault(u.RoleId)?.Permissions.Contains(permission) == true;

        // ----- Nalozi -----
        var assigned = users.Where(u => u.MustChangePassword).ToList(); if (assigned.Count > 0) Add("assigned-password", assigned.Any(u => Can(u, Permissions.UsersManage)) ? SecurityLevel.High : SecurityLevel.Medium, $"Naloga koji još imaju dodeljenu lozinku: {assigned.Count}.", "Zamolite korisnike da se prijave i postave svoju lozinku, ili isključite naloge koji se ne koriste.", "/korisnici", assigned.Select(u => u.Username));
        if (!string.IsNullOrEmpty(_config?["Security:InitialAdminPassword"])) Add("initial-password", SecurityLevel.High, "Početna lozinka administratora još stoji u podešavanjima servisa.", "Obrišite Security:InitialAdminPassword iz podešavanja; potrebna je samo pri prvom pokretanju.", null);
        var idle = users.Where(u => (u.LastLoginUtc ?? u.PasswordChangedUtc) is not { } seen || seen < now.AddDays(-settings.InactiveDays)).ToList(); if (idle.Count > 0) Add("inactive", SecurityLevel.Medium, $"Aktivnih naloga koji se nisu prijavili duže od {settings.InactiveDays} dana: {idle.Count}.", "Isključite naloge ljudi koji više ne rade na terminalu.", "/korisnici", idle.Select(u => u.Username));
        var factors = _store.Set<UserFactor>().Where(f => f.ActivatedUtc != null).Select(f => f.UserId).ToHashSet(); var bare = users.Where(u => !factors.Contains(u.Id)).ToList();
        if (bare.Where(u => Can(u, Permissions.UsersManage) || Can(u, SitesFeature.SecurityManage)).ToList() is { Count: > 0 } admins) Add("admin-factor", SecurityLevel.High, $"Administratora bez druge potvrde pri prijavi: {admins.Count}.", "Svaki administrator uključuje drugu potvrdu na svom nalogu; u podešavanjima je možete učiniti obaveznom.", "/bezbednost", admins.Select(u => u.Username));
        if (bare.Where(u => u.CompanyId is null && !Can(u, Permissions.UsersManage) && !Can(u, SitesFeature.SecurityManage)).ToList() is { Count: > 0 } others) Add("factor", SecurityLevel.Low, $"Zaposlenih bez druge potvrde pri prijavi: {others.Count}.", "Uključite obavezu za uloge koje menjaju naloge, stanje ili podešavanja.", "/bezbednost", others.Select(u => u.Username));
        if (_users.CardEnabled && !_users.CardNeedsPin) Add("card-pin", SecurityLevel.High, "Prijava karticom ne traži PIN, pa je dovoljna i nađena kartica.", "Uključite Security:SignIn:CardNeedsPin.", null);

        // ----- Ključevi uređaja -----
        var keys = Keys(); var seen = _store.Set<DeviceKeySeen>().ToList().ToDictionary(k => k.Name, StringComparer.Ordinal);
        var old = keys.Where(k => seen.GetValueOrDefault(k.Name) is { } s && s.FirstSeenUtc < now.AddDays(-settings.KeyMaxAgeDays)).ToList(); if (old.Count > 0) Add("old-keys", SecurityLevel.Medium, $"Ključeva uređaja starijih od {settings.KeyMaxAgeDays} dana: {old.Count}.", "Napravite nov ključ, upišite ga u podešavanja i na uređaj, pa obrišite stari.", null, old.Select(k => k.Name));
        var weak = keys.Where(k => k.Key.Length < MinKeyLength).ToList(); if (weak.Count > 0) Add("short-keys", SecurityLevel.High, $"Ključeva uređaja kraćih od {MinKeyLength} znaka: {weak.Count}.", "Zamenite ih dugim nasumičnim ključevima.", null, weak.Select(k => k.Name));
        var strong = keys.Where(k => k.Permissions.Contains(Permissions.UsersManage) || k.Permissions.Contains(SitesFeature.SecurityManage)).ToList(); if (strong.Count > 0) Add("admin-keys", SecurityLevel.High, $"Ključeva uređaja koji smeju da menjaju korisnike ili bezbednost: {strong.Count}.", "Ključ nema drugu potvrdu. Oduzmite mu ta prava i ostavite samo ona koja uređaju trebaju.", null, strong.Select(k => k.Name));

        // ----- Veze -----
        if (https == false) Add("http", SecurityLevel.High, "Ovaj ekran je otvoren preko nešifrovane veze.", "Uključite HTTPS na servisu ili na posredniku ispred njega; uputstvo je u dokumentu o postavljanju.", null);
        var plain = new List<string>(); string security = _config?["Integration:OpcUa:SecurityPolicy"] ?? "";
        if (!string.IsNullOrWhiteSpace(_config?["Integration:OpcUa:EndpointUrl"]) && (security.Trim().ToLowerInvariant() is "" or "none" || Flag("Integration:OpcUa:TrustAnyServerCertificate"))) plain.Add("OPC UA");
        if (!string.IsNullOrWhiteSpace(_config?["Center:Url"]) && Flag("Center:AllowHttp")) plain.Add("Centar"); if (Flag("Webhooks:AllowHttp")) plain.Add("Obaveštenja na adresu"); if (!string.IsNullOrWhiteSpace(_config?["Email:Host"]) && _config?["Email:StartTls"] is { } tls && !Flag("Email:StartTls") && tls.Length > 0) plain.Add("Mejl");
        if (string.Equals(_config?["Persistence:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase) && RemotePlainDatabase(_config?["ConnectionStrings:Tms"] ?? "")) plain.Add("Baza");
        if (plain.Count > 0) Add("plain-links", SecurityLevel.High, $"Veza bez šifrovanja ili provere sertifikata: {plain.Count}.", "Uključite šifrovanje na obe strane; na istom računaru ili zatvorenoj mreži zapišite zašto je ostalo tako.", null, plain);
        var simulated = Ports.Where(p => _ports?.Live(p.Port) == false).Select(p => p.Title).ToList(); if (simulated.Count > 0) Add("simulation", SecurityLevel.Low, $"Priključaka koji rade u simulaciji: {simulated.Count}.", "Za stvaran rad ih prebacite u produkciju; dok je simulacija, podaci sa njih nisu stvarni.", null, simulated);

        // ----- Izlazi u nuždi i odobravanje -----
        if (_emergency.Exempt.Count > 0) Add("factor-exempt", SecurityLevel.High, $"Naloga koji su podešavanjem na serveru izuzeti od druge potvrde: {_emergency.Exempt.Count}.", "Kada hitan slučaj prođe, obrišite Security:TwoFactor:Exempt.", null, _emergency.Exempt);
        if (_emergency.ApprovalsOff && settings.Approvals.Count > 0) Add("approvals-off", SecurityLevel.High, "Odobravanje drugog lica je isključeno podešavanjem na serveru.", "Kada hitan slučaj prođe, obrišite Security:Approvals:Disabled.", null);
        foreach (var k in ApprovalKinds.All.Where(k => settings.Approvals.Contains(k.Key) && _settings.Holders(k.Permission).Count < 2)) Add("approvers-" + k.Key, SecurityLevel.High, $"Nema dva zaposlena koji mogu da odobravaju: {k.Title}.", "Dajte pravo još jednom zaposlenom; inače izmena ne može da prođe.", "/korisnici");
        if (_company.Enabled && !settings.LocalRestricted) Add("local", SecurityLevel.Low, "Prijava nalogom firme radi, a lozinkom i dalje mogu svi.", "Kada svi pređu na nalog firme, ograničite prijavu lozinkom na naloge za hitan slučaj.", "/bezbednost");
        if (!_settings.KeysDurable) Add("keys-folder", SecurityLevel.Medium, "Ključevi za zaštitu podataka nemaju svoj folder.", "Podesite Security:KeysFolder; bez njega prijave i druga potvrda možda neće važiti posle ponovnog pokretanja.", null);
        if (Chain() is { Ok: false } broken) Add("chain", SecurityLevel.High, broken.Text, "Uporedite istoriju izmena sa ranijim izvozom i utvrdite ko je imao pristup bazi.", "/bezbednost");
        return list.OrderBy(f => f.Level).ToList();
    }
    private static bool RemotePlainDatabase(string connection)
    {
        var parts = connection.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0].Trim().Replace(" ", "").ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last()[1].Trim().ToLowerInvariant());
        var host = parts.GetValueOrDefault("host") ?? parts.GetValueOrDefault("server") ?? ""; return host is not ("" or "localhost" or "127.0.0.1" or "::1") && parts.GetValueOrDefault("sslmode") is not ("require" or "verifyca" or "verify-ca" or "verifyfull" or "verify-full");
    }
    /// <summary>Lanac se ovde proverava na najnovijim zapisima, najviše jednom na sat; ceo se proverava na zahtev.</summary>
    public ChainCheck Chain(bool fresh = false) => fresh || _clock.Chain is null ? _clock.Chain = _chain.Verify(5000) : _clock.Chain;
    public SecurityOverview Overview(bool https)
    {
        var users = _store.Set<User>().Where(u => u.Active).Select(u => u.Id).ToHashSet(); var chain = Chain(fresh: true);
        return new(_journal.Now, Findings(https), users.Count, _store.Set<UserFactor>().Where(f => f.ActivatedUtc != null).Select(f => f.UserId).ToList().Count(users.Contains), _company.Enabled, chain);
    }

    /// <summary>Pamti kada je koji ključ uređaja prvi put viđen. Poredi se najviše jedan ključ po pozivu, jer je heš namerno spor.</summary>
    public void WatchKeys()
    {
        var keys = Keys(); var known = _store.Set<DeviceKeySeen>().ToList(); foreach (var gone in known.Where(k => keys.All(x => x.Name != k.Name))) _store.Remove(gone);
        foreach (var k in keys)
        {
            var mark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(k.Name + "\n" + k.Key))); if (!_clock.Keys.Add(mark)) continue;
            var x = known.FirstOrDefault(y => y.Name == k.Name); if (x is null) _store.Add(new DeviceKeySeen { Name = k.Name, Hash = PasswordHasher.Hash(k.Key), FirstSeenUtc = _journal.Now });
            else if (!PasswordHasher.Verify(k.Key, x.Hash)) { x.Hash = PasswordHasher.Hash(k.Key); x.FirstSeenUtc = _journal.Now; }
            return;
        }
    }
}
