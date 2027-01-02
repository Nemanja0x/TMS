using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Tms.Api;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Više terminala i bezbednost za velike kupce (krug 16).</summary>
public class SitesTests
{
    private const string AdminPassword = "Probna-Lozinka-Testa-2026", UserPassword = "Druga-Lozinka-Testa-2026", DeviceKey = "kljuc-uredjaja-za-test-duzi-od-32-znaka";
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    // ---------- Pomoć ----------
    private sealed class Service : IDisposable
    {
        public readonly TestWorld.TestClock Clock = new(); public readonly WebApplicationFactory<Program> App;
        public Service(Dictionary<string, string>? settings = null, Action<IServiceCollection>? more = null)
        {
            App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", AdminPassword).UseSetting("Security:Password:ChangeOnFirstLogin", "false")
                    .UseSetting("Security:SignIn:CardEnabled", "true").UseSetting("Security:ApiKeys:0:Name", "uredjaj").UseSetting("Security:ApiKeys:0:Key", DeviceKey).UseSetting("Security:ApiKeys:0:Permissions:0", "users.manage").UseSetting("Security:ApiKeys:0:Permissions:1", "security.manage");
                foreach (var (k, v) in settings ?? new()) b.UseSetting(k, v);
                b.ConfigureTestServices(s => { s.AddSingleton<TimeProvider>(Clock); more?.Invoke(s); });
            });
        }
        public HttpClient Client(string? key = null) { var c = App.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") }); c.DefaultRequestHeaders.Add("X-Tms-Client", "test"); if (key is not null) c.DefaultRequestHeaders.Add("X-Api-Key", key); return c; }
        public async Task<HttpClient> SignedIn(string name = "admin", string password = AdminPassword) { var c = Client(); Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { username = name, password })).StatusCode); return c; }
        public async Task<int> RoleId(HttpClient admin, string name) => (await Read(await admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();
        public async Task<int> NewUser(HttpClient admin, string name, string role, int? company = null, string? card = null)
        {
            var r = await admin.PostAsJsonAsync("/api/users", new { username = name, firstName = "Ana", lastName = "Probić", roleId = await RoleId(admin, role), active = true, password = UserPassword, companyId = company, cardSerial = card, pin = card is null ? null : "4826" });
            True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync()); return (await Read(r)).GetProperty("id").GetInt32();
        }
        public async Task Settings(HttpClient admin, Action<Dictionary<string, object?>> change, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var now = (await Read(await admin.GetAsync("/api/security/settings"))).GetProperty("settings"); var body = now.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value); change(body);
            var r = await admin.PutAsJsonAsync("/api/security/settings", body); True(expected == r.StatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        }
        public void Pass(int seconds) => Clock.Now = Clock.Now.AddSeconds(seconds);
        public string Code(string secret) => Totp.Code(Totp.FromBase32(secret), Totp.Step(Clock.Now.UtcDateTime));
        public void Dispose() => App.Dispose();
    }
    private static async Task<JsonElement> Read(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
    private static async Task Refused(HttpStatusCode status, HttpResponseMessage r, string? detail = null) { var text = await r.Content.ReadAsStringAsync(); True(status == r.StatusCode, $"{r.StatusCode}: {text}"); if (detail is not null) Contains(detail, text); }
    private static Task<HttpResponseMessage> Factor(HttpClient c, string step, string? code = null) => c.PostAsJsonAsync("/api/auth/second-factor/" + step, new { code });
    private static async Task<(string Secret, List<string> Codes)> TurnOn(Service s, HttpClient c)
    {
        var secret = (await Read(await Factor(c, "setup"))).GetProperty("secret").GetString()!; var on = await Factor(c, "enable", s.Code(secret)); Equal(HttpStatusCode.OK, on.StatusCode);
        return (secret, (await Read(on)).GetProperty("codes").EnumerateArray().Select(x => x.GetString()!).ToList());
    }

    // ---------- Druga potvrda ----------
    [Theory(DisplayName = "jednokratni kod se slaže sa ispitnim vektorima iz RFC 6238")]
    [InlineData(59, "94287082"), InlineData(1111111109, "07081804"), InlineData(1111111111, "14050471"), InlineData(1234567890, "89005924"), InlineData(2000000000, "69279037"), InlineData(20000000000, "65353130")]
    public void Vektori(long seconds, string code) => Equal(code, Totp.Code(RfcSecret, seconds / Totp.StepSeconds, 8));

    [Fact(DisplayName = "jednokratni kod: osnova 32, dozvoljeno odstupanje sata i zabrana ponavljanja")]
    public void KodISat()
    {
        Equal("MZXW6YTBOI", Totp.ToBase32(Encoding.ASCII.GetBytes("foobar"))); Equal("foobar", Encoding.ASCII.GetString(Totp.FromBase32("mzxw 6ytb-oi"))); Throws<Tms.Domain.Rules.DomainException>(() => Totp.FromBase32("1!"));
        var now = new DateTime(2026, 3, 10, 8, 0, 0, DateTimeKind.Utc); var step = Totp.Step(now); string At(int d) => Totp.Code(RfcSecret, step + d);
        Equal(step, Totp.Match(RfcSecret, At(0), now, 0)); Equal(step - 1, Totp.Match(RfcSecret, At(-1), now, 0)); Equal(step + 1, Totp.Match(RfcSecret, At(1), now, 0));
        Null(Totp.Match(RfcSecret, At(2), now, 0)); Null(Totp.Match(RfcSecret, At(-2), now, 0)); Null(Totp.Match(RfcSecret, At(0), now, step)); Null(Totp.Match(RfcSecret, At(-1), now, step)); Equal(step + 1, Totp.Match(RfcSecret, At(1), now, step)); Null(Totp.Match(RfcSecret, "", now, 0)); Null(Totp.Match(RfcSecret, "12345a", now, 0));
    }

    [Fact(DisplayName = "bez podešavanja prijava radi kao i ranije: lozinka odmah otvara sve i ništa se ne traži")]
    public async Task Podrazumevano()
    {
        using var s = new Service(); var c = s.Client(); var login = await Read(await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = AdminPassword }));
        True(login.GetProperty("permissions").GetArrayLength() > 10); Equal(JsonValueKind.Null, login.GetProperty("secondFactor").ValueKind); Equal(HttpStatusCode.OK, (await c.GetAsync("/api/users")).StatusCode);
        Equal(JsonValueKind.Null, (await Read(await c.GetAsync("/api/system"))).GetProperty("companySignIn").ValueKind); Null((await c.GetAsync("/signin/company")).Headers.Location); Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/auth/company/finish")).StatusCode);
    }

    [Fact(DisplayName = "druga potvrda: lozinka bez koda ne otvara ništa, kod važi jednom, rezervni kod takođe")]
    public async Task DrugaPotvrda()
    {
        using var s = new Service(); var first = await s.SignedIn(); var (secret, codes) = await TurnOn(s, first); Equal(10, codes.Distinct().Count());
        Equal(HttpStatusCode.OK, (await first.GetAsync("/api/users")).StatusCode);          // prijava koja je potvrdila kod nastavlja rad
        var state = await first.GetAsync("/api/auth/second-factor"); DoesNotContain(secret, await state.Content.ReadAsStringAsync()); Equal(10, (await Read(state)).GetProperty("codesLeft").GetInt32());

        var c = s.Client(); var login = await Read(await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = AdminPassword })); Equal("Code", login.GetProperty("secondFactor").GetString()); Equal(0, login.GetProperty("permissions").GetArrayLength());
        foreach (var path in new[] { "/api/auth/me", "/api/users", "/api/lookups", "/api/portal/home", "/api/auth/sign-ins", "/api/security" }) await Refused(HttpStatusCode.Forbidden, await c.GetAsync(path), "SECOND_FACTOR_REQUIRED");
        await Refused(HttpStatusCode.Forbidden, await c.PostAsJsonAsync("/api/auth/password", new { current = AdminPassword, @new = "Nova-Lozinka-Testa-2026" }), "SECOND_FACTOR_REQUIRED");
        await Refused(HttpStatusCode.Forbidden, await Factor(c, "setup"), "SECOND_FACTOR_REQUIRED"); await Refused(HttpStatusCode.Forbidden, await Factor(c, "enable", s.Code(secret)), "SECOND_FACTOR_REQUIRED"); await Refused(HttpStatusCode.Forbidden, await Factor(c, "disable", s.Code(secret)), "SECOND_FACTOR_REQUIRED"); await Refused(HttpStatusCode.Forbidden, await Factor(c, "codes", s.Code(secret)), "SECOND_FACTOR_REQUIRED");

        await Refused(HttpStatusCode.Forbidden, await Factor(c, "verify", s.Code(secret)));   // isti kod je potrošen pri uključivanju
        await Refused(HttpStatusCode.Forbidden, await Factor(c, "verify", "000000")); await Refused(HttpStatusCode.Forbidden, await Factor(c, "verify"));
        s.Pass(60); var code = s.Code(secret); Equal(HttpStatusCode.NoContent, (await Factor(c, "verify", code)).StatusCode); Equal(HttpStatusCode.OK, (await c.GetAsync("/api/users")).StatusCode);
        var second = await s.SignedIn(); await Refused(HttpStatusCode.Forbidden, await Factor(second, "verify", code));
        Equal(HttpStatusCode.NoContent, (await Factor(second, "verify", codes[0].ToLowerInvariant().Replace("-", " "))).StatusCode); var third = await s.SignedIn(); await Refused(HttpStatusCode.Forbidden, await Factor(third, "verify", codes[0]));
        Equal(9, (await Read(await second.GetAsync("/api/auth/second-factor"))).GetProperty("codesLeft").GetInt32());

        // Zamena aplikacije traži važeći kod; posle nje stare prijave više ne važe.
        await Refused(HttpStatusCode.Forbidden, await Factor(second, "setup")); s.Pass(60); var renewed = (await Read(await Factor(second, "setup", s.Code(secret)))).GetProperty("secret").GetString()!; Equal(HttpStatusCode.OK, (await Factor(second, "enable", s.Code(renewed))).StatusCode); await Refused(HttpStatusCode.Forbidden, await c.GetAsync("/api/users"), "SECOND_FACTOR_REQUIRED");
        s.Pass(60); Equal(HttpStatusCode.NoContent, (await Factor(second, "disable", s.Code(renewed))).StatusCode); Equal(HttpStatusCode.OK, (await (await s.SignedIn()).GetAsync("/api/users")).StatusCode);
        // Tajna ni u kom obliku ne izlazi kroz istoriju izmena.
        var history = await (await s.SignedIn()).GetAsync("/api/history?take=1000"); DoesNotContain(secret, await history.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "druga potvrda: pet pogrešnih kodova zaustavlja prijavu, pa tada ne prolazi ni ispravan")]
    public async Task Blokada()
    {
        using var s = new Service(); var (secret, codes) = await TurnOn(s, await s.SignedIn()); s.Pass(60); var c = await s.SignedIn();
        for (var i = 0; i < 5; i++) await Refused(HttpStatusCode.Forbidden, await Factor(c, "verify", "000000"));
        await Refused(HttpStatusCode.TooManyRequests, await Factor(c, "verify", s.Code(secret))); await Refused(HttpStatusCode.TooManyRequests, await Factor(await s.SignedIn(), "verify", codes[1]));
        s.Pass(5 * 60 + 1); for (var i = 0; i < 5; i++) await Refused(HttpStatusCode.Forbidden, await Factor(c, "verify", "000000"));
        s.Pass(5 * 60 + 1); await Refused(HttpStatusCode.TooManyRequests, await Factor(c, "verify", s.Code(secret)));       // drugi put traje duplo duže
        s.Pass(5 * 60); Equal(HttpStatusCode.NoContent, (await Factor(c, "verify", s.Code(secret))).StatusCode);
    }

    [Fact(DisplayName = "obavezna druga potvrda se ne zaobilazi karticom, portalom, ključem uređaja ni starom prijavom")]
    public async Task BezZaobilazenja()
    {
        using var s = new Service(); var admin = await s.SignedIn(); var company = (await Read(await admin.GetAsync("/api/lookups"))).GetProperty("companies")[0].GetProperty("id").GetInt32();
        var id = await s.NewUser(admin, "ana", "Dispečer", card: "KARTICA-77"); await s.NewUser(admin, "portal", "Pregled", company); var before = await s.SignedIn("ana", UserPassword); Equal(HttpStatusCode.OK, (await before.GetAsync("/api/lookups")).StatusCode);
        var role = await s.RoleId(admin, "Dispečer"); await s.Settings(admin, b => { b["secondFactorRoles"] = new[] { role }; b["secondFactorPortal"] = true; });

        await Refused(HttpStatusCode.Forbidden, await before.GetAsync("/api/lookups"), "SECOND_FACTOR_REQUIRED");        // važi odmah, i za ranije prijave
        var card = s.Client(); var login = await card.PostAsJsonAsync("/api/auth/card", new { card = "KARTICA-77", pin = "4826" }); Equal("Setup", (await Read(login)).GetProperty("secondFactor").GetString()); await Refused(HttpStatusCode.Forbidden, await card.GetAsync("/api/lookups"), "SECOND_FACTOR_REQUIRED");
        // Ključ uređaja uz nepotpunu prijavu ne pomaže: važi prijava.
        card.DefaultRequestHeaders.Add("X-Api-Key", DeviceKey); await Refused(HttpStatusCode.Forbidden, await card.GetAsync("/api/users"), "SECOND_FACTOR_REQUIRED"); card.DefaultRequestHeaders.Remove("X-Api-Key");
        var portal = await s.SignedIn("portal", UserPassword); await Refused(HttpStatusCode.Forbidden, await portal.GetAsync("/api/portal/home"), "SECOND_FACTOR_REQUIRED"); await TurnOn(s, portal); Equal(HttpStatusCode.OK, (await portal.GetAsync("/api/portal/home")).StatusCode);

        var (secret, _) = await TurnOn(s, card); Equal(HttpStatusCode.OK, (await card.GetAsync("/api/lookups")).StatusCode); s.Pass(60); await Refused(HttpStatusCode.Conflict, await Factor(card, "disable", s.Code(secret)));
        // Ključ uređaja ne može da poništi drugu potvrdu, da promeni podešavanja, niti da ih podesi za sebe.
        var device = s.Client(DeviceKey); await Refused(HttpStatusCode.Forbidden, await device.DeleteAsync($"/api/users/{id}/second-factor")); await Refused(HttpStatusCode.Forbidden, await device.PutAsJsonAsync("/api/security/settings", new { version = 1 })); await Refused(HttpStatusCode.Forbidden, await Factor(device, "setup"));
        // Tuđu drugu potvrdu poništava samo administrator, a svoju ne.
        await Refused(HttpStatusCode.Forbidden, await card.DeleteAsync($"/api/users/{id}/second-factor")); await Refused(HttpStatusCode.Conflict, await admin.DeleteAsync("/api/users/1/second-factor"));
        Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/{id}/second-factor")).StatusCode); await Refused(HttpStatusCode.Forbidden, await card.GetAsync("/api/lookups"), "SECOND_FACTOR_REQUIRED"); Equal("Setup", (await Read(await card.GetAsync("/api/auth/second-factor"))).GetProperty("needs").GetString());
        Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/users")).StatusCode);          // uloga kojoj nije obavezna radi kao i pre
    }

    // ---------- Prijava nalogom firme ----------
    private const string Issuer = "https://prijava.example/firma";
    private static TestWorld CompanyWorld() { var w = new TestWorld(settings: new() { ["Security:Oidc:Authority"] = Issuer, ["Security:Oidc:ClientId"] = "tms", ["Security:InitialAdminPassword"] = AdminPassword }); w.Get<UserService>().EnsureInitialSetup(AdminPassword); return w; }
    private static Role Role(TestWorld w, string name) => w.Store.Set<Role>().First(r => r.Name == name);
    private static User NewUser(TestWorld w, string name, string role, int? company = null) => w.Store.Get<User>(w.Get<UserService>().Save(0, new(name, "Ana", "Probić", Role(w, role).Id, true, UserPassword, CompanyId: company)).Id);
    private static void As(TestWorld w, User? u) { var op = (OperatorContext)w.Get<IOperatorContext>(); op.UserId = u?.Id; op.Name = u?.FullName; op.Permissions.Clear(); if (u is not null) foreach (var p in w.Store.Get<Role>(u.RoleId).Permissions) op.Permissions.Add(p); }
    private static CompanyAccount Account(string subject, string? email = null, params string[] groups) => new(Issuer, subject, email, null, groups.ToList(), false, new());

    [Fact(DisplayName = "nalog firme: povezuje se po izdavaču i oznaci, a isti mejl ne otvara tuđ nalog")]
    public void Povezivanje()
    {
        using var w = CompanyWorld(); var company = w.Get<CompanySignInService>(); var ana = NewUser(w, "ana@firma.example", "Dispečer"); As(w, w.Store.Get<User>(1));
        Equal("unlinked", company.Enter(Account("s-1", "ana@firma.example")).Problem); var x = company.List().Single(); company.Link(new(x.Id, ana.Id, x.Version)); Equal(ana.Id, company.Enter(Account("s-1", "drugi@firma.example")).User!.Id);
        Equal("unlinked", company.Enter(Account("s-2", "ana@firma.example")).Problem); Equal("unlinked", company.Enter(new("https://drugi.example", "s-1", "ana@firma.example", null, new(), false, new())).Problem); Equal("failed", company.Enter(Account("")).Problem);
        // Jedan korisnik, jedan nalog firme; portal se ne povezuje.
        var other = company.List().First(i => i.Subject == "s-2"); Throws<TmsException>(() => company.Link(new(other.Id, ana.Id, other.Version))); var outside = NewUser(w, "kupac", "Pregled", w.Store.Set<Company>().First().Id); Throws<TmsException>(() => company.Link(new(other.Id, outside.Id, other.Version)));
        ana.Active = false; Equal("inactive", company.Enter(Account("s-1")).Problem);
        for (var i = 0; i < CompanySignInService.MaxUnlinked + 20; i++) company.Enter(Account("x-" + i)); Equal(CompanySignInService.MaxUnlinked + 1, w.Store.Set<CompanyIdentity>().Count());
    }

    [Fact(DisplayName = "nalog firme: uloga dolazi iz grupe, bez grupe nema ulaza, a poslednji administrator ne gubi prava")]
    public void Grupe()
    {
        using var w = CompanyWorld(); var company = w.Get<CompanySignInService>(); var settings = w.Get<SecuritySettingsService>(); var admin = w.Store.Get<User>(1); var ana = NewUser(w, "ana", "Pregled"); As(w, admin);
        foreach (var (subject, user) in new[] { ("s-1", ana), ("s-0", admin) }) { company.Enter(Account(subject)); var x = company.List().First(i => i.Subject == subject); company.Link(new(x.Id, user.Id, x.Version)); }
        Equal(Role(w, "Pregled").Id, company.Enter(Account("s-1", null, "g-smena")).User!.RoleId);           // bez pravila uloga ostaje
        settings.Save(new() { Groups = { new() { Group = "g-smena", RoleId = Role(w, "Vođa smene").Id }, new() { Group = "g-disp", RoleId = Role(w, "Dispečer").Id } } });
        Equal(Role(w, "Vođa smene").Id, company.Enter(Account("s-1", null, "g-disp", "G-SMENA")).User!.RoleId); Equal(Role(w, "Dispečer").Id, company.Enter(Account("s-1", null, "g-disp")).User!.RoleId);
        Equal("group", company.Enter(Account("s-1", null, "g-nista")).Problem); Equal("group", company.Enter(Account("s-1")).Problem); Equal("lastadmin", company.Enter(Account("s-0", null, "g-disp")).Problem); Equal(Role(w, "Administrator").Id, admin.RoleId);
        True(w.Store.Set<AuditEntry>().Any(a => a.EntityType == nameof(User) && a.EntityId == ana.Id && a.Changes.Any(c => c.Field == "roleId")), "promena uloge nije u istoriji");
    }

    [Fact(DisplayName = "lokalna prijava se ograničava na izabrane naloge, ali uvek ostaje bar jedan administrator")]
    public void SamoIzabrani()
    {
        using var w = CompanyWorld(); var settings = w.Get<SecuritySettingsService>(); var ana = NewUser(w, "ana", "Dispečer"); As(w, w.Store.Get<User>(1)); Throws<TmsException>(() => settings.Save(new() { LocalRestricted = true, LocalUsers = { ana.Id } }));
        settings.Save(new() { LocalRestricted = true, LocalUsers = { 1 } }); var users = w.Get<UserService>(); var guard = w.Get<SessionGuard>();
        NotNull(guard.Entering(users.Info(w.Store.Get<User>(1)))); Equal(403, Throws<TmsException>(() => guard.Entering(users.Info(ana))).StatusCode);
        ClaimsPrincipal Session(params string[] claims) => new(new ClaimsIdentity(claims.Select(c => new Claim(c, "1")), "x")); guard.Read(ana, Session()); Equal(401, guard.Stop!.StatusCode); guard.Read(ana, Session(SessionGuard.CompanyClaim)); Null(guard.Stop);
        using var plain = new TestWorld(); plain.Get<UserService>().EnsureInitialSetup(AdminPassword); Throws<TmsException>(() => plain.Get<SecuritySettingsService>().Save(new() { LocalRestricted = true, LocalUsers = { 1 } }));
    }

    /// <summary>Izmišljen izdavač naloga: vraća potpisan token za kod, kao pravi, ali bez mreže.</summary>
    private sealed class Provider : HttpMessageHandler
    {
        public readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "k1" }; public string Subject = "s-1", Nonce = "", Audience = "tms"; public RsaSecurityKey? SignWith; public string? LastForm; public string[] Groups = { "g-smena" };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastForm = await request.Content!.ReadAsStringAsync(ct); var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = Audience, IssuedAt = DateTime.UtcNow, NotBefore = DateTime.UtcNow.AddMinutes(-1), Expires = DateTime.UtcNow.AddMinutes(5), SigningCredentials = new(SignWith ?? Key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object> { ["sub"] = Subject, ["nonce"] = Nonce, ["email"] = "ana@firma.example", ["groups"] = Groups }
            });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "a", token_type = "Bearer", id_token = token }) };
        }
    }

    [Fact(DisplayName = "nalog firme preko HTTP-a: ceo tok sa kodom i PKCE, a token sa pogrešnim potpisom, nonce ili primaocem ne ulazi")]
    public async Task TokPrijave()
    {
        var provider = new Provider();
        using var s = new Service(new() { ["Security:Oidc:Authority"] = Issuer, ["Security:Oidc:ClientId"] = "tms", ["Security:Oidc:Name"] = "Nalog firme" }, services => services.PostConfigure<OpenIdConnectOptions>(CompanySignIn.Scheme, o =>
        {
            var config = new OpenIdConnectConfiguration { Issuer = Issuer, AuthorizationEndpoint = Issuer + "/authorize", TokenEndpoint = Issuer + "/token" }; config.SigningKeys.Add(provider.Key); o.Configuration = config; o.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(config);
            o.Backchannel = new HttpClient(provider); o.TimeProvider = TimeProvider.System;
        }));
        async Task<(HttpClient Client, string Target)> Enter(Action<Provider>? change = null)
        {
            var c = s.Client(); var start = await c.GetAsync("/signin/company"); Equal(HttpStatusCode.Redirect, start.StatusCode); var q = System.Web.HttpUtility.ParseQueryString(start.Headers.Location!.Query); StartsWith(Issuer, start.Headers.Location.ToString()); Equal("S256", q["code_challenge_method"]); Equal("code", q["response_type"]);
            provider.Nonce = q["nonce"]!; provider.SignWith = null; provider.Audience = "tms"; change?.Invoke(provider); var back = await c.GetAsync($"/signin-oidc?code=abc&state={Uri.EscapeDataString(q["state"]!)}"); var next = back.Headers.Location!.ToString();
            if (next.Contains("finish")) next = (await c.GetAsync(next)).Headers.Location!.ToString(); return (c, next);
        }
        Equal("Nalog firme", (await Read(await s.Client().GetAsync("/api/system"))).GetProperty("companySignIn").GetString());
        var (stranger, target) = await Enter(); Equal("/?prijava=unlinked", target); Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/api/auth/me")).StatusCode); Contains("code_verifier=", provider.LastForm);

        var admin = await s.SignedIn(); var id = await s.NewUser(admin, "ana", "Dispečer"); var row = (await Read(await admin.GetAsync("/api/company-identities")))[0]; Equal("g-smena", row.GetProperty("groups")[0].GetString());
        Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/company-identities/{row.GetProperty("id").GetInt32()}", new { userId = id, version = row.GetProperty("version").GetInt32() })).StatusCode);
        var (ana, home) = await Enter(); Equal("/", home); Equal("ana", (await Read(await ana.GetAsync("/api/auth/me"))).GetProperty("username").GetString());
        foreach (var bad in new Action<Provider>[] { p => p.SignWith = new(RSA.Create(2048)) { KeyId = "k1" }, p => p.Nonce = "tudj", p => p.Audience = "druga-aplikacija" }) { var (c, where) = await Enter(bad); Equal("/?prijava=failed", where); Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode); }
        Equal("/?prijava=failed", (await s.Client().GetAsync("/signin-oidc?code=abc&state=izmisljeno")).Headers.Location!.ToString()); Equal("/?prijava=failed", (await s.Client().GetAsync("/api/auth/company/finish")).Headers.Location!.ToString());

        // Druga potvrda važi i za nalog firme, a lokalna prijava se može ograničiti; tada ne važe ni stare prijave lozinkom.
        var role = await s.RoleId(admin, "Dispečer"); var local = await s.SignedIn("ana", UserPassword); await s.Settings(admin, b => { b["localRestricted"] = true; b["localUsers"] = new[] { 1 }; b["secondFactorRoles"] = new[] { role }; });
        Equal(HttpStatusCode.Unauthorized, (await local.GetAsync("/api/lookups")).StatusCode); Equal(HttpStatusCode.Forbidden, (await s.Client().PostAsJsonAsync("/api/auth/login", new { username = "ana", password = UserPassword })).StatusCode);
        await Refused(HttpStatusCode.Forbidden, await ana.GetAsync("/api/lookups"), "SECOND_FACTOR_REQUIRED"); await TurnOn(s, ana); Equal(HttpStatusCode.OK, (await ana.GetAsync("/api/lookups")).StatusCode);
    }

    [Fact(DisplayName = "nalog firme: tajna u podešavanjima zaustavlja pokretanje")]
    public void TajnaSamoIzOkruzenja()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager(); config["Security:Oidc:Authority"] = Issuer; config["Security:Oidc:ClientId"] = "tms"; config["Security:Oidc:ClientSecret"] = "x"; Contains("TMS_OIDC_CLIENT_SECRET", Throws<InvalidOperationException>(() => new ServiceCollection().AddCompanySignIn(config)).Message);
        config["Security:Oidc:ClientSecret"] = null; config["Security:Oidc:Authority"] = "http://prijava.example"; Throws<InvalidOperationException>(() => new ServiceCollection().AddCompanySignIn(config));
    }

    // ---------- Odobrenje drugog lica ----------
    [Fact(DisplayName = "odobrenje: izmena uloge i terminala čeka, sam sebi niko ne odobrava, a drugi odobri ili odbije")]
    public void Odobrenje()
    {
        using var w = CompanyWorld(); var approvals = w.Get<ApprovalService>(); var settings = w.Get<SecuritySettingsService>(); var users = w.Get<UserService>(); var admin = w.Store.Get<User>(1); As(w, admin);
        Throws<TmsException>(() => settings.Save(new() { Approvals = { "access" } })); var second = NewUser(w, "marko", "Administrator"); Throws<TmsException>(() => settings.Save(new() { Approvals = { "terminal" } })); Throws<TmsException>(() => settings.Save(new() { Approvals = { "access", "nesto" } }));
        var role = Audit.Copy(Role(w, "Pregled")); role.Permissions.Add(Permissions.OrdersEdit); approvals.Run("role", Audit.Copy(role), () => users.SaveRole(Audit.Copy(role)));       // dok nije uključeno, prolazi odmah
        Contains(Permissions.OrdersEdit, Role(w, "Pregled").Permissions); settings.Save(new() { Approvals = { "access", "terminal" } });

        TmsException Held(Action run) { var ex = Throws<TmsException>(run); Equal(409, ex.StatusCode); True(ex.KeepChanges && ex.Details.Contains(ApprovalService.PendingCode), ex.Message); return ex; }
        role = Audit.Copy(Role(w, "Pregled")); role.Permissions.Add(Permissions.UsersManage); void Propose() => approvals.Run("role", role, () => users.SaveRole(role)); Held(Propose);
        DoesNotContain(Permissions.UsersManage, Role(w, "Pregled").Permissions); False(Throws<TmsException>(Propose).Details.Contains(ApprovalService.PendingCode)); var r = w.Store.Set<ApprovalRequest>().Single(); DoesNotContain("users.manage", r.Payload!); Equal(403, Throws<TmsException>(() => approvals.Decide(r.Id, true, null)).StatusCode);
        var outsider = NewUser(w, "ana", "Dispečer"); As(w, outsider); Equal(403, Throws<TmsException>(() => approvals.Decide(r.Id, true, null)).StatusCode); Empty(approvals.List()); As(w, null); Equal(403, Throws<TmsException>(() => approvals.Decide(r.Id, true, null)).StatusCode); Equal(403, Throws<TmsException>(Propose).StatusCode);
        As(w, second); True(approvals.List().Single().CanDecide); Equal(403, Throws<TmsException>(() => approvals.Withdraw(r.Id)).StatusCode); approvals.Decide(r.Id, true, null); Contains(Permissions.UsersManage, Role(w, "Pregled").Permissions); Null(r.Payload); Equal(409, Throws<TmsException>(() => approvals.Decide(r.Id, true, null)).StatusCode);

        // Podešavanja terminala: odbijanje traži razlog i ništa ne menja.
        var terminal = w.Get<TerminalService>(); var next = Audit.Copy(terminal.Current()); next.Name = "Drugo ime"; Held(() => approvals.Run("terminal", next, () => terminal.Save(next))); var t = w.Store.Set<ApprovalRequest>().OrderBy(x => x.Id).Last(); Equal("name", t.Changes.Single().Field, ignoreCase: true);
        As(w, admin); Throws<TmsException>(() => approvals.Decide(t.Id, false, " ")); approvals.Decide(t.Id, false, "nije dogovoreno"); Equal("T", terminal.Current().Name);
        // Isključivanje odobravanja je i samo izmena koja čeka.
        var off = Audit.Copy(settings.Current()); off.Approvals.Clear(); Held(() => approvals.Run("security", off, () => settings.Save(off))); var o = w.Store.Set<ApprovalRequest>().OrderBy(x => x.Id).Last(); approvals.Withdraw(o.Id); Equal(2, settings.Current().Approvals.Count);
    }

    [Fact(DisplayName = "odobrenje: istekao predlog, izgubljeno pravo predlagača, sopstveni nalog i izmena u međuvremenu se odbijaju")]
    public void OdobrenjeOdbijanja()
    {
        using var w = CompanyWorld(); var approvals = w.Get<ApprovalService>(); var users = w.Get<UserService>(); var admin = w.Store.Get<User>(1); var marko = NewUser(w, "marko", "Administrator"); var ana = NewUser(w, "ana", "Dispečer"); As(w, admin); w.Get<SecuritySettingsService>().Save(new() { Approvals = { "access" }, ApprovalHours = 1 });
        ApprovalRequest Propose(User target, string role, string? password = null) { var input = new UserInput(target.Username, target.FirstName, target.LastName, Role(w, role).Id, true, password, target.Version); Throws<TmsException>(() => approvals.Run("user", new UserChange(target.Id, input), () => users.Save(target.Id, input))); return w.Store.Set<ApprovalRequest>().OrderBy(r => r.Id).Last(); }

        var late = Propose(ana, "Administrator"); w.Clock.Now = w.Clock.Now.AddHours(2); As(w, marko); var ex = Throws<TmsException>(() => approvals.Decide(late.Id, true, null)); True(ex.StatusCode == 409 && ex.KeepChanges); Equal((ApprovalStatus.Expired, (string?)null), (late.Status, late.Payload)); Equal(Role(w, "Dispečer").Id, ana.RoleId);
        As(w, admin); var own = Propose(marko, "Pregled"); As(w, marko); Equal(403, Throws<TmsException>(() => approvals.Decide(own.Id, true, null)).StatusCode); approvals.Decide(own.Id, false, "ne");
        As(w, admin); var lost = Propose(ana, "Administrator"); admin.Active = false; As(w, marko); Equal(409, Throws<TmsException>(() => approvals.Decide(lost.Id, true, null)).StatusCode); Equal(Role(w, "Dispečer").Id, ana.RoleId); admin.Active = true; approvals.Decide(lost.Id, false, "ne");
        As(w, admin); var weak = Throws<TmsException>(() => approvals.Run("user", new UserChange(ana.Id, new("ana", "A", "P", ana.RoleId, true, "123", ana.Version)), () => { })); DoesNotContain(ApprovalService.PendingCode, weak.Details);
        var secret = Propose(ana, "Vođa smene", "Nova-Lozinka-Testa-2026"); True(secret.Changes.Any(c => c.Field == "password") && secret.Changes.All(c => c.New?.Contains("Nova-Lozinka") != true), "lozinka se vidi u predlogu"); w.Store.Update(ana); As(w, marko);
        approvals.Decide(secret.Id, true, null); Equal(Role(w, "Vođa smene").Id, w.Store.Get<User>(ana.Id).RoleId); As(w, admin); var old = Propose(w.Store.Get<User>(ana.Id), "Pregled"); ApprovalService.Expire(w.Store, w.Now.AddHours(3)); Equal(ApprovalStatus.Expired, old.Status);
    }

    [Fact(DisplayName = "odobrenje: granice rezervoara i pravila mešanja čekaju drugog čoveka, neispravna izmena ne čeka, a zastarela ne prolazi")]
    public void OdobrenjeGranicaIMesanja()
    {
        using var w = CompanyWorld(); var approvals = w.Get<ApprovalService>(); var book = w.Get<TankWatchBook>(); var quality = w.Get<BlendQualityService>(); var fit = w.Get<GoodsCompatibilityService>(); var goods = w.Get<GoodsConditionService>(); var kit = w.Get<BlendKit>();
        var admin = w.Store.Get<User>(1); var marko = NewUser(w, "marko", "Administrator"); As(w, admin); var tank = w.Store.Set<Tank>().First(); var a = tank.MaterialId; var b = w.Store.Set<Material>().First(m => m.Id != a); var from = w.Store.Get<Material>(a);
        ApprovalRequest Last() => w.Store.Set<ApprovalRequest>().OrderBy(r => r.Id).Last(); ApprovalRequest Held(Action run) { var ex = Throws<TmsException>(run); Contains(ApprovalService.PendingCode, ex.Details); return Last(); } void Approve(ApprovalRequest r) { As(w, marko); approvals.Decide(r.Id, true, null); As(w, admin); }
        void Limits(TankLimits x) => approvals.Run("tank.limits", x, () => book.SaveLimits(x.TankId, x)); TankLimits High(decimal share) => new() { TankId = tank.Id, HighL = Math.Round(tank.CapacityL * share), Active = true };
        Limits(High(0.8m)); Single(book.Limits()); w.Get<SecuritySettingsService>().Save(new() { Approvals = { "access", "tanks", "blending" } });

        // Granice: staro i novo se vide, važe tek posle odobrenja, a uneta greška se javlja odmah.
        var next = Audit.Copy(book.Limits()[0]); next.HighL = Math.Round(tank.CapacityL * 0.9m); var r = Held(() => Limits(next)); Equal("highL", Single(r.Changes).Field); Equal(Math.Round(tank.CapacityL * 0.8m), book.Limits()[0].HighL); Approve(r); Equal(next.HighL, book.Limits()[0].HighL);
        var bad = Audit.Copy(book.Limits()[0]); bad.HighL = tank.CapacityL * 2; DoesNotContain(ApprovalService.PendingCode, Throws<TmsException>(() => Limits(bad)).Details); Equal(ApprovalStatus.Approved, Last().Status);
        var watch = Audit.Copy(book.Settings()); watch.BlockCritical = !watch.BlockCritical; r = Held(() => approvals.Run("tank.settings", watch, () => book.SaveSettings(watch))); NotEqual(watch.BlockCritical, book.Settings().BlockCritical); Approve(r); Equal(watch.BlockCritical, book.Settings().BlockCritical);

        // Mešanje: ko odobrava vidi naziv robe, a ne broj.
        var formula = new BlendFormula { MaterialId = a, Parts = new() { new() { MaterialId = b.Id, MaxPercent = 7 } } }; r = Held(() => approvals.Run("blend.formula", formula, () => quality.Save(formula))); Empty(quality.Formulas()); Contains(r.Changes, c => c.New == from.Name); Contains(r.Changes, c => c.New?.Contains($"materialId={b.Name}") == true); Approve(r);
        var saved = Single(quality.Formulas()); var wider = Audit.Copy(saved); wider.Parts[0].MaxPercent = 20; r = Held(() => approvals.Run("blend.formula", wider, () => quality.Save(wider)));
        // U međuvremenu izmenjeno: predlog napravljen nad starim zapisom ne sme da ga pregazi.
        saved.Version++; As(w, marko); Equal(409, Throws<TmsException>(() => approvals.Decide(r.Id, true, null)).StatusCode); Equal(7, quality.Formulas()[0].Parts[0].MaxPercent); approvals.Decide(r.Id, false, "zastarelo"); As(w, admin);
        r = Held(() => approvals.Run("blend.formula.delete", new IdInput(saved.Id), () => kit.Delete<BlendFormula>(saved.Id))); Single(quality.Formulas()); Approve(r); Empty(quality.Formulas());
        var rule = new CompatibilityRule { PreviousMaterialId = a, NextMaterialId = b.Id, Verdict = CompatibilityVerdict.Forbidden }; Approve(Held(() => approvals.Run("blend.fit", rule, () => fit.Save(rule)))); Single(fit.Rules()); Approve(Held(() => approvals.Run("blend.fit.delete", new IdInput(fit.Rules()[0].Id), () => { })));  Empty(fit.Rules());
        var profile = new GoodsProfile { MaterialId = a, MaxFillPercent = 85 }; Approve(Held(() => approvals.Run("blend.goods", profile, () => goods.Save(profile)))); Equal(85, goods.Profiles().Single().MaxFillPercent); Approve(Held(() => approvals.Run("blend.goods.delete", new IdInput(goods.Profiles()[0].Id), () => { }))); Empty(goods.Profiles());
        var property = new BlendPropertyRule { Property = "Sumpor", Kind = BlendRuleKind.Mass }; Approve(Held(() => approvals.Run("blend.rule", property, () => quality.Save(property)))); Approve(Held(() => approvals.Run("blend.rule.delete", new IdInput(quality.Rules().Single().Id), () => { }))); Empty(quality.Rules());
        var settings = Audit.Copy(kit.Settings()); settings.SeparateApprover = true; Approve(Held(() => approvals.Run("blend.settings", settings, () => kit.Save(settings)))); True(kit.Settings().SeparateApprover);
        All(w.Store.Set<ApprovalRequest>().ToList(), x => NotEqual(x.Title, MessageCatalog.Translate(x.Title, "en"))); All(ApprovalKinds.All, k => NotEqual(k.Title, MessageCatalog.Translate(k.Title, "en")));
    }

    [Fact(DisplayName = "odobrenje preko HTTP-a: granice i pravila mešanja vraćaju 409 i ostaju kakve su bile")]
    public async Task OdobrenjeGranicaHttp()
    {
        using var s = new Service(); var admin = await s.SignedIn(); await s.NewUser(admin, "marko", "Administrator"); await s.Settings(admin, b => b["approvals"] = new[] { "access", "tanks", "blending" }); const string held = "APPROVAL_PENDING"; var rules = (await Read(await admin.GetAsync("/api/blending/rules"))).GetArrayLength();
        var tank = (await Read(await admin.GetAsync("/api/tanks")))[0].GetProperty("id").GetInt32();
        await Refused(HttpStatusCode.Conflict, await admin.PutAsJsonAsync($"/api/tank-watch/limits/{tank}", new { highL = 1000, active = true, version = (await Read(await admin.GetAsync("/api/tank-watch/limits"))).EnumerateArray().Where(l => l.GetProperty("tankId").GetInt32() == tank).Select(l => l.GetProperty("version").GetInt32()).FirstOrDefault() }), held);
        var watch = (await Read(await admin.GetAsync("/api/tank-watch/settings"))).Deserialize<Dictionary<string, object>>()!; watch["sampleSeconds"] = 20; await Refused(HttpStatusCode.Conflict, await admin.PutAsJsonAsync("/api/tank-watch/settings", watch), held);
        await Refused(HttpStatusCode.Conflict, await admin.PutAsJsonAsync("/api/blending/settings", new { separateApprover = true, version = (await Read(await admin.GetAsync("/api/blending/settings"))).GetProperty("version").GetInt32() }), held); await Refused(HttpStatusCode.Conflict, await admin.PostAsJsonAsync("/api/blending/rules", new { property = "Sumpor", kind = "Mass" }), held);
        Equal(4, (await Read(await admin.GetAsync("/api/approvals"))).GetArrayLength()); Equal(rules, (await Read(await admin.GetAsync("/api/blending/rules"))).GetArrayLength());
    }

    [Fact(DisplayName = "odobrenje preko HTTP-a: izmena uloge vraća 409 i čeka, pa je drugi administrator odobri")]
    public async Task OdobrenjeHttp()
    {
        using var s = new Service(); var admin = await s.SignedIn(); await s.NewUser(admin, "marko", "Administrator"); await s.Settings(admin, b => b["approvals"] = new[] { "access" });
        await Refused(HttpStatusCode.Conflict, await admin.PostAsJsonAsync("/api/roles", new { name = "Nova uloga", permissions = new[] { "orders.edit" } }), "APPROVAL_PENDING"); var row = (await Read(await admin.GetAsync("/api/approvals")))[0]; var id = row.GetProperty("id").GetInt32(); True(row.GetProperty("mine").GetBoolean() && !row.GetProperty("canDecide").GetBoolean());
        False(row.TryGetProperty("payload", out _), "sadržaj predloga izlazi kroz API"); await Refused(HttpStatusCode.Forbidden, await admin.PostAsJsonAsync($"/api/approvals/{id}/decide", new { approve = true })); await Refused(HttpStatusCode.Forbidden, await s.Client(DeviceKey).PostAsJsonAsync($"/api/approvals/{id}/decide", new { approve = true }));
        await Refused(HttpStatusCode.Forbidden, await s.Client(DeviceKey).PostAsJsonAsync("/api/users", new { username = "x", firstName = "a", lastName = "b", roleId = 1, active = true, password = UserPassword }));
        var marko = await s.SignedIn("marko", UserPassword); Equal(HttpStatusCode.OK, (await marko.PostAsJsonAsync($"/api/approvals/{id}/decide", new { approve = true })).StatusCode); Contains("Nova uloga", await (await admin.GetAsync("/api/roles")).Content.ReadAsStringAsync());
    }

    // ---------- Istorija izmena i pregled ----------
    [Fact(DisplayName = "lanac heševa: izmena, brisanje i umetanje se vide, a izvezen fajl se proverava sam za sebe i prema bazi")]
    public void Lanac()
    {
        using var w = CompanyWorld(); var chain = w.Get<AuditChain>(); var audit = w.Get<Audit>(); for (var i = 0; i < 5; i++) audit.Created(w.Store.Set<Company>().First()); while (chain.Seal(2)) { } var n = w.Store.Set<AuditEntry>().Count();
        var ok = chain.Verify(); True(ok.Ok && ok.Checked == n, ok.Text); True(chain.Verify(3) is { Ok: true, Checked: 3 }); var day = DateOnly.FromDateTime(w.Now); var file = chain.Export(day, day); var all = w.Store.Set<AuditEntry>().Count(); Equal(all, file.Lines); True(chain.CheckFile(file.Content).Ok, "ispravan fajl je odbijen");
        False(chain.CheckFile(file.Content.Replace("\"Company\"", "\"Product\"")).Ok); var lines = file.Content.Split('\n'); False(chain.CheckFile(string.Join('\n', lines.Where((_, i) => i != 2))).Ok); False(chain.CheckFile(string.Join('\n', lines.Take(3).Append(lines[^2]))).Ok); Throws<TmsException>(() => chain.CheckFile("bilo šta")); Throws<TmsException>(() => chain.Export(day, day.AddDays(-1))); Throws<TmsException>(() => chain.Export(day.AddDays(-400), day));

        var e = w.Store.Set<AuditEntry>().OrderBy(a => a.Id).Skip(1).First(); var label = e.Label; e.Label = "izmenjeno"; var bad = chain.Verify(); True(!bad.Ok && bad.FirstProblem == e.Id, bad.Text); e.Label = label; True(chain.Verify().Ok); w.Store.Remove(e); bad = chain.Verify(); True(!bad.Ok && bad.Text.Contains("obrisan"), bad.Text);
        True(chain.CheckFile(file.Content).Ok, "fajl čuva i ono što je iz baze obrisano"); foreach (var s in w.Store.Set<AuditSeal>().Where(s => s.EntryId == e.Id).ToList()) w.Store.Remove(s); False(chain.Verify().Ok);
    }

    [Fact(DisplayName = "pregled bezbednosti: svaki nalaz kaže šta da se uradi, a popravljeno nestaje sa spiska")]
    public void Pregled()
    {
        using var w = new TestWorld(settings: new() { ["Security:InitialAdminPassword"] = AdminPassword, ["Security:ApiKeys:0:Name"] = "vaga", ["Security:ApiKeys:0:Key"] = "kratak", ["Security:ApiKeys:0:Permissions:0"] = "users.manage", ["Webhooks:AllowHttp"] = "true", ["Security:TwoFactor:Exempt:0"] = "admin", ["Security:Approvals:Disabled"] = "true" });
        w.Get<UserService>().EnsureInitialSetup(AdminPassword); var review = w.Get<SecurityReview>(); review.WatchKeys(); var admin = w.Store.Get<User>(1); var found = review.Findings(false); string[] codes = found.Select(f => f.Code).ToArray();
        foreach (var code in new[] { "assigned-password", "initial-password", "admin-factor", "short-keys", "admin-keys", "http", "plain-links", "simulation", "factor-exempt" }) Contains(code, codes); DoesNotContain("old-keys", codes); DoesNotContain("inactive", codes); DoesNotContain("approvals-off", codes);
        All(found, f => { True(f.Advice.Length > 10); foreach (var text in f.Items.Concat(new[] { f.Text, f.Advice })) DoesNotContain(MessageCatalog.Translate(text, "en"), "čćžšđČĆŽŠĐ"); True(MessageCatalog.Translate(f.Text, "en") != f.Text, f.Text); True(MessageCatalog.Translate(f.Advice, "en") != f.Advice, f.Advice); }); DoesNotContain("kratak", string.Join(" ", found.SelectMany(f => f.Items)));
        w.Clock.Now = w.Clock.Now.AddDays(400); codes = review.Findings(true).Select(f => f.Code).ToArray(); Contains("old-keys", codes); Contains("inactive", codes); DoesNotContain("http", codes); admin.MustChangePassword = false; DoesNotContain("assigned-password", review.Findings(true).Select(f => f.Code));
    }

    // ---------- Terminali ----------
    private static CenterMore More(decimal first, int queueWait = 20) => new(7, 50, 40, 25, 30_000, 0, 50, queueWait, 2, 1, 7, 0, -100, 1_000_000, null, null, 0, 0, new() { "x" }, new() { new() { Code = "D10", Name = "Dizel", AvailableL15 = first } });
    private static CenterState State(string name, CenterMore? more, int queue = 1) => new(name, 1, queue, 2, 60_000, new() { new("R1", "Dizel", 500_000, 1_000_000) }, more);
    private static ErpLoadingOrder Order(string number, decimal quantity = 20_000) => new(number, false, "P1", "BG 001-AA", null, null, new() { new("PO-1", "K1", null, null, "D10", quantity, 1, false) });
    private static CenterReply Sync(TestWorld w, string site, CenterMore? more, int queue = 1, params CenterAnswer[] answers) => w.Get<CenterService>().Receive(site, new(State(site, more, queue), new(), answers.ToList()));

    [Fact(DisplayName = "centar razume i staru poruku bez dodatnih podataka, a terminal šalje nove")]
    public void StaraPoruka()
    {
        using var w = new TestWorld(); var old = JsonSerializer.Deserialize<CenterRequest>("""{"state":{"name":"Stari","openShipments":3,"inQueue":2,"loadsToday":4,"loadedTodayL15":1000,"tanks":[]},"loads":[],"answers":[]}""", CenterOutbox.Json)!; w.Get<CenterService>().Receive("stari", old);
        var row = w.Get<SitesService>().View().Sites.Single(); True(row.Online && row.Report is null && row.Site.InQueue == 2); Contains(w.Get<SitesService>().Compare().Missing, m => m.Contains("starija verzija"));
        var more = w.Get<CenterNodeService>().Build().State.More!; True(more.Goods!.Count > 0 && more.Bays > 0 && more.Days == 7, "terminal ne šalje dodatne podatke"); w.Clock.Now = w.Clock.Now.AddMinutes(20); False(w.Get<SitesService>().View().Sites.Single().Online); Contains(w.Get<SitesService>().Attention(), a => a.Code == "site-silent");
    }

    [Fact(DisplayName = "preusmeravanje: predlog ima razlog i odredište, a nalog se šalje tek kada ga prvi terminal poništi")]
    public void Preusmeravanje()
    {
        using var w = CompanyWorld(); var s = w.Get<SitesService>(); Sync(w, "A", More(100_000)); Sync(w, "B", More(100_000)); var a = s.Send("A", Order("N1")); Empty(s.Suggestions()); Throws<TmsException>(() => s.Send("B", Order("N1"))); Throws<TmsException>(() => s.Send("A", Order("N2", 0)));
        Sync(w, "A", More(5_000)); var p = s.Suggestions().Single(); Equal(("N1", "A", "B", true), (p.ShipmentNumber, p.From, p.Options.Single().Code, p.NeedsCancel)); Contains("raspoloživo je 5,000", p.Reasons.Single());
        Throws<TmsException>(() => s.Accept(a.Id, "A")); var r = s.Accept(a.Id, "B"); Equal(RerouteStatus.Cancelling, r.Status); s.Progress(); Equal(RerouteStatus.Cancelling, r.Status); Empty(s.Suggestions()); Empty(Sync(w, "B", More(100_000)).Orders);
        var cancel = Sync(w, "A", More(5_000)).Orders.Single(); True(cancel.Order.Invalid); Sync(w, "A", More(5_000), answers: new CenterAnswer(cancel.Key, true, "U-1")); s.Progress(); Equal(RerouteStatus.Sent, r.Status); var sent = Sync(w, "B", More(100_000)).Orders.Single(); True(!sent.Order.Invalid && sent.Order.ShipmentNumber == "N1");
    }

    [Fact(DisplayName = "preusmeravanje: utovar koji je počeo ostaje gde jeste, nikad primljen nalog prolazi, odbijen se šalje odmah")]
    public void PreusmeravanjeOdbijanja()
    {
        using var w = CompanyWorld(); var s = w.Get<SitesService>(); Sync(w, "A", More(5_000)); Sync(w, "B", More(50_000));
        var started = s.Send("A", Order("N1")); var r = s.Accept(started.Id, "B"); Throws<TmsException>(() => s.Cancel(started.Id)); Throws<TmsException>(() => s.Send("A", Order("N1"))); Sync(w, "A", More(5_000), answers: new CenterAnswer(Sync(w, "A", More(5_000)).Orders.Single().Key, false, "Nalog U-1 je u statusu InProgress i ne može se menjati iz ERP-a.")); s.Progress(); Equal(RerouteStatus.Failed, r.Status); Empty(Sync(w, "B", More(50_000)).Orders);
        var unknown = s.Accept(s.Send("A", Order("N2")).Id, "B"); Sync(w, "A", More(5_000), answers: new CenterAnswer(Sync(w, "A", More(5_000)).Orders.Single().Key, false, TmsException.NotFound("Nalog N2").Message)); s.Progress(); Equal(RerouteStatus.Sent, unknown.Status);
        var refused = s.Send("A", Order("N3")); Sync(w, "A", More(5_000), answers: new CenterAnswer(Sync(w, "A", More(5_000)).Orders.Single().Key, false, "Nepoznat proizvod")); False(s.Suggestions().Single().NeedsCancel); Equal(RerouteStatus.Sent, s.Accept(refused.Id, "B").Status);
        // Već obećana roba se ne nudi drugi put: 2 × 20.000 od 50.000 je zauzeto, pa trećem nalogu nema mesta.
        var fourth = s.Send("A", Order("N4")); Empty(s.Suggestions()); Equal(409, Throws<TmsException>(() => s.Accept(fourth.Id, "B")).StatusCode); Sync(w, "B", More(500_000), 10); Empty(s.Suggestions()); Sync(w, "B", More(500_000), 2); Single(s.Suggestions()); s.Dismiss(fourth.Id); Empty(s.Suggestions());
    }

    [Fact(DisplayName = "preusmeravanje preko HTTP-a traži pravo, a demo terminali su označeni kao primer")]
    public async Task CentarHttp()
    {
        using var s = new Service(); var admin = await s.SignedIn(); await s.NewUser(admin, "ana", "Pregled"); var ana = await s.SignedIn("ana", UserPassword); Equal(HttpStatusCode.OK, (await ana.GetAsync("/api/sites")).StatusCode); await Refused(HttpStatusCode.Forbidden, await ana.GetAsync("/api/sites/orders")); await Refused(HttpStatusCode.Forbidden, await ana.PostAsJsonAsync("/api/sites/orders/1/reroute", new { toSite = "x" })); await Refused(HttpStatusCode.Forbidden, await ana.GetAsync("/api/security"));
        var sites = (await Read(await admin.GetAsync("/api/sites"))).GetProperty("sites"); Equal(2, sites.GetArrayLength()); True(sites.EnumerateArray().All(x => x.GetProperty("report").GetProperty("demo").GetBoolean())); var request = new HttpRequestMessage(HttpMethod.Get, "/api/sites/comparison"); request.Headers.Add("Accept-Language", "en"); var compare = await (await admin.SendAsync(request)).Content.ReadAsStringAsync(); Contains("takes", compare); DoesNotContain("terminalu", compare);
        var orders = await Read(await admin.GetAsync("/api/sites/orders")); var suggestion = orders.GetProperty("suggestions")[0]; Equal("primer-jezero", suggestion.GetProperty("options")[0].GetProperty("code").GetString()); Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/sites/orders/{suggestion.GetProperty("orderId").GetInt32()}/reroute", new { toSite = "primer-jezero" })).StatusCode);
        Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/security")).StatusCode); Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/security/chain/verify", null)).StatusCode);
    }

    [Fact(DisplayName = "poređenje: razlika u vremenu se deli bez ostatka, svaki zaključak ima brojeve, a malo podataka ne daje zaključak")]
    public void Poredjenje()
    {
        SiteReport R(int loads, decimal load, decimal pump, decimal liters, decimal wait, int bays, decimal loss, LossCause? cause = null) => new() { Days = 7, Loads = loads, LoadMinutes = load, PumpMinutes = pump, LoadL15 = liters, Waits = loads, WaitMinutes = wait, Bays = bays, LossDays = 7, LossL = loss, ThroughputL = 1_000_000, LossCause = cause, LossCauseL = cause is null ? null : loss };
        var (found, _) = SiteComparison.Compare(new[] { ("Jug", R(140, 50, 25, 30_000, 45, 2, -3000, LossCause.Meter)), ("Sever", R(70, 30, 25, 30_000, 15, 2, -500)) }); Equal(new[] { "load", "wait", "loss" }, found.Select(f => f.Metric)); All(found, f => { Equal("Jug", f.Site); True(f.Evidence.Count >= 2); });
        Contains("traje 20 min duže", found[0].Text); Contains("roba ne teče", found[0].Text); Contains("deo razlike 20 min", found[0].Evidence[3]); Contains("više vozila, a utovar duže", found[1].Text); Contains("merila", found[2].Text);
        Contains("sporijeg", SiteComparison.Compare(new[] { ("Jug", R(50, 45, 40, 30_000, 15, 2, 0)), ("Sever", R(50, 25, 20, 30_000, 15, 2, 0)) }).Findings.Single().Text); Contains("većih", SiteComparison.Compare(new[] { ("Jug", R(50, 45, 40, 40_000, 15, 2, 0)), ("Sever", R(50, 25, 20, 20_000, 15, 2, 0)) }).Findings.Single().Text);
        var (none, missing) = SiteComparison.Compare(new[] { ("Jug", R(3, 90, 80, 30_000, 90, 2, 0)), ("Sever", R(50, 25, 20, 30_000, 15, 2, 0)) }); Empty(none); Contains(missing, m => m.Contains("premalo"));
        foreach (var f in found) foreach (var text in f.Evidence.Append(f.Text)) { var en = MessageCatalog.Translate(text, "en"); True(en != text && !en.Any("čćžšđ".Contains) && !en.Contains("Najv"), $"{text} => {en}"); }
    }

    [Fact(DisplayName = "pomoćnik bez modela prepoznaje pitanje o terminalima, a pitanje o svom terminalu ne preuzima")]
    public void Pomocnik()
    {
        using var w = CompanyWorld(); Sync(w, "A", More(100_000)); var tools = w.Get<AssistantTools>(); var all = Permissions.All.Select(p => p.Key).ToList(); Equal("/terminali", tools.ByWords("Uporedi terminale po čekanju", all)!.Route); Equal("/terminali", tools.ByWords("show all terminals", all)!.Route); NotEqual("/terminali", tools.ByWords("koliko vozila čeka u redu na terminalu", all)?.Route);
    }

    [Fact(DisplayName = "redovan posao funkcije pečati istoriju, pamti ključeve i ne menja ništa drugo")]
    public async Task RedovanPosao()
    {
        using var w = new TestWorld(settings: new() { ["Security:ApiKeys:0:Name"] = "vaga", ["Security:ApiKeys:0:Key"] = DeviceKey }); w.Get<Audit>().Created(w.Store.Set<Company>().First()); var feature = w.Sp.GetServices<IFeature>().OfType<SitesFeature>().Single();
        for (var i = 0; i < 3; i++) { await feature.TickAsync(); w.Clock.Now = w.Clock.Now.AddMinutes(2); } Equal(w.Store.Set<AuditEntry>().Count(), w.Store.Set<AuditSeal>().Count()); Equal("vaga", w.Store.Set<DeviceKeySeen>().Single().Name); DoesNotContain(DeviceKey, w.Store.Set<DeviceKeySeen>().Single().Hash); Empty(feature.Attention());
        w.Store.Set<AuditEntry>().First().Label = "x"; w.Clock.Now = w.Clock.Now.AddHours(2); await feature.TickAsync(); Contains(feature.Attention(), a => a.Code == "audit-chain");
    }
}
