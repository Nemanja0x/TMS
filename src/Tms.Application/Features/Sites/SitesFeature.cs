using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Funkcija: više terminala i bezbednost za velike kupce.</summary>
public sealed class SitesFeature : IFeature
{
    public const string SitesManage = "sites.manage", SecurityManage = "security.manage";
    public static readonly (string Key, string Description)[] Permissions = { (SitesManage, "Centar: slanje i preusmeravanje naloga na terminale"), (SecurityManage, "Bezbednosna podešavanja, pregled bezbednosti i izvoz istorije izmena") };

    private readonly ITmsStore _store; private readonly Journal _journal; private readonly SitesClock _clock; private readonly SitesService _sites; private readonly SecurityReview _review; private readonly AuditChain _chain;
    public SitesFeature(ITmsStore store, Journal journal, SitesClock clock, SitesService sites, SecurityReview review, AuditChain chain) { _store = store; _journal = journal; _clock = clock; _sites = sites; _review = review; _chain = chain; }

    public static void Register(IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddScoped<IFeature, SitesFeature>().AddSingleton<SitesClock>().AddScoped<SitesService>().AddScoped<SiteReporter>().AddScoped<SecuritySettingsService>().AddScoped<SessionGuard>().AddScoped<SecondFactorService>();
        services.AddScoped<CompanySignInService>().AddScoped<ApprovalActions>().AddScoped<ApprovalService>().AddScoped<AuditChain>().AddScoped<SecurityReview>();
        services.AddSingleton<IConfigureOptions<CompanyOptions>>(sp => new ConfigureOptions<CompanyOptions>(o => sp.GetService<IConfiguration>()?.GetSection("Security:Oidc").Bind(o)));
        services.AddSingleton<IConfigureOptions<EmergencyOptions>>(sp => new ConfigureOptions<EmergencyOptions>(o => { var c = sp.GetService<IConfiguration>(); o.Exempt = c?.GetSection("Security:TwoFactor:Exempt").Get<List<string>>() ?? new(); o.ApprovalsOff = bool.TryParse(c?["Security:Approvals:Disabled"], out var off) && off; }));
    }

    public IEnumerable<AttentionItem> Attention()
    {
        foreach (var item in _sites.Attention()) yield return item;
        var now = _journal.Now; var waiting = _store.Set<ApprovalRequest>().Count(r => r.Status == ApprovalStatus.Waiting && r.ExpiresUtc > now);
        if (waiting > 0) yield return new(AttentionLevel.Today, "approvals", $"Izmena koje čekaju odobrenje drugog lica: {waiting}.", "Pogledajte šta se menja, pa odobrite ili odbijte.", "/odobrenja");
        if (_clock.Chain is { Ok: false }) yield return new(AttentionLevel.Now, "audit-chain", "Istorija izmena se ne slaže sa svojim pečatima.", "Otvorite pregled bezbednosti i utvrdite ko je imao pristup bazi.", "/bezbednost");
    }

    public IEnumerable<FeatureTool> Tools()
    {
        yield return new("terminali", "Svi terminali koji se javljaju centru: stanje, red, prosečan utovar i čekanje, gubici, otvoreni problemi i objašnjenje razlika između terminala.", Array.Empty<(string, string, string, bool)>(), _ => _sites.Answer(),
            new[] { "terminali", "terminale", "svi terminal", "svih terminal", "izmedju terminal", "drugi terminal", "drugom terminal", "drugim terminal", "terminals", "other terminal", "all terminal" });
    }

    public Task TickAsync(CancellationToken ct = default)
    {
        var now = _journal.Now;
        if (_clock.NextFastUtc <= now) { _clock.NextFastUtc = now.AddSeconds(5); _sites.Progress(); _review.WatchKeys(); }
        if (_clock.NextSlowUtc <= now) { var more = _chain.Seal(); _clock.NextSlowUtc = now.AddSeconds(more ? 2 : 60); ApprovalService.Expire(_store, now); if (!more && _clock.NextChainUtc <= now) { _clock.NextChainUtc = now.AddHours(1); _review.Chain(fresh: true); } }
        return Task.CompletedTask;
    }
}
