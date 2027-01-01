using Tms.Application;
using Tms.Domain;

namespace Tms.Api;

public record RailPlaceRequest(int SegmentNumber, int? Track, int? Place);
public record VesselCallRow(VesselCall Call, string Vessel, string? Berth, int Blocking, int Warnings, Domain.Rules.LaytimeResult? Laytime);
public record StoppageEnd(DateTime? AtUtc);

/// <summary>Rute za pristan, cevovod i raspored vagona.</summary>
public static class BulkEndpoints
{
    public static void MapBulkEndpoints(this RouteGroupBuilder api)
    {
        static void MayOverride(string? reason, IOperatorContext op) { if (!string.IsNullOrWhiteSpace(reason) && !op.Has(Permissions.Override)) throw new TmsException("Premošćenje blokade zahteva posebno pravo (vođa smene).", 403); }

        static List<BulkFinding> Tr(List<BulkFinding> f, HttpContext ctx) => f.Select(x => x with { Text = Application.Localization.MessageCatalog.Translate(x.Text, ctx.Request.Headers.AcceptLanguage.ToString()) }).ToList();

        // ---------- Raspored vagona ----------
        api.MapGet("/rail/board", (RailService r) => r.Board());
        api.MapPost("/rail/{id:int}/place", (int id, RailPlaceRequest r, RailService rail) => rail.Place(id, r.SegmentNumber, r.Track, r.Place)).Need(Permissions.ReceiptsOperate, Permissions.LoadingOperate);
        api.MapPost("/rail/{id:int}/arrange", (int id, RailService rail) => rail.Arrange(id)).Need(Permissions.ReceiptsOperate, Permissions.LoadingOperate);
        api.MapPost("/erp/rail-orders", (ErpRailOrder dto, ErpInboundService svc, CancellationToken ct) => svc.ImportRailAsync(dto, ct)).Need(Permissions.Erp);

        // ---------- Pristan: matični podaci ----------
        var m = api.MapGroup("/marine");
        m.MapGet("/vessels", (ITmsStore s) => s.Set<Vessel>().OrderBy(v => v.Name).ToList());
        m.MapPost("/vessels", (Vessel v, MarineService x) => { v.Id = 0; return x.Save(v); }).Need(Permissions.BulkOperate);
        m.MapPut("/vessels/{id:int}", (int id, Vessel v, MarineService x) => { v.Id = id; Concurrency.Require(v.Version); return x.Save(v); }).Need(Permissions.BulkOperate);
        m.MapDelete("/vessels/{id:int}", (int id, MarineService x) => { x.DeleteVessel(id); return Results.NoContent(); }).Need(Permissions.BulkOperate);
        m.MapGet("/berths", (ITmsStore s) => s.Set<Berth>().OrderBy(v => v.Id).ToList());
        m.MapPost("/berths", (Berth v, MarineService x) => { v.Id = 0; return x.Save(v); }).Need(Permissions.MasterEdit);
        m.MapPut("/berths/{id:int}", (int id, Berth v, MarineService x) => { v.Id = id; Concurrency.Require(v.Version); return x.Save(v); }).Need(Permissions.MasterEdit);
        m.MapDelete("/berths/{id:int}", (int id, MarineService x) => { x.DeleteBerth(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        api.MapGet("/checklists", (ITmsStore s) => s.Set<ChecklistTemplate>().OrderBy(v => v.Id).ToList());
        api.MapPost("/checklists", (ChecklistTemplate v, MarineService x) => { v.Id = 0; return x.Save(v); }).Need(Permissions.MasterEdit);
        api.MapPut("/checklists/{id:int}", (int id, ChecklistTemplate v, MarineService x) => { v.Id = id; Concurrency.Require(v.Version); return x.Save(v); }).Need(Permissions.MasterEdit);
        api.MapDelete("/checklists/{id:int}", (int id, MarineService x) => { x.DeleteTemplate(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);

        // ---------- Pristajanja ----------
        m.MapGet("/calls", (bool? all, ITmsStore s, MarineService x, Application.Directory d, TimeProvider clock) => s.Set<VesselCall>().Where(c => all == true || c.Status != VesselCallStatus.Departed && c.Status != VesselCallStatus.Cancelled)
            .OrderByDescending(c => c.EtaUtc).Take(200).ToList().Select(c => { var f = x.Findings(c); return new VesselCallRow(c, d.Name<Vessel>(c.VesselId), c.BerthId is null ? null : d.Name<Berth>(c.BerthId), f.Count(y => y.Blocking), f.Count(y => !y.Blocking), Domain.Rules.Laytime.Compute(c, clock.GetUtcNow().UtcDateTime)); }).ToList());
        m.MapGet("/calls/{id:int}", async (int id, MarineService x, HttpContext ctx, CancellationToken ct) => { var v = await x.ViewAsync(id, ct); return v with { Findings = Tr(v.Findings, ctx) }; });
        m.MapPost("/calls", (VesselCall c, MarineService x) => { c.Id = 0; return x.Save(c); }).Need(Permissions.BulkOperate);
        m.MapPut("/calls/{id:int}", (int id, VesselCall c, MarineService x) => { c.Id = id; Concurrency.Require(c.Version); return x.Save(c); }).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/step", (int id, VesselStepInput r, MarineService x, IOperatorContext op) => { if (r.Step != VesselStep.Cancel) MayOverride(r.OverrideReason, op); return x.Step(id, r); }).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/checks/{no:int}", (int id, int no, CheckAnswerInput r, MarineService x) => x.Answer(id, no, r)).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/stoppages", (int id, Stoppage r, MarineService x) => x.AddStoppage(id, r)).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/stoppages/{index:int}/end", (int id, int index, StoppageEnd r, MarineService x) => x.EndStoppage(id, index, r.AtUtc)).Need(Permissions.BulkOperate);
        m.MapDelete("/calls/{id:int}/stoppages/{index:int}", (int id, int index, MarineService x) => x.RemoveStoppage(id, index)).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/cargo/{line:int}/start", (int id, int line, BulkStart r, MarineService x, IOperatorContext op, CancellationToken ct) => { MayOverride(r.OverrideReason, op); return x.StartCargoAsync(id, line, r, ct); }).Need(Permissions.BulkOperate);
        m.MapPut("/calls/{id:int}/cargo/{line:int}/figures", (int id, int line, CargoFigures r, MarineService x) => x.Figures(id, line, r)).Need(Permissions.BulkOperate);
        m.MapPost("/calls/{id:int}/cargo/{line:int}/close", (int id, int line, MarineService x) => x.CloseLine(id, line)).Need(Permissions.BulkOperate);

        // ---------- Pretovar (brod i cevovod) ----------
        api.MapPost("/bulk/{id:int}/stop", (int id, BulkStop r, BulkService x, CancellationToken ct) => x.StopAsync(id, r, ct)).Need(Permissions.BulkOperate);
        api.MapPost("/bulk/{id:int}/cancel", (int id, BulkService x) => x.Cancel(id)).Need(Permissions.BulkOperate);
        api.MapPost("/bulk/{id:int}/reverse", (int id, ReasonRequest r, BulkService x, CancellationToken ct) => x.ReverseAsync(id, r.Reason, ct)).Need(Permissions.StockManage);

        // ---------- Cevovod ----------
        var p = api.MapGroup("/pipelines");
        p.MapGet("", (ITmsStore s) => s.Set<Pipeline>().OrderBy(v => v.Id).ToList());
        p.MapPost("", (Pipeline v, PipelineService x) => { v.Id = 0; return x.Save(v); }).Need(Permissions.MasterEdit);
        p.MapPut("/{id:int}", (int id, Pipeline v, PipelineService x) => { v.Id = id; Concurrency.Require(v.Version); return x.Save(v); }).Need(Permissions.MasterEdit);
        p.MapDelete("/{id:int}", (int id, PipelineService x) => { x.DeletePipeline(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        p.MapGet("/{id:int}/schedule", async (int id, bool? all, PipelineService x, HttpContext ctx, CancellationToken ct) => (await x.ScheduleAsync(id, all == true, ct)).Select(v => v with { Findings = Tr(v.Findings, ctx) }).ToList());
        var b = api.MapGroup("/batches");
        b.MapPost("", (PipelineBatch v, PipelineService x) => { v.Id = 0; return x.Save(v); }).Need(Permissions.BulkOperate);
        b.MapPut("/{id:int}", (int id, PipelineBatch v, PipelineService x) => { v.Id = id; Concurrency.Require(v.Version); return x.Save(v); }).Need(Permissions.BulkOperate);
        b.MapPost("/{id:int}/move", (int id, bool earlier, PipelineService x) => { x.Move(id, earlier); return Results.NoContent(); }).Need(Permissions.BulkOperate);
        b.MapPost("/{id:int}/start", (int id, BulkStart r, PipelineService x, IOperatorContext op, CancellationToken ct) => { MayOverride(r.OverrideReason, op); return x.StartAsync(id, r, ct); }).Need(Permissions.BulkOperate);
        b.MapPost("/{id:int}/complete", (int id, BatchComplete r, PipelineService x) => x.Complete(id, r)).Need(Permissions.BulkOperate);
        b.MapPost("/{id:int}/cancel", (int id, ReasonRequest r, PipelineService x) => x.Cancel(id, r.Reason)).Need(Permissions.BulkOperate);
        api.MapGet("/bulk/documents", (ITmsStore s) => s.Set<Document>().Where(d => d.Type == DocumentType.VesselReport || d.Type == DocumentType.BatchReport).OrderByDescending(d => d.Id).Take(200).Select(d => new { d.Id, d.Title, d.Type, d.CreatedUtc }).ToList());
    }
}
