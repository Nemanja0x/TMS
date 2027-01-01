using System.Text.Json;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record AiTable(string Title, string? Route, List<string> Head, List<List<string>> Rows, string? Note);
public record AiTaskView(int Id, AiKind Kind, AiTaskStatus Status, string Text, int? ParentId, int? SubjectId, int? CompanyId, string? FileName, DateTime? FromUtc, DateTime? ToUtc, DateTime CreatedUtc, DateTime? FinishedUtc, string? Answer, string? Error, bool ByRules, string? Model, List<string> Warnings, List<AiTable> Sources);
public record AiProposalView(int Id, int? TaskId, AiProposalKind Kind, AiProposalStatus Status, string Title, string Reason, JsonElement Payload, List<string> Findings, bool ByRules, bool Edited, bool HasFile, bool MayAccept, DateTime CreatedUtc, string? DecidedBy, DateTime? DecidedUtc, string? Note, string? ResultType, int? ResultId);
public record AcceptRequest(JsonElement? Payload);
public record QueueProposal(AiProposalView? Proposal, List<QueueStep> Steps);

/// <summary>Rute AI pomoćnika. Pitanje se samo upisuje; odgovor sprema pozadinski posao, a strana ga čeka upitom o zadatku.</summary>
public static class AssistantEndpoints
{
    public static void MapAssistantEndpoints(this RouteGroupBuilder api)
    {
        static string Lang(HttpContext ctx) => ctx.Request.Headers.AcceptLanguage.ToString().TrimStart().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "sr";
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static string Lines(string text, HttpContext ctx) => string.Join('\n', text.Split('\n').Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? "- " + Tr(l[2..], ctx) : Tr(l, ctx)));
        static AiTable Table(AiSource s, HttpContext ctx)
        {
            using var d = JsonDocument.Parse(s.Table); var r = d.RootElement;
            return new(Tr(s.Title, ctx), s.Route, r.GetProperty("head").EnumerateArray().Select(h => Tr(h.GetString()!, ctx)).ToList(), r.GetProperty("rows").EnumerateArray().Select(x => x.EnumerateArray().Select(c => Tr(c.GetString()!, ctx)).ToList()).ToList(), r.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? Tr(n.GetString()!, ctx) : null);
        }
        static AiTaskView View(AiTask t, HttpContext ctx, ITmsStore s, bool full) => new(t.Id, t.Kind, t.Status, t.Text, t.ParentId, t.SubjectId, t.CompanyId, t.FileId is null ? null : s.Find<AiFile>(t.FileId.Value)?.FileName, t.FromUtc, t.ToUtc, t.CreatedUtc, t.FinishedUtc, t.Answer is null ? null : Lines(t.Answer, ctx), t.Error is null ? null : Tr(t.Error, ctx), t.ByRules, t.Model, t.Warnings.Select(w => Tr(w, ctx)).ToList(), full ? t.Sources.Select(x => Table(x, ctx)).ToList() : new());
        static AiProposalView Proposal(AiProposal p, HttpContext ctx, ITmsStore s, ProposalService x) => new(p.Id, p.TaskId, p.Kind, p.Status, Tr(p.Title, ctx), Tr(p.Reason, ctx), JsonSerializer.Deserialize<JsonElement>(p.Payload), p.Findings.Select(f => Tr(f, ctx)).ToList(), p.ByRules, p.Edited, s.Find<AiTask>(p.TaskId)?.FileId is not null, x.May(p.Kind), p.CreatedUtc, p.DecidedBy, p.DecidedUtc, p.Note, p.ResultType, p.ResultId);
        static async Task<byte[]> Body(HttpRequest request, CancellationToken ct)
        {
            if (request.ContentLength > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413);
            using var data = new MemoryStream(); var buffer = new byte[81920]; int n;
            while ((n = await request.Body.ReadAsync(buffer, ct)) > 0) { data.Write(buffer, 0, n); if (data.Length > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413); }
            return data.ToArray();
        }
        static IResult Content(AiFile f, HttpContext ctx) { ctx.Response.Headers.XContentTypeOptions = "nosniff"; return Results.File(f.Data, f.ContentType, f.FileName); }

        // Spisak onoga što traži pažnju je običan pregled: otvoren je svakom zaposlenom, sa AI modelom ili bez njega.
        api.MapGet("/attention", (AttentionService a, HttpContext ctx) => a.List().Select(i => i with { Text = Tr(i.Text, ctx), Advice = Tr(i.Advice, ctx) }).ToList());

        var x = api.MapGroup("/assistant");
        x.MapGet("/state", (AssistantService a, HttpContext ctx) => { var s = a.State(); return s with { Reason = s.Reason is null ? null : Tr(s.Reason, ctx) }; }).Need(Permissions.Assistant);
        x.MapGet("/tasks", (AiKind? kind, int? take, AssistantService a, ITmsStore s, HttpContext ctx) => a.Tasks(kind, take ?? 30).Select(t => View(t, ctx, s, false)).ToList()).Need(Permissions.Assistant);
        x.MapGet("/tasks/{id:int}", (int id, AssistantService a, ITmsStore s, HttpContext ctx) => View(a.Task(id), ctx, s, true)).Need(Permissions.Assistant);
        x.MapPost("/tasks", (AiTaskInput r, AssistantService a, ITmsStore s, HttpContext ctx) => View(a.Create(r, Lang(ctx)), ctx, s, true)).Need(Permissions.Assistant);
        x.MapPost("/files", async (AiKind kind, string fileName, int? subjectId, HttpRequest request, AssistantService a, ITmsStore s, CancellationToken ct) => View(a.Create(new AiTaskInput(kind, null, SubjectId: subjectId), Lang(request.HttpContext), fileName, await Body(request, ct)), request.HttpContext, s, true)).Accepts<byte[]>("application/octet-stream").Need(Permissions.Assistant);
        x.MapGet("/tasks/{id:int}/file", (int id, AssistantService a, HttpContext ctx) => Content(a.File(id), ctx)).Need(Permissions.Assistant);

        x.MapGet("/proposals", (AiProposalStatus? status, int? taskId, int? take, ProposalService p, ITmsStore s, HttpContext ctx) => p.List(status, taskId, take ?? 100).Select(y => Proposal(y, ctx, s, p)).ToList()).Need(Permissions.Assistant);
        x.MapPost("/proposals/{id:int}/accept", async (int id, AcceptRequest r, ProposalService p, ITmsStore s, HttpContext ctx, CancellationToken ct) => Proposal(await p.AcceptAsync(id, r.Payload, ct), ctx, s, p)).Need(Permissions.Assistant);
        x.MapPost("/proposals/{id:int}/reject", (int id, ReasonRequest r, ProposalService p, ITmsStore s, HttpContext ctx) => Proposal(p.Reject(id, r.Reason), ctx, s, p)).Need(Permissions.Assistant);
        x.MapGet("/proposals/{id:int}/file", (int id, ProposalService p, HttpContext ctx) => Content(p.File(id), ctx)).Need(Permissions.Assistant);
        x.MapGet("/accuracy", (int? days, ProposalService p) => p.Accuracy(days ?? 90)).Need(Permissions.Assistant);
        // Redosled poziva se računa po pravilima, pa ne traži ni model ni pravo na pomoćnika, samo pravo na red.
        api.MapPost("/queue/proposal", (ProposalService p, ITmsStore s, HttpContext ctx) => { var (proposal, steps) = p.ProposeQueue(); return new QueueProposal(proposal is null ? null : Proposal(proposal, ctx, s, p), steps); }).Need(Permissions.QueueManage);
        api.MapPost("/queue/proposal/{id:int}/accept", async (int id, ProposalService p, ITmsStore s, HttpContext ctx, CancellationToken ct) => { if (p.Get(id).Kind != AiProposalKind.QueueOrder) throw TmsException.NotFound("Predlog"); return Proposal(await p.AcceptAsync(id, null, ct), ctx, s, p); }).Need(Permissions.QueueManage);

        api.MapGet("/handovers", (ITmsStore s) => s.Set<ShiftHandover>().OrderByDescending(h => h.Id).Take(60).ToList());
        api.MapPost("/handovers", (HandoverInput r, AssistantService a) => a.HandOver(r)).Need(Permissions.Assistant);
        api.MapPost("/handovers/{id:int}/take", (int id, ReasonRequest r, AssistantService a) => a.TakeOver(id, r.Reason)).Need(Permissions.Assistant);
    }
}
