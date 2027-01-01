using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Domain;

namespace Tms.Api;

/// <param name="Secret">Ključ za potpis; prazno ostavlja postojeći, a nikada se ne vraća.</param>
public record RuleInput(string Name, OutboundChannel Channel, string Target, List<NotificationKind> Kinds, int? CompanyId, bool AttachDocuments, string Language, bool Active, string? Secret, int Version = 0)
{
    public NotificationRule Rule(int id) => new() { Id = id, Version = Version, Name = Name, Channel = Channel, Target = Target, Kinds = Kinds ?? new(), CompanyId = CompanyId, AttachDocuments = AttachDocuments, Language = string.IsNullOrEmpty(Language) ? "sr" : Language, Active = Active };
}
public record CardLoginRequest(string? Card, string? Pin);
public record PrintRequest(int PrinterId);

/// <summary>Rute za obaveštenja, štampu i uvoz iz tabele.</summary>
public static class OutboundEndpoints
{
    public static void MapOutboundEndpoints(this RouteGroupBuilder api)
    {
        // Adrese primalaca vidi samo ko ih podešava.
        api.MapGet("/notifications/rules", (OutboundService o) => o.Rules()).Need(Permissions.NotificationsManage);
        api.MapPost("/notifications/rules", (RuleInput r, OutboundService o) => o.Save(r.Rule(0), r.Secret)).Need(Permissions.NotificationsManage);
        api.MapPut("/notifications/rules/{id:int}", (int id, RuleInput r, OutboundService o) => { Concurrency.Require(r.Version); return o.Save(r.Rule(id), r.Secret); }).Need(Permissions.NotificationsManage);
        api.MapDelete("/notifications/rules/{id:int}", (int id, OutboundService o) => { o.Delete<NotificationRule>(id); return Results.NoContent(); }).Need(Permissions.NotificationsManage);
        api.MapPost("/notifications/rules/{id:int}/test", (int id, OutboundService o) => o.Test(id)).Need(Permissions.NotificationsManage);
        api.MapPost("/notifications/new-secret", () => new { secret = OutboundService.NewSecret() }).Need(Permissions.NotificationsManage);
        api.MapGet("/notifications/messages", (OutboundStatus? status, int? take, OutboundService o) => o.List(status, take ?? 200)).Need(Permissions.NotificationsManage);
        api.MapPost("/notifications/messages/{id:int}/retry", (int id, OutboundService o) => o.Retry(id)).Need(Permissions.NotificationsManage);
        api.MapPost("/notifications/messages/{id:int}/give-up", (int id, OutboundService o) => o.GiveUp(id)).Need(Permissions.NotificationsManage);

        api.MapGet("/printers", (OutboundService o) => o.Printers());
        api.MapPost("/printers", (PrinterDevice p, OutboundService o) => { p.Id = 0; return o.Save(p); }).Need(Permissions.NotificationsManage);
        api.MapPut("/printers/{id:int}", (int id, PrinterDevice p, OutboundService o) => { p.Id = id; Concurrency.Require(p.Version); return o.Save(p); }).Need(Permissions.NotificationsManage);
        api.MapDelete("/printers/{id:int}", (int id, OutboundService o) => { o.Delete<PrinterDevice>(id); return Results.NoContent(); }).Need(Permissions.NotificationsManage);
        api.MapPost("/documents/{id:int}/print", (int id, PrintRequest r, OutboundService o) => o.Print(id, r.PrinterId)).Need(Permissions.LoadingOperate, Permissions.ReceiptsOperate);
        api.MapGet("/documents/{id:int}/pdf", (int id, ITmsStore s, IOptions<PrintingOptions> printing) =>
        {
            var d = s.Get<Document>(id);
            if (d.AttachmentId is not null) throw TmsException.Conflict("Ovaj dokument je priložen fajl; odštampajte ga iz pregledača.");
            return Results.File(new PdfRenderer(printing.Value).Render(d.Title, d.Html), "application/pdf", d.Title + ".pdf");
        });

        string Tr(string s, HttpContext ctx) => Tms.Application.Localization.MessageCatalog.Translate(s, ctx.Request.Headers.AcceptLanguage.ToString());
        api.MapGet("/import/kinds", (HttpContext ctx) => ImportService.Kinds.Select(k => new { key = k.Key, title = Tr(k.Title, ctx), fields = k.Fields.Select(f => new { key = f.Key, label = Tr(f.Label, ctx), required = f.Required, hint = f.Hint is null ? null : Tr(f.Hint, ctx) }) }));
        api.MapGet("/import/{kind}/template", (string kind, string? lang, HttpContext ctx) => Results.File(ImportService.Template(kind, s => lang is null ? Tr(s, ctx) : Tms.Application.Localization.MessageCatalog.Translate(s, lang)), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", kind + ".xlsx"));
        // Porudžbine sme da uvozi ko ih inače unosi, a šifarnike ko menja matične podatke.
        api.MapPost("/import/{kind}", async (string kind, string fileName, bool apply, HttpRequest request, ImportService import, IOperatorContext op, HttpContext ctx, CancellationToken ct) =>
        {
            if (!op.Has(kind == "orders" ? Permissions.OrdersEdit : Permissions.MasterEdit)) throw new TmsException("Nemate pravo za uvoz ove vrste podataka.", 403);
            using var data = new MemoryStream(); var buffer = new byte[81920]; int n;
            while ((n = await request.Body.ReadAsync(buffer, ct)) > 0) { data.Write(buffer, 0, n); if (data.Length > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413); }
            var r = import.Run(kind, data.ToArray(), fileName, apply);
            return r with { Columns = r.Columns.Select(c => Tr(c, ctx)).ToList(), Rows = r.Rows.Where(x => x.Action != ImportAction.Same).OrderBy(x => x.Action == ImportAction.Error ? 0 : 1).ThenBy(x => x.Row).Take(500).Select(x => x with { Errors = x.Errors.Select(e => Tr(e, ctx)).ToList() }).ToList() };
        }).Accepts<byte[]>("application/octet-stream").Need(Permissions.OrdersEdit, Permissions.MasterEdit);
    }
}
