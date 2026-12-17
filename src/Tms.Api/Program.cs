using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Tms.Api;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Production;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "tms.auth"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(10); o.SlidingExpiration = true;
    // API ne preusmerava na stranu za prijavu, nego vraća status.
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddTmsApplication();
builder.Services.AddTmsInfrastructure(builder.Configuration);

var app = builder.Build();
var modes = app.Services.GetRequiredService<IntegrationModes>();
var apiKeys = app.Configuration.GetSection("Security:ApiKeys").Get<List<ApiKeyEntry>>() ?? new();

// Početni podaci, prvi administrator i usklađivanje simulacije sa stanjem skladišta.
using (var scope = app.Services.CreateScope())
{
    var store = app.Services.GetRequiredService<InMemoryStore>();
    var fresh = store.IsEmpty && app.Configuration.GetValue("Seed:Demo", true);
    if (fresh) SeedData.Run(scope.ServiceProvider);
    if (modes.AnySimulated) SimulationBootstrap.Sync(scope.ServiceProvider, fresh);
    var generated = scope.ServiceProvider.GetRequiredService<UserService>().EnsureInitialSetup(app.Configuration["Security:InitialAdminPassword"]);
    if (generated is not null)
        app.Logger.LogWarning("Kreiran je početni korisnik 'admin' sa lozinkom: {Password}  (prikazuje se samo sada; promenite je posle prve prijave)", generated);
}
foreach (var (port, mode) in modes.Ports)
    app.Logger.LogInformation("Port {Port}: {Mode}", port, mode == IntegrationMode.Simulation ? "SIMULACIJA" : "PRODUKCIJA");

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();

// Svaki API zahtev je jedna poslovna operacija: prolazi proveru identiteta i prava, ulazi kroz kapiju,
// a greške se vraćaju u jednom obliku.
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    var gate = ctx.RequestServices.GetRequiredService<IOperationGate>();
    using var _ = await gate.EnterAsync(ctx.RequestAborted);
    var store = ctx.RequestServices.GetRequiredService<ITmsStore>();
    var op = ctx.RequestServices.GetRequiredService<IOperatorContext>();
    var endpoint = ctx.GetEndpoint();

    // Ko zove: prijavljen korisnik (kolačić) ili mašinski klijent (API ključ: uređaji, ERP).
    var viaCookie = false;
    if (ctx.User.Identity?.IsAuthenticated == true && int.TryParse(ctx.User.FindFirst("uid")?.Value, out var uid) && store.Find<User>(uid) is { Active: true } user)
    {
        op.Name = user.FullName; op.UserId = user.Id; viaCookie = true;
        foreach (var p in store.Find<Role>(user.RoleId)?.Permissions ?? new()) op.Permissions.Add(p);
    }
    else if (ctx.Request.Headers["X-Api-Key"].FirstOrDefault() is { Length: > 0 } presented && apiKeys.FirstOrDefault(k => k.Key.Length > 0 && SameKey(k.Key, presented)) is { } key)
    {
        op.Name = key.Name;
        foreach (var p in key.Permissions) op.Permissions.Add(p);
    }

    if (endpoint?.Metadata.GetMetadata<AnonymousAccess>() is null && op.Name is null) { await Fail(ctx, 401, "Potrebna je prijava.", Array.Empty<string>()); return; }
    // Zahtevi koji menjaju podatke uz kolačić moraju nositi zaglavlje koje strana sa drugog sajta ne može da postavi.
    if (viaCookie && !HttpMethods.IsGet(ctx.Request.Method) && !ctx.Request.Headers.ContainsKey("X-Tms-Client")) { await Fail(ctx, 400, "Nedostaje zaglavlje X-Tms-Client.", Array.Empty<string>()); return; }
    if (endpoint?.Metadata.GetMetadata<NeedPermission>() is { } need && !op.Has(need.Permission))
    {
        var description = Permissions.All.FirstOrDefault(p => p.Key == need.Permission).Description ?? need.Permission;
        await Fail(ctx, 403, $"Nemate pravo za ovu radnju: {description}.", Array.Empty<string>());
        return;
    }
    try
    {
        await next();
        await store.SaveChangesAsync(ctx.RequestAborted);
    }
    catch (TmsException ex) { await Fail(ctx, ex.StatusCode, ex.Message, ex.Details); }
    catch (IntegrationNotImplementedException ex) { await Fail(ctx, 501, ex.Message, Array.Empty<string>()); }
    catch (BadHttpRequestException ex) { await Fail(ctx, 400, "Neispravan zahtev: " + ex.Message, Array.Empty<string>()); }
    catch (System.Text.Json.JsonException ex) { await Fail(ctx, 400, "Neispravan JSON: " + ex.Message, Array.Empty<string>()); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogError(ex, "Neočekivana greška");
        await Fail(ctx, 500, "Neočekivana greška na serveru.", Array.Empty<string>());
    }
});

app.MapTmsEndpoints(modes);
app.Run();

static bool SameKey(string expected, string presented) =>
    CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(presented)));

static Task Fail(HttpContext ctx, int status, string error, IReadOnlyList<string> details)
{
    if (ctx.Response.HasStarted) return Task.CompletedTask;
    ctx.Response.StatusCode = status;
    return ctx.Response.WriteAsJsonAsync(new { error, details });
}

public partial class Program { }
