using System.Text;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Api;

/// <summary>Rute za funkciju: elektronske otpremnice i akcizne poruke.</summary>
public static class DeliveryNotesEndpoints
{
    public static void MapDeliveryNotesEndpoints(this RouteGroupBuilder api)
    {
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static string? Opt(string? text, HttpContext ctx) => text is null ? null : Tr(text, ctx);
        static List<DeliveryGap> Gaps(List<DeliveryGap> gaps, HttpContext ctx) => gaps.Select(g => g with { Text = Tr(g.Text, ctx) }).ToList();
        static DeliveryNoteView View(DeliveryNoteService s, int id, HttpContext ctx)
        {
            var v = s.View(id); var copy = Audit.Copy(v.Note); foreach (var h in copy.History) h.Text = Tr(h.Text, ctx);
            return v with { Note = copy, Gaps = Gaps(v.Gaps, ctx), Deadline = v.Deadline is { } d ? d with { Text = Tr(d.Text, ctx) } : null, Explanation = v.Explanation is { } e ? new(Tr(e.Why, ctx), Tr(e.Advice, ctx)) : null, Waiting = Opt(v.Waiting, ctx), Remarks = v.Remarks.Select(r => Tr(r, ctx)).ToList() };
        }
        static IResult Xml(string text, string name) => Results.File(Encoding.UTF8.GetBytes(text), "application/xml", name);
        var x = api.MapGroup("/delivery-notes"); var need = Permissions.ComplianceManage;

        x.MapGet("", (TransactionDirection? direction, bool? open, DeliveryNoteService s, HttpContext ctx) => s.List(direction, open ?? false).Select(r => r with { Due = Opt(r.Due, ctx) }).ToList());
        x.MapGet("/state", (DeliveryNoteService s, HttpContext ctx) => { var v = s.State(); return v with { Problem = Opt(v.Problem, ctx), ReadError = Opt(v.ReadError, ctx) }; });
        x.MapPut("/settings", (DeliveryNoteSettings input, DeliveryNoteService s) => s.Save(input)).Need(need);
        x.MapGet("/parties", (DeliveryNoteService s) => s.Parties());
        x.MapPut("/parties", (DeliveryParty input, DeliveryNoteService s) => s.Save(input)).Need(need);
        x.MapGet("/hazards", (DeliveryNoteService s) => s.Hazards());
        x.MapPut("/hazards", (DeliveryHazard input, DeliveryNoteService s) => s.Save(input)).Need(need);
        x.MapGet("/{id:int}", (int id, DeliveryNoteService s, HttpContext ctx) => View(s, id, ctx));
        x.MapGet("/{id:int}/xml", (int id, DeliveryNoteService s) => Xml(s.Preview(id), $"otpremnica-{id}.xml"));
        x.MapPost("/from-shipment/{shipmentId:int}", (int shipmentId, DeliveryNoteService s) => s.Create(shipmentId).Select(n => n.Id).ToList()).Need(need);
        x.MapPost("/incoming", (DeliveryNote input, DeliveryNoteService s, HttpContext ctx) => View(s, s.AddIncoming(input).Id, ctx)).Need(need);
        x.MapPut("/{id:int}", (int id, DeliveryNote input, DeliveryNoteService s, HttpContext ctx) => { input.Id = id; Concurrency.Require(input.Version); s.Update(input); return View(s, id, ctx); }).Need(need);
        void Act(string path, Action<DeliveryNoteService, int, DeliveryAct> act) => x.MapPost("/{id:int}/" + path, (int id, DeliveryAct input, DeliveryNoteService s, HttpContext ctx) => { act(s, id, input); return View(s, id, ctx); }).Need(need);
        Act("send", (s, id, a) => s.Send(id, a)); Act("cancel", (s, id, a) => s.Cancel(id, a)); Act("start", (s, id, a) => s.Start(id, a)); Act("accept", (s, id, a) => s.Answer(id, true, a)); Act("refuse", (s, id, a) => s.Answer(id, false, a)); Act("confirm", (s, id, a) => s.Confirm(id, a)); Act("receipt", (s, id, a) => s.Receipt(id, a));
        x.MapPost("/{id:int}/paper", (int id, DeliveryPaper input, DeliveryNoteService s, HttpContext ctx) => { s.Paper(id, input); return View(s, id, ctx); }).Need(need);
        x.MapPost("/{id:int}/trial/{step}", (int id, string step, DeliveryNoteService s) => { s.Trial(id, step); return Results.NoContent(); }).Need(need);

        var e = api.MapGroup("/emcs"); EmcsView Emcs(EmcsView v, HttpContext ctx) => v with { Gaps = Gaps(v.Gaps, ctx) };
        e.MapGet("", (EmcsService s) => s.Sources());
        e.MapGet("/{id:int}", (int id, EmcsService s, HttpContext ctx) => Emcs(s.View(id), ctx));
        e.MapPost("/from-document/{documentId:int}", (int documentId, EmcsService s, HttpContext ctx) => Emcs(s.Prepare(documentId), ctx)).Need(need);
        e.MapPut("/{id:int}", (int id, EmcsDraft input, EmcsService s, HttpContext ctx) => { input.Id = id; Concurrency.Require(input.Version); return Emcs(s.Update(input), ctx); }).Need(need);
        e.MapGet("/{id:int}/xml", (int id, EmcsService s) => Xml(s.Xml(id), $"emcs-{id}.xml"));
        e.MapPost("/{id:int}/send", async (int id, EmcsService s, CancellationToken ct) => { await s.SendAsync(id, ct); return Results.NoContent(); }).Need(need);
    }
}
