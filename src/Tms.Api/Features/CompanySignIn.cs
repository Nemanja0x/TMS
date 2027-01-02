using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Tms.Application;
using Tms.Domain;

namespace Tms.Api;

/// <summary>Prijava nalogom firme (OpenID Connect): kod sa PKCE, zvaničan Microsoft paket. Dok se ne podesi, ne postoji ni ruta ni dugme.</summary>
public static class CompanySignIn
{
    public const string Scheme = "company", Temporary = "company.pending", StartPath = "/signin/company", CallbackPath = "/signin-oidc", SecretVariable = "TMS_OIDC_CLIENT_SECRET";
    private const string Iss = "c.iss", Sub = "c.sub", Email = "c.email", Name = "c.name", Group = "c.group", Method = "c.amr", Over = "c.over";

    public static void AddCompanySignIn(this IServiceCollection services, IConfiguration config)
    {
        var options = config.GetSection("Security:Oidc").Get<CompanyOptions>() ?? new(); if (!options.Enabled) return;
        if (!string.IsNullOrEmpty(config["Security:Oidc:ClientSecret"])) throw new InvalidOperationException($"Tajna za prijavu nalogom firme ne sme da stoji u podešavanjima. Upišite je u promenljivu okruženja {SecretVariable}.");
        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) || authority.Scheme != Uri.UriSchemeHttps && !authority.IsLoopback) throw new InvalidOperationException("Security:Oidc:Authority mora biti https adresa izdavača.");
        services.AddAuthentication().AddCookie(Temporary, o =>
        {
            // Nosi samo potvrđen nalog firme do prve sledeće adrese; ne otvara nijednu rutu.
            o.Cookie.Name = "tms.company"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Lax; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; o.ExpireTimeSpan = TimeSpan.FromMinutes(5); o.SlidingExpiration = false;
        }).AddOpenIdConnect(Scheme, o =>
        {
            o.Authority = options.Authority; o.ClientId = options.ClientId; o.ClientSecret = Environment.GetEnvironmentVariable(SecretVariable); o.RequireHttpsMetadata = !authority.IsLoopback;
            o.SignInScheme = Temporary; o.CallbackPath = CallbackPath; o.ResponseType = OpenIdConnectResponseType.Code; o.ResponseMode = OpenIdConnectResponseMode.Query; o.UsePkce = true; o.SaveTokens = false; o.MapInboundClaims = false; o.GetClaimsFromUserInfoEndpoint = false;
            o.CorrelationCookie.SameSite = SameSiteMode.Lax; o.NonceCookie.SameSite = SameSiteMode.Lax; o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; o.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.Scope.Clear(); o.Scope.Add("openid"); o.Scope.Add("profile"); o.Scope.Add("email");
            o.Events.OnTokenValidated = c =>
            {
                // Dalje ide samo ono što treba za povezivanje, da privremeni kolačić ostane mali.
                var from = c.Principal!; var claims = new List<Claim>(); void Add(string type, string? value) { if (!string.IsNullOrEmpty(value)) claims.Add(new(type, value)); }
                Add(Iss, from.FindFirstValue("iss")); Add(Sub, from.FindFirstValue("sub")); Add(Email, from.FindFirstValue("email") ?? from.FindFirstValue("preferred_username")); Add(Name, from.FindFirstValue("name"));
                foreach (var g in from.FindAll(options.GroupsClaim).Take(300)) Add(Group, g.Value); foreach (var m in from.FindAll("amr")) Add(Method, m.Value); if (from.HasClaim(x => x.Type is "_claim_names" or "hasgroups")) Add(Over, "1");
                c.Principal = new(new ClaimsIdentity(claims, Scheme)); return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = c =>
            {
                c.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Tms.CompanySignIn").LogWarning("Prijava nalogom firme nije uspela: {Error}", c.Failure?.Message);
                c.Response.Redirect("/?prijava=failed"); c.HandleResponse(); return Task.CompletedTask;
            };
        });
    }

    /// <summary>Početak prijave stoji van /api, jer pregledač odlazi na adresu izdavača, a ne čeka odgovor servisa.</summary>
    public static void MapCompanySignIn(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<CompanyOptions>>().Value.Enabled) return;
        app.MapGet(StartPath, () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/api/auth/company/finish" }, new[] { Scheme })).ExcludeFromDescription();
    }

    public static async Task<IResult> FinishAsync(HttpContext ctx, CompanySignInService service, Microsoft.Extensions.Options.IOptions<CompanyOptions> options, ITmsStore store, CancellationToken ct)
    {
        if (!options.Value.Enabled) throw TmsException.NotFound("Prijava nalogom firme");
        var pending = await ctx.AuthenticateAsync(Temporary); await ctx.SignOutAsync(Temporary); if (!pending.Succeeded) return Results.Redirect("/?prijava=failed"); var p = pending.Principal;
        var entry = service.Enter(new(p.FindFirstValue(Iss) ?? "", p.FindFirstValue(Sub) ?? "", p.FindFirstValue(Email), p.FindFirstValue(Name), p.FindAll(Group).Select(c => c.Value).ToList(), p.HasClaim(c => c.Type == Over), p.FindAll(Method).Select(c => c.Value).ToList()));
        await store.SaveChangesAsync(ct); if (entry.User is not { } user) return Results.Redirect("/?prijava=" + entry.Problem);
        await SignInAsync(ctx, user, true, entry.FactorDone ? SessionGuard.ProviderFactor : null); return Results.Redirect("/");
    }

    /// <summary>Izdaje kolačić prijave. <paramref name="factor"/> je oznaka potvrđenog drugog koraka; bez nje prijava čeka.</summary>
    public static Task SignInAsync(HttpContext ctx, User user, bool company, string? factor)
    {
        var claims = new List<Claim> { new(SessionGuard.UserClaim, user.Id.ToString()), new(ClaimTypes.Name, user.Username) }; if (company) claims.Add(new(SessionGuard.CompanyClaim, "1")); if (factor is not null) claims.Add(new(SessionGuard.FactorClaim, factor));
        return ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    }
}
