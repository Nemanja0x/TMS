using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

/// <summary>Ruta koja radi i dok prijava čeka drugu potvrdu: samo ono što je potrebno da se potvrda da.</summary>
public record AllowedBeforeSecondFactor;
public record FactorCodeRequest(string? Code);
public record DecisionRequest(bool Approve, string? Reason);
public record ChainFileRequest(string Content);

/// <summary>Rute za funkciju: više terminala i bezbednost za velike kupce.</summary>
public static class SitesEndpoints
{
    private static string Tr(string? text, HttpContext ctx) => MessageCatalog.Translate(text ?? "", ctx.Request.Headers.AcceptLanguage.ToString());
    private static List<string> Tr(IEnumerable<string> texts, HttpContext ctx) => texts.Select(t => Tr(t, ctx)).ToList();
    private static ChainCheck Tr(ChainCheck c, HttpContext ctx) => c with { Text = Tr(c.Text, ctx) };
    private static ApprovalView Tr(ApprovalView v, HttpContext ctx) => v with { Title = Tr(v.Title, ctx) };
    private static T Shown<T>(T entity, Action<T> change) where T : Entity { var copy = Audit.Copy(entity); change(copy); return copy; }
    private static SiteReroute Tr(SiteReroute r, HttpContext ctx) => Shown(r, c => { c.Reasons = Tr(r.Reasons, ctx); c.Result = r.Result is null ? null : Tr(r.Result, ctx); });
    /// <summary>Ključ uređaja nema drugu potvrdu, pa bezbednost menja samo prijavljen čovek.</summary>
    private static void Person(IOperatorContext op) { if (op.UserId is null) throw new TmsException("Bezbednost menja samo prijavljen korisnik, ne ključ uređaja.", 403); }

    public static void MapSitesEndpoints(this RouteGroupBuilder api)
    {
        // ---------- Terminali ----------
        var sites = api.MapGroup("/sites");
        sites.MapGet("", (SitesService s, HttpContext ctx) => { var v = s.View(); return v with { Sites = v.Sites.Select(r => r.Report is null ? r : r with { Report = Shown(r.Report, c => c.Problems = Tr(r.Report.Problems, ctx)) }).ToList() }; });
        sites.MapGet("/comparison", (SitesService s, HttpContext ctx) => { var c = s.Compare(); return c with { Findings = c.Findings.Select(f => f with { Text = Tr(f.Text, ctx), Evidence = Tr(f.Evidence, ctx) }).ToList(), Missing = Tr(c.Missing, ctx), Note = Tr(c.Note, ctx) }; });
        sites.MapPut("/rules", (SiteRules r, SitesService s) => { if (s.Rules().Id != 0) Concurrency.Require(r.Version); return s.SaveRules(r); }).Need(SitesFeature.SitesManage);
        sites.MapGet("/orders", (SitesService s, HttpContext ctx) =>
        {
            var v = s.Orders(); return new SiteOrders(v.Orders.Select(o => o with { Result = o.Result is null ? null : Tr(o.Result, ctx) }).ToList(), v.Suggestions.Select(x => x with { Reasons = Tr(x.Reasons, ctx) }).ToList(), v.Reroutes.Select(r => Tr(r, ctx)).ToList());
        }).Need(SitesFeature.SitesManage);
        sites.MapPost("/{site}/orders", (string site, ErpLoadingOrder order, SitesService s) => s.Send(site, order)).Need(SitesFeature.SitesManage);
        sites.MapPost("/{site}/orders/check", (string site, ErpLoadingOrder order, SitesService s, HttpContext ctx) => { var c = s.Check(site, order); return c with { Problems = Tr(c.Problems, ctx) }; }).Need(SitesFeature.SitesManage);
        sites.MapPost("/orders/{id:int}/cancel", (int id, SitesService s) => s.Cancel(id)).Need(SitesFeature.SitesManage);
        sites.MapPost("/orders/{id:int}/reroute", (int id, RerouteInput r, SitesService s, HttpContext ctx) => Tr(s.Accept(id, r.ToSite), ctx)).Need(SitesFeature.SitesManage);
        sites.MapPost("/orders/{id:int}/dismiss", (int id, SitesService s, HttpContext ctx) => Tr(s.Dismiss(id), ctx)).Need(SitesFeature.SitesManage);

        // ---------- Druga potvrda (svako za svoj nalog, i korisnik portala) ----------
        var factor = api.MapGroup("/auth/second-factor").WithMetadata(new AllowedBeforePasswordChange());
        factor.MapGet("", (SecondFactorService f) => f.State()).WithMetadata(new AllowedBeforeSecondFactor());
        factor.MapPost("/setup", (FactorCodeRequest r, SecondFactorService f, HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-store"; return f.Begin(r.Code); }).WithMetadata(new AllowedBeforeSecondFactor());
        factor.MapPost("/enable", async (FactorCodeRequest r, SecondFactorService f, SessionGuard session, IOperatorContext op, ITmsStore s, HttpContext ctx) =>
        {
            var result = f.Enable(r.Code); await CompanySignIn.SignInAsync(ctx, s.Get<User>(op.UserId!.Value), session.ViaCompany, result.Stamp); ctx.Response.Headers.CacheControl = "no-store"; return new { codes = result.Codes };
        }).WithMetadata(new AllowedBeforeSecondFactor());
        factor.MapPost("/verify", async (FactorCodeRequest r, SecondFactorService f, SessionGuard session, IOperatorContext op, ITmsStore s, HttpContext ctx) =>
        {
            var stamp = f.Verify(r.Code); await CompanySignIn.SignInAsync(ctx, s.Get<User>(op.UserId!.Value), session.ViaCompany, stamp); return Results.NoContent();
        }).WithMetadata(new AllowedBeforeSecondFactor());
        factor.MapPost("/codes", (FactorCodeRequest r, SecondFactorService f, HttpContext ctx) => { ctx.Response.Headers.CacheControl = "no-store"; return new { codes = f.RenewCodes(r.Code) }; });
        factor.MapPost("/disable", (FactorCodeRequest r, SecondFactorService f) => { f.Disable(r.Code); return Results.NoContent(); });
        api.MapGet("/users/second-factor", (ITmsStore s) => s.Set<UserFactor>().Where(f => f.ActivatedUtc != null).OrderBy(f => f.UserId).Select(f => f.UserId).ToList()).Need(Permissions.UsersManage);
        api.MapDelete("/users/{id:int}/second-factor", (int id, SecondFactorService f, ApprovalService approvals, IOperatorContext op) => { Person(op); approvals.Run("factor.reset", new IdInput(id), () => f.Reset(id)); return Results.NoContent(); }).Need(Permissions.UsersManage);

        // ---------- Prijava nalogom firme ----------
        api.MapGet("/auth/company/finish", CompanySignIn.FinishAsync).WithMetadata(new AnonymousAccess()).ExcludeFromDescription();
        api.MapGet("/company-identities", (CompanySignInService c) => c.List()).Need(Permissions.UsersManage);
        api.MapPut("/company-identities/{id:int}", (int id, LinkInput r, CompanySignInService c, ApprovalService approvals, IOperatorContext op) => { Person(op); Concurrency.Require(r.Version); r = r with { IdentityId = id }; return approvals.Run("identity", r, () => c.Link(r)); }).Need(Permissions.UsersManage);

        // ---------- Odobrenje drugog lica ----------
        api.MapGet("/approvals", (ApprovalService a, HttpContext ctx) => a.List().Select(v => Tr(v, ctx)).ToList());
        api.MapPost("/approvals/{id:int}/decide", (int id, DecisionRequest r, ApprovalService a, HttpContext ctx) => Tr(a.Decide(id, r.Approve, r.Reason), ctx));
        api.MapPost("/approvals/{id:int}/withdraw", (int id, ApprovalService a, HttpContext ctx) => Tr(a.Withdraw(id), ctx));

        // ---------- Bezbednost ----------
        var security = api.MapGroup("/security");
        security.MapGet("", (SecurityReview r, HttpContext ctx) => { var v = r.Overview(ctx.Request.IsHttps); return v with { Findings = v.Findings.Select(f => f with { Text = Tr(f.Text, ctx), Advice = Tr(f.Advice, ctx), Items = Tr(f.Items, ctx) }).ToList(), Chain = Tr(v.Chain, ctx) }; }).Need(SitesFeature.SecurityManage);
        security.MapGet("/settings", (SecuritySettingsService s, HttpContext ctx) => new { settings = s.Current(), kinds = ApprovalKinds.All.Select(k => new { key = k.Key, title = Tr(k.Title, ctx), holders = s.Holders(k.Permission).Count }), roles = Roles(ctx), employees = Employees(ctx) }).Need(SitesFeature.SecurityManage);
        security.MapPut("/settings", (SecuritySettings r, SecuritySettingsService s, ApprovalService approvals, IOperatorContext op) => { Person(op); if (s.Current().Id != 0) Concurrency.Require(r.Version); return approvals.Run("security", r, () => s.Save(r)); }).Need(SitesFeature.SecurityManage);
        security.MapPost("/chain/verify", (AuditChain c, HttpContext ctx) => { while (c.Seal()) { } return Tr(c.Verify(), ctx); }).Need(SitesFeature.SecurityManage);
        security.MapPost("/chain/export", (DateOnly from, DateOnly to, AuditChain c) => c.Export(from, to)).Need(SitesFeature.SecurityManage);
        security.MapPost("/chain/check-file", (ChainFileRequest r, AuditChain c, HttpContext ctx) => Tr(c.CheckFile(r.Content), ctx)).Need(SitesFeature.SecurityManage);
    }
    private static object Roles(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ITmsStore>().Set<Role>().OrderBy(r => r.Id).ToList().Select(r => new { id = r.Id, name = r.Name }).ToList();
    private static object Employees(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ITmsStore>().Set<User>().Where(u => u.Active && u.CompanyId == null).OrderBy(u => u.Id).ToList().Select(u => new { id = u.Id, name = $"{u.FullName} ({u.Username})" }).ToList();
}
