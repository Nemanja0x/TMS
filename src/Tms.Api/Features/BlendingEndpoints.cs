using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

/// <summary>Rute za funkciju: mešanje i druge vrste robe. Nijedna ne šalje komandu opremi; pumpe i mešalicu vodi automatika.</summary>
public static class BlendingEndpoints
{
    /// <summary>Polja u kojima servis vraća svoj tekst; ona se prevode na jezik koji traži ekran.</summary>
    private static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase) { "text", "advice", "note", "reason", "summary", "problem", "warnings", "conflicts", "notes", "source" };

    private static void Translate(JsonNode? node, string? name, string language)
    {
        switch (node)
        {
            case JsonObject o: foreach (var p in o.ToList()) if (p.Value is JsonValue v && Texts.Contains(p.Key) && v.TryGetValue<string>(out var s)) o[p.Key] = MessageCatalog.Translate(s, language); else Translate(p.Value, p.Key, language); break;
            case JsonArray a: for (var i = 0; i < a.Count; i++) if (a[i] is JsonValue v && name is not null && Texts.Contains(name) && v.TryGetValue<string>(out var s)) a[i] = MessageCatalog.Translate(s, language); else Translate(a[i], null, language); break;
        }
    }

    public static void MapBlendingEndpoints(this RouteGroupBuilder api)
    {
        const string manage = BlendingFeature.Manage, approve = BlendingFeature.Approve;
        var x = api.MapGroup("/blending").AddEndpointFilter(async (call, next) =>
        {
            var result = await next(call); if (result is null or IResult) return result;
            var json = call.HttpContext.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
            var node = System.Text.Json.JsonSerializer.SerializeToNode(result, result.GetType(), json); Translate(node, null, call.HttpContext.Request.Headers.AcceptLanguage.ToString());
            return Results.Json(node, json);
        });
        x.MapGet("/settings", (BlendKit k) => k.Settings());
        x.MapPut("/settings", (BlendSettings r, BlendKit k, ApprovalService approvals) => { if (k.Settings().Id > 0) Concurrency.Require(r.Version); return approvals.Run("blend.settings", r, () => k.Save(r)); }).Need(approve);

        // Nalozi
        var o = x.MapGroup("/orders");
        o.MapGet("", (BlendOrderService s) => s.List());
        o.MapGet("/{id:int}", (int id, BlendOrderService s, CancellationToken ct) => s.ViewAsync(id, ct));
        o.MapPost("", (BlendInput r, BlendOrderService s) => s.Save(0, r)).Need(manage);
        o.MapPost("/preview", (BlendInput r, BlendOrderService s, CancellationToken ct) => s.PreviewAsync(r, ct)).Need(manage);
        o.MapPut("/{id:int}", (int id, BlendInput r, BlendOrderService s) => { Concurrency.Require(r.Version); return s.Save(id, r); }).Need(manage);
        o.MapPost("/{id:int}/approve", (int id, BlendStep r, BlendOrderService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.ApproveAsync(id, r, ct); }).Need(approve);
        o.MapPost("/{id:int}/reopen", (int id, BlendStep r, BlendOrderService s) => { Concurrency.Require(r.Version); return s.Reopen(id, r); }).Need(manage);
        o.MapPost("/{id:int}/start", (int id, BlendStep r, BlendOrderService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.StartAsync(id, r, ct); }).Need(manage);
        o.MapPost("/{id:int}/pumped", (int id, BlendStep r, BlendOrderService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.PumpedAsync(id, r, ct); }).Need(manage);
        o.MapPost("/{id:int}/undo-line", (int id, BlendStep r, BlendOrderService s) => { Concurrency.Require(r.Version); return s.UndoLine(id, r); }).Need(approve);
        o.MapPost("/{id:int}/finish-pumping", (int id, BlendStep r, BlendOrderService s) => { Concurrency.Require(r.Version); return s.FinishPumping(id, r); }).Need(manage);
        o.MapPost("/{id:int}/finish-mixing", (int id, BlendStep r, BlendOrderService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.FinishMixingAsync(id, r, ct); }).Need(manage);
        o.MapPost("/{id:int}/cancel", (int id, BlendStep r, BlendOrderService s) => { Concurrency.Require(r.Version); return s.Cancel(id, r); }).Need(approve);

        // Račun i predlozi: samo čitaju, a nacrt se pravi kroz iste provere kao i ručni
        x.MapPost("/optimize", (OptimizeInput r, BlendAdvisor a) => a.Optimize(r)).Need(manage);
        x.MapGet("/ideas", (BlendAdvisor a) => a.Ideas());
        x.MapGet("/rules", (BlendQualityService s) => s.Rules());
        Crud<BlendPropertyRule>(x.MapGroup("/rules"), (sp, e) => sp.GetRequiredService<BlendQualityService>().Save(e), approve, "blend.rule");
        x.MapGet("/formulas", (BlendQualityService s) => s.Formulas());
        Crud<BlendFormula>(x.MapGroup("/formulas"), (sp, e) => sp.GetRequiredService<BlendQualityService>().Save(e), approve, "blend.formula");

        // Promena kvaliteta
        var c = x.MapGroup("/conversions");
        c.MapGet("", (GoodsConversionService s) => s.List());
        c.MapPost("", (ConversionInput r, GoodsConversionService s) => s.Request(r)).Need(manage);
        c.MapPost("/{id:int}/approve", (int id, BlendStep r, GoodsConversionService s) => { Concurrency.Require(r.Version); return s.Approve(id, r); }).Need(approve);
        c.MapPost("/{id:int}/reject", (int id, BlendStep r, GoodsConversionService s) => { Concurrency.Require(r.Version); return s.Reject(id, r); }).Need(approve);
        c.MapPost("/{id:int}/reverse", (int id, BlendStep r, GoodsConversionService s) => { Concurrency.Require(r.Version); return s.Reverse(id, r); }).Need(approve);

        // Spojivost, promena robe i prethodni teret
        x.MapGet("/compatibility", (GoodsCompatibilityService s) => s.Rules());
        Crud<CompatibilityRule>(x.MapGroup("/compatibility"), (sp, e) => sp.GetRequiredService<GoodsCompatibilityService>().Save(e), approve, "blend.fit");
        var h = x.MapGroup("/changeovers");
        h.MapGet("", (GoodsCompatibilityService s) => s.Changeovers());
        h.MapGet("/last-goods/{tankId:int}", (int tankId, GoodsCompatibilityService s) => s.LastGoods(tankId));
        h.MapPost("", (ChangeoverInput r, GoodsCompatibilityService s, CancellationToken ct) => s.StartAsync(r, ct)).Need(approve);
        h.MapPost("/{id:int}/step", (int id, StepInput r, GoodsCompatibilityService s) => { Concurrency.Require(r.Version); return s.Step(id, r); }).Need(manage);
        h.MapPost("/{id:int}/finish", (int id, ChangeoverFinish r, GoodsCompatibilityService s) => { Concurrency.Require(r.Version); return s.Finish(id, r); }).Need(approve);
        h.MapPost("/{id:int}/cancel", (int id, BlendStep r, GoodsCompatibilityService s) => { Concurrency.Require(r.Version); return s.Cancel(id, r); }).Need(approve);
        x.MapGet("/cargo", (GoodsCompatibilityService s) => s.Declarations());
        x.MapPost("/cargo", (CargoDeclaration r, GoodsCompatibilityService s) => s.Declare(r)).Need(manage);
        x.MapGet("/cargo/check", (string shipment, GoodsCompatibilityService s) => s.Shipment(shipment));

        // Osobine i stanje
        x.MapGet("/profiles", (GoodsConditionService s) => s.Profiles());
        Crud<GoodsProfile>(x.MapGroup("/profiles"), (sp, e) => sp.GetRequiredService<GoodsConditionService>().Save(e), approve, "blend.goods");
        x.MapGet("/conditions", (GoodsConditionService s) => s.Overview());
        x.MapPost("/conditions", (TankConditionReading r, GoodsConditionService s) => s.Record(r)).Need(manage);

        // Mešanje na liniji
        x.MapGet("/line/recipes", (LineBlendService s) => s.Recipes());
        x.MapGet("/line/loadings", (DateOnly from, DateOnly to, LineBlendService s, TerminalService t) => s.Loadings(t.ToUtc(from.ToDateTime(TimeOnly.MinValue)), t.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue))));
        x.MapPost("/line/loadings/{id:int}", (int id, LineReadingInput r, LineBlendService s) => s.Record(id, r)).Need(manage);

        // Isparenja
        x.MapGet("/vapour/factors", (VapourService s) => s.Factors());
        Crud<VapourFactor>(x.MapGroup("/vapour/factors"), (sp, e) => sp.GetRequiredService<VapourService>().Save(e), approve);
        x.MapGet("/vapour/runs", (VapourService s) => s.Runs());
        Crud<VapourRun>(x.MapGroup("/vapour/runs"), (sp, e) => sp.GetRequiredService<VapourService>().Save(e), manage);
        x.MapGet("/vapour/report", (DateOnly from, DateOnly to, VapourService s) => s.Report(from, to));
    }

    /// <param name="held">Vrsta izmene koja može da čeka odobrenje drugog lica; bez nje se izmena čuva odmah.</param>
    private static void Crud<T>(RouteGroupBuilder g, Func<IServiceProvider, T, T> save, string permission, string? held = null) where T : Entity
    {
        T Put(HttpContext ctx, T e) => held is null ? save(ctx.RequestServices, e) : ctx.RequestServices.GetRequiredService<ApprovalService>().Run(held, e, () => save(ctx.RequestServices, e));
        g.MapPost("", (T e, HttpContext ctx) => { e.Id = 0; return Put(ctx, e); }).Need(permission);
        g.MapPut("/{id:int}", (int id, T e, HttpContext ctx) => { e.Id = id; Concurrency.Require(e.Version); return Put(ctx, e); }).Need(permission);
        g.MapDelete("/{id:int}", (int id, BlendKit k, ApprovalService approvals) => { if (held is null) k.Delete<T>(id); else approvals.Run(held + ".delete", new IdInput(id), () => k.Delete<T>(id)); return Results.NoContent(); }).Need(permission);
    }
}
