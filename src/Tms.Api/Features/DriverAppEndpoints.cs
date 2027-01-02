using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Api;

public record DriverPin(string? Pin);
public record DriverSafetyRequest(string? Pin, int Version);
public record DriverCheckRequest(string? Pin, CheckAnswer Answer, string? Note);
public record DriverQuestion(string? Question);
public record DriverLinkRequest(int? ShipmentId, int? AppointmentId, int? Hours);
public record DriverLinkCreated(int Id, string Url, DateTime ExpiresUtc, int QrSize, string QrPath);
public record CompartmentProposeRequest(List<DeclaredCompartment>? Declared);
public record CompartmentAcceptRequest(int Version, List<CompartmentFill>? Fills, List<DeclaredCompartment>? Declared);
public record VersionedReason(int Version, string? Reason);
public record VersionedMinutes(int Version, int Minutes);
public record VersionOnly(int Version);

/// <summary>Rute za funkciju: vozač na telefonu i utovar bez posade.</summary>
public static class DriverAppEndpoints
{
    /// <summary>Token i oznaka idu u zaglavlju, nikad u adresi: adrese ostaju u dnevnicima servera i posrednika.</summary>
    public const string TokenHeader = "X-Driver-Token", CodeHeader = "X-Document-Code";

    public static void MapDriverAppEndpoints(this RouteGroupBuilder api)
    {
        static string Lang(HttpContext ctx) => MessageCatalog.Translate("Nalog", ctx.Request.Headers.AcceptLanguage.ToString()) == "Nalog" ? "sr" : "en";
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static CargoPlan Plan(CargoPlan p, HttpContext ctx) => p with { Findings = p.Findings.Select(f => f with { Text = Tr(f.Text, ctx) }).ToList() };

        // ---------- Strana vozača: bez prijave, uz token iz veze ----------
        var driver = api.MapGroup("/driver").WithMetadata(new AnonymousAccess());
        static DriverTrip Open(HttpContext ctx, DriverLinkService links, IOperatorContext op)
        {
            ctx.Response.Headers.CacheControl = "no-store"; ctx.Response.Headers["Referrer-Policy"] = "no-referrer"; ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return links.Open(ctx.Request.Headers[TokenHeader].FirstOrDefault(), op.ClientAddress);
        }
        driver.MapGet("/trip", (HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) =>
        {
            var v = trips.View(Open(ctx, links, op), Lang(ctx));
            return v with { Problems = v.Problems.Select(p => Tr(p, ctx)).ToList(), Queue = v.Queue is { Reason: { } r } q ? q with { Reason = Tr(r, ctx) } : v.Queue };
        });
        driver.MapPost("/check-in", async (DriverPin r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op, CancellationToken ct) => { await trips.CheckInAsync(Open(ctx, links, op), r.Pin, ct); return Results.NoContent(); });
        driver.MapPost("/safety", (DriverSafetyRequest r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) => { trips.ConfirmSafety(Open(ctx, links, op), r.Pin, r.Version, Lang(ctx)); return Results.NoContent(); });
        driver.MapPost("/truck-check", (DriverPin r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) => { trips.StartCheck(Open(ctx, links, op), r.Pin); return Results.NoContent(); });
        driver.MapPost("/truck-check/{no:int}", (int no, DriverCheckRequest r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) => { trips.AnswerCheck(Open(ctx, links, op), r.Pin, no, new CheckAnswerInput(r.Answer, r.Note)); return Results.NoContent(); });
        driver.MapPost("/ask", (DriverQuestion r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) => new TripAnswer(trips.Ask(Open(ctx, links, op), r.Question, Lang(ctx)).Lines.Select(l => Tr(l, ctx)).ToList()));
        driver.MapGet("/documents/{id:int}", (int id, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) =>
        {
            var d = trips.File(Open(ctx, links, op), id); return new { d.Id, d.Title, html = d.AttachmentId is null ? d.Html : null, contentHash = d.AttachmentId is null ? DriverSecrets.Hash(d.Html) : null };
        });
        driver.MapGet("/documents/{id:int}/file", (int id, HttpContext ctx, DriverLinkService links, DriverTripService trips, AttachmentService files, IOptions<PrintingOptions> printing, IOperatorContext op) =>
        {
            var d = trips.File(Open(ctx, links, op), id);
            if (d.AttachmentId is not { } file) return Results.File(new PdfRenderer(printing.Value).Render(d.Title, d.Html), "application/pdf");
            var (info, data) = files.Read(file); return Results.File(data, info.ContentType);
        });
        driver.MapPost("/documents/{id:int}/sign", (int id, SignRequest r, HttpContext ctx, DriverLinkService links, DriverTripService trips, IOperatorContext op) => { trips.Sign(Open(ctx, links, op), id, r); return Results.NoContent(); });

        // ---------- Javna provera dokumenta: samo stanje ----------
        api.MapGet("/document-check", (HttpContext ctx, ITmsStore s, SignInThrottle throttle, IOperatorContext op) =>
        {
            ctx.Response.Headers.CacheControl = "no-store"; var who = "provera:" + op.ClientAddress; throttle.Check(who);
            var state = DocumentSeals.Check(s, ctx.Request.Headers[CodeHeader].FirstOrDefault()); if (state == SealState.Unknown) throttle.Failed(who);
            return new { state };
        }).WithMetadata(new AnonymousAccess());

        // ---------- Operater: veze i podešavanja ----------
        var mine = api.MapGroup("/driver-app");
        mine.MapGet("/trips", (DriverLinkService links) => links.Rows());
        mine.MapPost("/links", (DriverLinkRequest r, HttpContext ctx, DriverLinkService links) =>
        {
            var (link, token) = links.Create(r.ShipmentId, r.AppointmentId, r.Hours); var url = DocumentSeals.Url(links.Settings().PublicUrl ?? $"{ctx.Request.Scheme}://{ctx.Request.Host}", "vozilo", token); var (size, path) = QrCode.Svg(url);
            ctx.Response.Headers.CacheControl = "no-store"; return new DriverLinkCreated(link.Id, url, link.ExpiresUtc, size, path);
        }).Need(DriverAppFeature.ManageLinks, or: Permissions.AppointmentsManage);
        mine.MapPost("/links/{id:int}/revoke", (int id, VersionOnly r, DriverLinkService links) => { Concurrency.Require(r.Version); links.Revoke(id, r.Version); return Results.NoContent(); }).Need(DriverAppFeature.ManageLinks, or: Permissions.AppointmentsManage);
        mine.MapGet("/settings", (DriverLinkService links) => links.Settings());
        mine.MapPut("/settings", (DriverAppSettings input, DriverLinkService links) => { if (links.Settings().Id != 0) Concurrency.Require(input.Version); return links.Save(input); }).Need(DriverAppFeature.ManageLinks);
        mine.MapGet("/signatures", (ITmsStore s) => s.Set<DocumentSignature>().OrderByDescending(x => x.Id).Take(200).ToList().Select(x => new { signature = x, matches = s.Find<Document>(x.DocumentId) is { } d && DriverSecrets.Hash(d.Html) == x.ContentHash }).ToList());
        mine.MapGet("/transport/{shipmentId:int}", (int shipmentId, TransportExport export) => export.Build(shipmentId));

        // ---------- Operater: raspored po komorama ----------
        mine.MapPost("/compartments/{shipmentId:int}", (int shipmentId, CompartmentProposeRequest r, HttpContext ctx, CompartmentService c) => { var p = c.Propose(shipmentId, r.Declared); return p with { Current = Plan(p.Current, ctx), Proposal = Plan(p.Proposal, ctx) }; }).Need(Permissions.ShipmentsEdit);
        mine.MapPost("/compartments/{shipmentId:int}/accept", (int shipmentId, CompartmentAcceptRequest r, CompartmentService c) => { Concurrency.Require(r.Version); return c.Accept(shipmentId, r.Version, r.Fills ?? new(), r.Declared); }).Need(Permissions.ShipmentsEdit);
        mine.MapGet("/load-limits", (ITmsStore s) => s.Set<TankerLoadLimit>().OrderBy(x => x.Id).ToList());
        mine.MapPost("/load-limits", (TankerLoadLimit l, CompartmentService c) => { l.Id = 0; return c.Save(l); }).Need(Permissions.MasterEdit);
        mine.MapPut("/load-limits/{id:int}", (int id, TankerLoadLimit l, CompartmentService c) => { Concurrency.Require(l.Version); l.Id = id; return c.Save(l); }).Need(Permissions.MasterEdit);
        mine.MapDelete("/load-limits/{id:int}", (int id, Records r) => { r.Delete<TankerLoadLimit>(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        mine.MapGet("/mix-bans", (ITmsStore s) => s.Set<CargoMixBan>().OrderBy(x => x.Id).ToList());
        mine.MapPost("/mix-bans", (CargoMixBan b, CompartmentService c) => { b.Id = 0; return c.Save(b); }).Need(Permissions.MasterEdit);
        mine.MapPut("/mix-bans/{id:int}", (int id, CargoMixBan b, CompartmentService c) => { Concurrency.Require(b.Version); b.Id = id; return c.Save(b); }).Need(Permissions.MasterEdit);
        mine.MapDelete("/mix-bans/{id:int}", (int id, Records r) => { r.Delete<CargoMixBan>(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);

        // ---------- Operater: rad bez posade ----------
        var un = api.MapGroup("/unattended");
        un.MapGet("", (ITmsStore s, UnattendedService u, HttpContext ctx) => new
        {
            plans = s.Set<UnattendedPlan>().OrderBy(p => p.Id).ToList(), current = u.Current() is { } c ? new { planId = c.Plan.Id, c.EndUtc, c.StopUtc, c.Stopping } : null,
            alerts = u.Alerts().Select(a => { var x = Audit.Copy(a); x.Text = Tr(a.Text, ctx); return x; }).ToList()
        });
        un.MapPost("/plans", (UnattendedPlan p, UnattendedService u) => { p.Id = 0; return u.Save(p); }).Need(DriverAppFeature.ManageUnattended);
        un.MapPut("/plans/{id:int}", (int id, UnattendedPlan p, UnattendedService u) => { Concurrency.Require(p.Version); p.Id = id; return u.Save(p); }).Need(DriverAppFeature.ManageUnattended);
        un.MapDelete("/plans/{id:int}", (int id, Records r) => { r.Delete<UnattendedPlan>(id); return Results.NoContent(); }).Need(DriverAppFeature.ManageUnattended);
        // Zaustavljanje je otvoreno i onome ko vodi red: u hitnoj situaciji ne sme da čeka šefa. Ponovno puštanje nije.
        un.MapPost("/plans/{id:int}/stop", (int id, VersionedReason r, UnattendedService u) => { Concurrency.Require(r.Version); return u.Stop(id, r.Version, r.Reason); }).Need(DriverAppFeature.ManageUnattended, or: Permissions.QueueManage);
        un.MapPost("/plans/{id:int}/resume", (int id, VersionOnly r, UnattendedService u) => { Concurrency.Require(r.Version); return u.Resume(id, r.Version); }).Need(DriverAppFeature.ManageUnattended);
        un.MapPost("/plans/{id:int}/crew", (int id, VersionedMinutes r, UnattendedService u) => { Concurrency.Require(r.Version); return u.Crew(id, r.Version, r.Minutes); }).Need(DriverAppFeature.ManageUnattended);
        un.MapPost("/alerts/{id:int}/take", (int id, VersionOnly r, UnattendedService u) => { Concurrency.Require(r.Version); return u.Take(id, r.Version); }).Need(DriverAppFeature.ManageUnattended, or: Permissions.QueueManage);
    }
}
