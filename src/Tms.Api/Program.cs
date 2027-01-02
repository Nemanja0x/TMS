using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Tms.Api;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Production;

const string PasswordChangeRequired = "PASSWORD_CHANGE_REQUIRED";       // oznaka po kojoj klijent zna da treba da otvori promenu lozinke
var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(o => o.ServiceName = "TMS");      // bez dejstva kada se ne pokreće kao Windows servis
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Tank Management Service API", Version = "v1" });
    c.CustomSchemaIds(t => System.Text.RegularExpressions.Regex.Replace(t.ToString(), "[^A-Za-z0-9_.]", "_"));
    // Opis mora da odgovara onome što API zaista vraća, jer se iz njega prave tipovi za klijente (web ekrani, kiosk):
    // polja koja ne mogu biti null su obavezna, a nabrajanja su tekst, kao u odgovorima.
    c.SupportNonNullableReferenceTypes();
    c.UseAllOfToExtendReferenceSchemas();
    c.SchemaFilter<HideSecretsSchemaFilter>();
    c.SchemaFilter<ApiContractSchemaFilter>();
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // Tajna polja (heš lozinke, heš PIN-a) se ne vraćaju i ne primaju, ma kroz koju rutu zapis prošao.
    o.SerializerOptions.TypeInfoResolver = (o.SerializerOptions.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()).WithAddedModifier(ApiJson.HideSecrets);
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "tms.auth"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(10); o.SlidingExpiration = true;
    // API ne preusmerava na stranu za prijavu, nego vraća status.
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddCompanySignIn(builder.Configuration);
builder.Services.AddTmsApplication();
builder.Services.AddTmsInfrastructure(builder.Configuration);
// Priprema skladišta (migracije baze, početni podaci, prvi administrator) radi pri pokretanju, pre otvaranja HTTP-a; videti StartupInitializer.
builder.Services.AddSingleton<IActivation, StartupInitializer>();
// Ključ kojim se potpisuje kolačić prijave: na zajedničkom folderu prijave važe i posle prelaska na rezervni server.
if (builder.Configuration["Security:KeysFolder"] is { Length: > 0 } keys) builder.Services.AddDataProtection().SetApplicationName("TMS").PersistKeysToFileSystem(new DirectoryInfo(keys));

var app = builder.Build();
var modes = app.Services.GetRequiredService<IntegrationModes>();
var apiKeys = app.Configuration.GetSection("Security:ApiKeys").Get<List<ApiKeyEntry>>() ?? new();

app.Logger.LogInformation("Skladište: {Store}", string.Equals(app.Configuration["Persistence:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase) ? "PostgreSQL" : "memorija");
foreach (var (port, mode) in modes.Ports)
    app.Logger.LogInformation("Port {Port}: {Mode}", port, mode == IntegrationMode.Simulation ? "SIMULACIJA" : "PRODUKCIJA");

if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    // Zahtevi iz Swagger strane nose isto zaglavlje kao web ekrani, inače bi izmene bile odbijene.
    app.UseSwaggerUI(c => c.UseRequestInterceptor("(req) => { req.headers['X-Tms-Client'] = 'swagger'; return req; }"));
}
// Kada je ispred servisa posrednik na istoj mašini koji prima HTTPS (IIS, nginx), adresa klijenta i šema dolaze iz njegovih
// zaglavlja. Zaglavlja se prihvataju samo od posrednika na ovoj mašini, pa ih udaljeni klijent ne može podmetnuti.
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });
// Ekrani su kratko bili na adresi /app; te adrese vode na iste ekrane na novoj. Može se ukloniti kada ih niko više ne koristi.
// Stoji ispred statičkih fajlova, da se ostatak ranije objave (folder wwwroot/app koji nije obrisan pri nadogradnji) nikad ne služi.
// Odredište je uvek adresa na ovom servisu: kose crte sa početka ostatka putanje se odbacuju, da preusmerenje ne može voditi na drugi sajt.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/app", out var rest) && (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
    {
        var target = new PathString("/" + (rest.Value ?? "").TrimStart('/', '\\'));
        ctx.Response.Redirect(target.ToUriComponent() + ctx.Request.QueryString.ToUriComponent());
        return;
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = CacheStaticFile });
app.UseRouting();
app.UseAuthentication();

// Svaki API zahtev je jedna poslovna operacija: prolazi proveru identiteta i prava, ulazi kroz kapiju i
// izvršava se u jednoj transakciji. Ako pukne, sve njene izmene se poništavaju, a greška se vraća u jednom obliku.
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    if (!ctx.RequestServices.GetRequiredService<NodeState>().Serving) { var refused = NodeState.Refused(); await Fail(ctx, refused.StatusCode, refused.Message, refused.Details); return; }
    var gate = ctx.RequestServices.GetRequiredService<IOperationGate>();
    using var _ = await gate.EnterAsync(ctx.RequestAborted);
    var store = ctx.RequestServices.GetRequiredService<ITmsStore>();
    var op = ctx.RequestServices.GetRequiredService<IOperatorContext>();
    var endpoint = ctx.GetEndpoint();
    var remote = ctx.Connection.RemoteIpAddress;
    op.ClientAddress = remote is null ? null : (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
    op.ClientAgent = ctx.Request.Headers.UserAgent.ToString();

    // Ko zove: prijavljen korisnik (kolačić) ili mašinski klijent (API ključ: uređaji, ERP).
    var viaCookie = false; var viaKey = false;
    if (ctx.User.Identity?.IsAuthenticated == true && int.TryParse(ctx.User.FindFirst("uid")?.Value, out var uid) && store.Find<User>(uid) is { Active: true } user)
    {
        op.Name = user.FullName; op.UserId = user.Id; op.CompanyId = user.CompanyId; viaCookie = true;
        // Spoljnom korisniku uloga ne daje nijedno pravo: otvoren mu je samo portal.
        if (user.CompanyId is null) foreach (var p in store.Find<Role>(user.RoleId)?.Permissions ?? new()) op.Permissions.Add(p);
        // Druga potvrda i dozvoljen način prijave proveravaju se ovde za svaku prijavu, pa ih ne zaobilazi ni kartica, ni portal, ni novi način prijave.
        var session = ctx.RequestServices.GetRequiredService<SessionGuard>(); session.Read(user, ctx.User);
        if (session.Stop is { } stop)
        {
            op.Permissions.Clear();
            if (endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null && (stop.StatusCode == 401 || endpoint?.Metadata.GetMetadata<AllowedBeforeSecondFactor>() is null)) { await Fail(ctx, stop.StatusCode, stop.Message, stop.Details); return; }
        }
        // Dok ne promeni lozinku koju mu je postavio neko drugi ili koja je istekla, korisniku su otvorene samo rute za to.
        if (endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null && endpoint?.Metadata.GetMetadata<AllowedBeforePasswordChange>() is null
            && !session.ViaCompany && ctx.RequestServices.GetRequiredService<UserService>().MustChange(user))
        {
            await Fail(ctx, 403, "Lozinka mora biti promenjena pre nastavka rada.", new[] { PasswordChangeRequired });
            return;
        }
    }
    else if (ctx.Request.Headers["X-Api-Key"].FirstOrDefault() is { Length: > 0 } presented && apiKeys.FirstOrDefault(k => k.Key.Length > 0 && SameKey(k.Key, presented)) is { } key)
    {
        op.Name = key.Name; viaKey = true;
        foreach (var p in key.Permissions) op.Permissions.Add(p);
    }
    else if (ctx.Request.Headers.ContainsKey("X-Api-Key"))
    {
        // Pogrešan ključ se broji kao neuspela prijava sa te adrese, da se ključevi ne mogu pogađati bez kraja.
        var throttle = ctx.RequestServices.GetRequiredService<SignInThrottle>();
        try { throttle.Check(op.ClientAddress); } catch (TmsException ex) { await Fail(ctx, ex.StatusCode, ex.Message, Array.Empty<string>()); return; }
        throttle.Failed(op.ClientAddress);
    }

    if (endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null && op.Name is null) { await Fail(ctx, 401, "Potrebna je prijava.", Array.Empty<string>()); return; }
    // Korisnik kupca ili prevoznika sme samo na portal, a na portal ne sme niko drugi; nova ruta mu je zatvorena dok se izričito ne otvori.
    var portal = endpoint?.Metadata.GetMetadata<PortalAccess>() is not null;
    if (op.CompanyId is not null ? !portal && endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null && endpoint?.Metadata.GetMetadata<AllowedBeforePasswordChange>() is null : portal)
    {
        await Fail(ctx, 403, op.CompanyId is null ? "Portal je samo za korisnike kupaca i prevoznika." : "Ova adresa nije deo portala.", Array.Empty<string>());
        return;
    }
    // Zahtevi koji menjaju podatke uz kolačić moraju nositi zaglavlje koje strana sa drugog sajta ne može da postavi.
    if (viaCookie && !HttpMethods.IsGet(ctx.Request.Method) && !ctx.Request.Headers.ContainsKey("X-Tms-Client")) { await Fail(ctx, 400, "Nedostaje zaglavlje X-Tms-Client.", Array.Empty<string>()); return; }
    // Zahtev iz vežbe se od ove tačke izvršava u probnom terminalu: druge službe, drugo skladište, druga prava.
    IDisposable? practice; try { practice = TrainingRequests.Enter(ctx, op); } catch (TmsException ex) { await Fail(ctx, ex.StatusCode, ex.Message, ex.Details); return; }
    using var inPractice = practice; if (practice is not null) { store = ctx.RequestServices.GetRequiredService<ITmsStore>(); op = ctx.RequestServices.GetRequiredService<IOperatorContext>(); }
    // Ključ sa samo uskim pravima (kiosk) ne vidi ni rute otvorene svakom prijavljenom: sme samo ono što njegovo pravo izričito otvara.
    if (viaKey && op.Permissions.Count > 0 && op.Permissions.All(Permissions.IsNarrow)
        && endpoint?.Metadata.GetMetadata<NeedPermission>() is null && endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null)
    {
        await Fail(ctx, 403, "Ključ uređaja nema pristup ovoj adresi.", Array.Empty<string>());
        return;
    }
    if (endpoint?.Metadata.GetMetadata<NeedPermission>() is { } need && !op.Has(need.Permission) && !(need.Alternative is { } other && op.Has(other)))
    {
        var description = Permissions.All.FirstOrDefault(p => p.Key == need.Permission).Description ?? need.Permission;
        await Fail(ctx, 403, $"Nemate pravo za ovu radnju: {description}.", Array.Empty<string>());
        return;
    }
    // Otvaranje i potvrda transakcije ne zavise od toga da li je klijent još na vezi: operacija koja je završena se potvrđuje
    // i kada je klijent u međuvremenu otišao (zatvoren pregledač, osvežena strana), a ona koja nije ni počela se preskače.
    if (ctx.RequestAborted.IsCancellationRequested) return;
    try { await store.BeginAsync(CancellationToken.None); } catch (TmsException ex) { await Fail(ctx, ex.StatusCode, ex.Message, ex.Details); return; }
    try
    {
        await next();
        await store.CommitAsync(CancellationToken.None);
    }
    catch (OperationCanceledException)
    {
        // Klijent je prekinuo vezu usred operacije: sve njene izmene se poništavaju, bez upisa greške.
        try { await store.RollbackAsync(CancellationToken.None); } catch (Exception inner) { app.Logger.LogError(inner, "Greška pri zatvaranju transakcije"); }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        // Poneka greška nosi zapis koji treba sačuvati (npr. odbijena prijava); sve ostalo se poništava.
        try { if (ex is TmsException { KeepChanges: true }) await store.CommitAsync(CancellationToken.None); else await store.RollbackAsync(CancellationToken.None); }
        catch (Exception inner) { app.Logger.LogError(inner, "Greška pri zatvaranju transakcije"); }
        switch (ex)
        {
            case TmsException t: await Fail(ctx, t.StatusCode, t.Message, t.Details); break;
            case IntegrationNotImplementedException: await Fail(ctx, 501, ex.Message, Array.Empty<string>()); break;
            case BadHttpRequestException: await Fail(ctx, 400, "Neispravan zahtev: " + ex.Message, Array.Empty<string>()); break;
            case System.Text.Json.JsonException: await Fail(ctx, 400, "Neispravan JSON: " + ex.Message, Array.Empty<string>()); break;
            default:
                app.Logger.LogError(ex, "Neočekivana greška");
                await Fail(ctx, 500, "Neočekivana greška na serveru.", Array.Empty<string>());
                break;
        }
    }
});

// Za razdelnik opterećenja i nadzor: 200 samo na serveru koji radi. Ne dira bazu i ne traži prijavu.
app.MapGet("/health", (NodeState node) => Results.Json(new { role = node.Role.ToString(), node = node.Name }, statusCode: node.Serving ? 200 : 503)).ExcludeFromDescription();
app.MapTmsEndpoints(modes);
app.MapCompanySignIn();
// Web ekrani (React, src/Tms.Web) su jedna strana koja putanje rešava sama (/nalozi/12, /zalihe...), pa svaka adresa
// koja nije fajl, API ni Swagger vodi na njen index.html. Nepoznata API adresa ostaje greška, da je klijent ne zameni za odgovor.
app.MapFallback("{*path:nonfile}", async ctx =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/swagger") || !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
    {
        await Fail(ctx, 404, "Nepoznata adresa.", Array.Empty<string>());
        return;
    }
    // Kiosk za vozače (src/Tms.Kiosk) je posebna aplikacija na adresi /kiosk/; njene adrese vode na njen index.html, ne na ekrane operatera.
    var kiosk = ctx.Request.Path.StartsWithSegments("/kiosk");
    var index = app.Environment.WebRootFileProvider.GetFileInfo(kiosk ? "kiosk/index.html" : "index.html");
    if (!index.Exists)
    {
        ctx.Response.StatusCode = 404;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync(kiosk
            ? "Kiosk nije izgrađen. U folderu src/Tms.Kiosk pokrenuti: npm ci, pa npm run build (ili npm run dev za razvoj)."
            : "Web ekrani nisu izgrađeni. U folderu src/Tms.Web pokrenuti: npm ci, pa npm run build (ili npm run dev za razvoj).");
        return;
    }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    await ctx.Response.SendFileAsync(index);
});
if (!app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists)
    app.Logger.LogWarning("Web ekrani nisu izgrađeni, pa servis ima samo API. Izgradnja: npm ci i npm run build u src/Tms.Web, pre dotnet publish.");
else if (!app.Environment.WebRootFileProvider.GetFileInfo("kiosk/index.html").Exists)
    app.Logger.LogWarning("Kiosk za vozače nije izgrađen, pa adresa /kiosk/ ne radi. Izgradnja: npm ci i npm run build u src/Tms.Kiosk, pre dotnet publish.");
// Posle nadogradnje u kojoj wwwroot nije obrisan ostaju fajlovi ranijih ekrana. Ne koriste se, ali ne treba da stoje na serveru.
var leftovers = new[] { "app.js", "style.css", "app/index.html" }.Where(f => app.Environment.WebRootFileProvider.GetFileInfo(f).Exists).ToList();
if (leftovers.Count > 0)
    app.Logger.LogWarning("U folderu wwwroot su ostaci ranije objave ({Files}). Ne koriste se; pri nadogradnji se wwwroot briše pre kopiranja nove objave.", string.Join(", ", leftovers));
app.Run();

// Fajlovi web ekrana u /assets nose otisak sadržaja u imenu i ne menjaju se, pa ih pregledač čuva trajno.
// index.html pregledač proverava pri svakom otvaranju, da posle nadogradnje niko ne ostane na staroj verziji.
static void CacheStaticFile(StaticFileResponseContext file) =>
    file.Context.Response.Headers.CacheControl = file.Context.Request.Path.StartsWithSegments("/assets") || file.Context.Request.Path.StartsWithSegments("/kiosk/assets")
        ? "public, max-age=31536000, immutable" : "no-cache";

static bool SameKey(string expected, string presented) =>
    CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(presented)));

static Task Fail(HttpContext ctx, int status, string error, IReadOnlyList<string> details)
{
    if (ctx.Response.HasStarted) return Task.CompletedTask;
    ctx.Response.StatusCode = status;
    // Poruke su u kodu na srpskom; prevode se tek ovde, na jezik klijenta. Oznake za program (npr. PIN_INVALID) prolaze nepromenjene.
    var language = ctx.Request.Headers.AcceptLanguage.ToString();
    return ctx.Response.WriteAsJsonAsync(new { error = MessageCatalog.Translate(error, language), details = details.Select(d => MessageCatalog.Translate(d, language)).ToList() });
}

public partial class Program { }
