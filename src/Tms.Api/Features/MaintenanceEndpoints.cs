using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record MaintenanceOverview(List<WeaknessSignal> Signals, int OpenOrders, int OutOfService, int OverdueInspections, int DueSoon, int LowParts);
public record StepRequest(int Version, string? Note = null);
public record HoursRequest(int Version, decimal Hours, string? Note);
public record PartUseRequest(int Version, int PartId, decimal Quantity);
public record PartChangeRequest(int Version, decimal Change, string? Note);
public record PlanOrderRequest(string? AssignedTo);
public record FaultTextRequest(string? Text);
public record MeasureRequest(int Version, int Index, bool Done);
public record GasRequest(int Version, string? Instrument, List<GasInput>? Values);
public record IsolationRequest(int Version, int Index, string? LockNumber);
public record ExtendRequest(int Version, DateTime UntilUtc, string? Note, string? ConflictNote);

/// <summary>Rute za održavanje opreme i dozvole za rad.</summary>
public static class MaintenanceEndpoints
{
    public static void MapMaintenanceEndpoints(this RouteGroupBuilder api)
    {
        const string manage = MaintenanceFeature.Manage, report = MaintenanceFeature.Report, request = MaintenanceFeature.PermitRequest, approve = MaintenanceFeature.PermitApprove;
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static List<string> All(List<string> list, HttpContext ctx) => list.Select(x => Tr(x, ctx)).ToList();
        static WeaknessSignal Signal(WeaknessSignal s, HttpContext ctx) => s with { Title = Tr(s.Title, ctx), Evidence = All(s.Evidence, ctx), Advice = Tr(s.Advice, ctx) };
        static WorkOrderResult Result(WorkOrderResult r, HttpContext ctx) => r with { Warnings = All(r.Warnings, ctx) };
        static FaultReading Reading(FaultReading r, HttpContext ctx) => r with { Findings = All(r.Findings, ctx), NoModel = r.NoModel is null ? null : Tr(r.NoModel, ctx) };
        static PermitView Permit(PermitView v, HttpContext ctx) => v with { GasProblem = v.GasProblem is null ? null : Tr(v.GasProblem, ctx), Conflicts = All(v.Conflicts, ctx), Running = All(v.Running, ctx) };
        static async Task<byte[]> Body(HttpRequest request, CancellationToken ct)
        {
            if (request.ContentLength > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413);
            using var data = new MemoryStream(); var buffer = new byte[81920]; int n;
            while ((n = await request.Body.ReadAsync(buffer, ct)) > 0) { data.Write(buffer, 0, n); if (data.Length > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413); }
            return data.ToArray();
        }

        // ---------- Održavanje ----------
        var m = api.MapGroup("/maintenance");
        m.MapGet("/overview", (MaintenanceService s, WeaknessService w, HttpContext ctx) =>
        {
            var plans = s.Plans(); var open = s.OpenOrders();
            return new MaintenanceOverview(w.Signals().Select(x => Signal(x, ctx)).ToList(), open.Count, open.Where(o => o.OutOfService).Select(o => o.AssetId).Distinct().Count(), plans.Count(p => p.Due.State == Domain.Rules.PlanState.Overdue), plans.Count(p => p.Due.State == Domain.Rules.PlanState.DueSoon), s.Parts().Count(p => p.Low));
        });
        m.MapPost("/signals/accept", (AcceptSignal r, WeaknessService w, HttpContext ctx) => Result(w.Accept(r with { Title = string.IsNullOrWhiteSpace(r.Title) ? Tr(w.Signals().FirstOrDefault(s => s.Key == r.Key)?.Title ?? "", ctx) : r.Title }), ctx)).Need(manage);
        m.MapPost("/signals/dismiss", (DismissSignal r, WeaknessService w) => { w.Dismiss(r); return Results.NoContent(); }).Need(manage);

        m.MapGet("/assets", (MaintenanceService s) => s.Assets());
        m.MapPost("/assets", (MaintenanceAsset a, MaintenanceService s) => { a.Id = 0; return s.Save(a); }).Need(manage);
        m.MapPut("/assets/{id:int}", (int id, MaintenanceAsset a, MaintenanceService s) => { Concurrency.Require(a.Version); a.Id = id; return s.Save(a); }).Need(manage);
        m.MapDelete("/assets/{id:int}", (int id, MaintenanceService s) => { s.DeleteAsset(id); return Results.NoContent(); }).Need(manage);
        m.MapPost("/assets/from-master", (MaintenanceService s) => new { added = s.AddFromMaster() }).Need(manage);

        m.MapGet("/plans", (MaintenanceService s) => s.Plans());
        m.MapPost("/plans", (MaintenancePlan p, MaintenanceService s) => { p.Id = 0; return s.Save(p); }).Need(manage);
        m.MapPut("/plans/{id:int}", (int id, MaintenancePlan p, MaintenanceService s) => { Concurrency.Require(p.Version); p.Id = id; return s.Save(p); }).Need(manage);
        m.MapDelete("/plans/{id:int}", (int id, MaintenanceService s) => { s.DeletePlan(id); return Results.NoContent(); }).Need(manage);
        m.MapPost("/plans/{id:int}/order", (int id, PlanOrderRequest r, MaintenanceService s, HttpContext ctx) => Result(s.OpenFromPlan(id, r.AssignedTo), ctx)).Need(manage);

        m.MapGet("/orders", (bool? open, int? assetId, MaintenanceService s, HttpContext ctx) => { var list = s.Orders(open ?? true, assetId); return list.Select(v => new { v.Order, v.AssetName, v.Cost, v.Late, v.Places, Hours = v.Order.Hours, Evidence = All(v.Order.Evidence, ctx) }).ToList(); });
        m.MapPost("/orders", (WorkOrderInput r, MaintenanceService s, HttpContext ctx) => Result(s.Open(r with { SignalKey = null }), ctx)).Need(manage, report);
        m.MapPut("/orders/{id:int}", (int id, WorkOrderEdit r, MaintenanceService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Result(s.Edit(id, r), ctx); }).Need(manage);
        m.MapPost("/orders/{id:int}/start", (int id, StepRequest r, MaintenanceService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Result(s.Start(id, r.Version), ctx); }).Need(manage);
        m.MapPost("/orders/{id:int}/wait", (int id, StepRequest r, MaintenanceService s) => { Concurrency.Require(r.Version); return s.Wait(id, r.Version, r.Note); }).Need(manage);
        m.MapPost("/orders/{id:int}/hours", (int id, HoursRequest r, MaintenanceService s) => { Concurrency.Require(r.Version); return s.AddHours(id, r.Version, r.Hours, r.Note); }).Need(manage);
        m.MapPost("/orders/{id:int}/parts", (int id, PartUseRequest r, MaintenanceService s) => { Concurrency.Require(r.Version); return s.UsePart(id, r.Version, r.PartId, r.Quantity); }).Need(manage);
        m.MapPost("/orders/{id:int}/close", (int id, StepRequest r, MaintenanceService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.CloseAsync(id, r.Version, r.Note, ct); }).Need(manage);
        m.MapPost("/orders/{id:int}/cancel", (int id, StepRequest r, MaintenanceService s, CancellationToken ct) => { Concurrency.Require(r.Version); return s.CancelAsync(id, r.Version, r.Note, ct); }).Need(manage);

        m.MapGet("/choices", (FaultReader f) => f.Choices());
        m.MapPost("/fault-text", (FaultTextRequest r, FaultReader f, HttpContext ctx) => Reading(f.Read(r.Text), ctx)).Need(manage, report);
        // 204 dok model još čita; strana za to vreme pokazuje ono što je pročitano po pravilima.
        m.MapGet("/fault-text/{job}", (string job, FaultReader f, HttpContext ctx) => f.Result(job) is { } r ? Results.Ok(Reading(r, ctx)) : Results.NoContent()).Produces<FaultReading>().Need(manage, report);

        m.MapGet("/parts", (MaintenanceService s) => s.Parts());
        m.MapPost("/parts", (SparePart p, MaintenanceService s) => { p.Id = 0; return s.Save(p); }).Need(manage);
        m.MapPut("/parts/{id:int}", (int id, SparePart p, MaintenanceService s) => { Concurrency.Require(p.Version); p.Id = id; return s.Save(p); }).Need(manage);
        m.MapPost("/parts/{id:int}/stock", (int id, PartChangeRequest r, MaintenanceService s) => { Concurrency.Require(r.Version); return s.Adjust(id, r.Version, r.Change, r.Note); }).Need(manage);
        m.MapDelete("/parts/{id:int}", (int id, MaintenanceService s) => { s.DeletePart(id); return Results.NoContent(); }).Need(manage);

        m.MapGet("/settings", (MaintenanceService s) => s.Settings());
        m.MapPut("/settings", (MaintenanceSettings r, MaintenanceService s) => { if (s.Settings().Id != 0) Concurrency.Require(r.Version); return s.Save(r); }).Need(manage);
        m.MapGet("/report", (DateOnly from, DateOnly to, MaintenanceService s) => s.Report(from, to));

        // Dokumenti i fotografije: ista služba kao za ostale fajlove, a pravo je ono za održavanje.
        m.MapPost("/files", async (string entityType, int entityId, string fileName, HttpRequest r, AttachmentService a, CancellationToken ct) =>
        {
            if (entityType is not (nameof(MaintenanceAsset) or nameof(WorkOrder))) throw new TmsException("Uz ovu vrstu zapisa se ne prilažu fajlovi."); return a.Add(entityType, entityId, AttachmentKind.Other, false, fileName, await Body(r, ct));
        }).Accepts<byte[]>("application/octet-stream").Need(manage, report);
        m.MapDelete("/files/{id:int}", (int id, AttachmentService a, ITmsStore store) =>
        {
            if (store.Get<Attachment>(id).EntityType is not (nameof(MaintenanceAsset) or nameof(WorkOrder))) throw TmsException.NotFound("Fajl"); a.Delete(id); return Results.NoContent();
        }).Need(manage);

        // ---------- Dozvole za rad ----------
        var p = api.MapGroup("/work-permits");
        p.MapGet("/", (bool? open, PermitService s, HttpContext ctx) => s.List(open ?? true).Select(v => Permit(v, ctx)).ToList());
        p.MapGet("/types", (PermitService s) => s.Types());
        p.MapPost("/types", (WorkPermitType t, PermitService s) => { t.Id = 0; return s.Save(t); }).Need(approve);
        p.MapPut("/types/{id:int}", (int id, WorkPermitType t, PermitService s) => { Concurrency.Require(t.Version); t.Id = id; return s.Save(t); }).Need(approve);
        p.MapDelete("/types/{id:int}", (int id, PermitService s) => { s.DeleteType(id); return Results.NoContent(); }).Need(approve);
        p.MapPost("/types/examples", (PermitService s) => new { added = s.AddExamples() }).Need(approve);
        p.MapGet("/{id:int}/pdf", (int id, PermitService s, IOptions<PrintingOptions> printing) => { var (title, html) = s.Print(id); return Results.File(new PdfRenderer(printing.Value).Render(title, html), "application/pdf", title + ".pdf"); });

        PermitView Back(WorkPermit x, PermitService s, HttpContext ctx) => Permit(s.View(x), ctx);
        p.MapPost("/", (PermitInput r, PermitService s, HttpContext ctx) => Back(s.Request(r), s, ctx)).Need(request);
        p.MapPut("/{id:int}", (int id, PermitInput r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Edit(id, r), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/approve", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Approve(id, r.Version, r.Note), s, ctx); }).Need(approve);
        p.MapPost("/{id:int}/reject", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Reject(id, r.Version, r.Note), s, ctx); }).Need(approve);
        p.MapPost("/{id:int}/extend", (int id, ExtendRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Extend(id, r.Version, r.UntilUtc, r.Note, r.ConflictNote), s, ctx); }).Need(approve);
        p.MapPost("/{id:int}/measure", (int id, MeasureRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Measure(id, r.Version, r.Index, r.Done), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/gas", (int id, GasRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Gas(id, r.Version, r.Instrument, r.Values), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/isolate", (int id, IsolationRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Isolate(id, r.Version, r.Index, r.LockNumber), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/restore", (int id, IsolationRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Restore(id, r.Version, r.Index), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/close-area", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.CloseArea(id, r.Version), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/start", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Start(id, r.Version), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/suspend", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Suspend(id, r.Version, r.Note), s, ctx); }).Need(request, approve);
        p.MapPost("/{id:int}/resume", (int id, StepRequest r, PermitService s, HttpContext ctx) => { Concurrency.Require(r.Version); return Back(s.Resume(id, r.Version), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/close", async (int id, StepRequest r, PermitService s, HttpContext ctx, CancellationToken ct) => { Concurrency.Require(r.Version); return Back(await s.CloseAsync(id, r.Version, r.Note, ct), s, ctx); }).Need(request);
        p.MapPost("/{id:int}/cancel", async (int id, StepRequest r, PermitService s, HttpContext ctx, CancellationToken ct) => { Concurrency.Require(r.Version); return Back(await s.CancelAsync(id, r.Version, r.Note, ct), s, ctx); }).Need(request);
    }
}
