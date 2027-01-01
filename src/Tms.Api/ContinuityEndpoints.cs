using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Infrastructure;

namespace Tms.Api;

public record CenterOverview(List<CenterSite> Sites, List<CenterOrder> Orders);
public record CenterSummary(string Site, string? Goods, TransactionDirection Direction, int Lines, decimal QuantityL15, decimal MassKg);

/// <summary>Rute za rad bez prekida: uloga servera, naknadni unos, spisak za rad bez sistema i veza sa centrom.</summary>
public static class ContinuityEndpoints
{
    public static void MapContinuityEndpoints(this RouteGroupBuilder api)
    {
        static string Tr(string? text, HttpContext ctx) => MessageCatalog.Translate(text ?? "", ctx.Request.Headers.AcceptLanguage.ToString());
        api.MapGet("/node", (NodeHost node, CancellationToken ct) => node.StatusAsync(ct));
        api.MapPost("/node/handover", async (NodeHost node, Journal journal, CancellationToken ct) => { await node.HandoverAsync(ct); journal.Write(LogCategory.Operator, "Posao se predaje rezervnom serveru."); return Results.Accepted(); }).Need(Permissions.NodeManage);

        api.MapGet("/late-entries", (ITmsStore s, HttpContext ctx) => s.Set<LateEntry>().OrderByDescending(e => e.Id).Take(200).ToList().Select(e => { var c = Audit.Copy(e); c.Findings = e.Findings.Select(f => Tr(f, ctx)).ToList(); return c; }).ToList());
        api.MapPost("/late-entries", (LateInput r, ContinuityService c, CancellationToken ct) => c.EnterAsync(r, ct)).Need(Permissions.ManualTransaction);
        api.MapGet("/outage-list", (ContinuityService c, IOptions<PrintingOptions> printing) => { var (title, html) = c.OutageList(); return Results.File(new PdfRenderer(printing.Value).Render(title, html), "application/pdf", "tms-rad-bez-sistema.pdf"); });

        var x = api.MapGroup("/center");
        x.MapGet("/status", (CenterNodeService n, HttpContext ctx) => { var s = n.Status(); return s with { LastError = s.LastError is null ? null : Tr(s.LastError, ctx) }; });
        // Javlja se terminal, ključem čiji je naziv njegova oznaka.
        x.MapPost("/sync", (CenterRequest r, CenterService c, IOperatorContext op) => c.Receive(op.Name ?? "", r)).Need(Permissions.CenterNode);
        x.MapGet("/overview", (ITmsStore s) => new CenterOverview(s.Set<CenterSite>().OrderBy(y => y.Code).ToList(), s.Set<CenterOrder>().OrderByDescending(o => o.Id).Take(100).ToList()));
        x.MapGet("/summary", (DateOnly from, DateOnly to, ITmsStore s, TerminalService t) =>
        {
            DateTime a = t.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = t.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
            return s.Set<CenterLoad>().Where(l => l.CompletedUtc >= a && l.CompletedUtc < b).ToList().GroupBy(l => (l.Site, l.Goods, l.Direction)).OrderBy(g => g.Key.Site).ThenBy(g => g.Key.Goods).Select(g => new CenterSummary(g.Key.Site, g.Key.Goods, g.Key.Direction, g.Count(), g.Sum(l => l.QuantityL15), g.Sum(l => l.MassKg))).ToList();
        });
        x.MapPost("/orders/{site}", (string site, ErpLoadingOrder order, CenterService c) => c.Send(site, order)).Need(Permissions.Erp);
    }
}
