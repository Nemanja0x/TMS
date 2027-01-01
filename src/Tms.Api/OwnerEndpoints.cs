using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record DifferenceRequest(int TankId, decimal Quantity, string? Note);
public record PeriodRequest(int ContractId, int Year, int Month);
public record ReasonRequest(string? Reason);
public record ServiceInfo(ServiceKind Service, string Name, string Unit);

/// <summary>Rute za robu više vlasnika, naplatu usluga i portal za kupce i prevoznike.</summary>
public static class OwnerEndpoints
{
    private const string Excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static void MapOwnerEndpoints(this RouteGroupBuilder api)
    {
        static string Lang(HttpContext ctx) => ctx.Request.Headers.AcceptLanguage.ToString();
        (DateTime From, DateTime To) Period(TerminalService t, DateOnly from, DateOnly to)
        {
            if (to < from) throw new TmsException("Kraj perioda je pre početka.");
            if (to.DayNumber - from.DayNumber > 366) throw new TmsException("Period može biti najviše godinu dana.");
            return (t.ToUtc(from.ToDateTime(TimeOnly.MinValue)), t.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        }

        // ---------- Roba po vlasniku ----------
        api.MapGet("/owners/stock", (OwnershipService o) => o.Overview());
        api.MapGet("/owners/tanks", (OwnershipService o) => o.ByTank());
        api.MapGet("/owners/balance", (DateOnly from, DateOnly to, int? ownerId, OwnershipService o, TerminalService t) => { var (f, u) = Period(t, from, to); return o.Balance(f, u, ownerId); });
        api.MapGet("/owners/movements", (DateOnly from, DateOnly to, int ownerId, OwnershipService o, TerminalService t) => { var (f, u) = Period(t, from, to); return o.Movements(f, u, ownerId); });
        api.MapGet("/owners/transfers", (OwnershipService o) => o.Transfers());
        api.MapPost("/owners/transfers", (OwnershipTransferInput r, OwnershipService o) => o.Transfer(r)).Need(Permissions.StockManage);
        api.MapGet("/owners/difference", (int tankId, decimal quantity, OwnershipService o) => o.Shares(tankId, quantity)).Need(Permissions.StockManage);
        api.MapPost("/owners/difference", (DifferenceRequest r, OwnershipService o) => o.ShareDifference(r.TankId, r.Quantity, r.Note)).Need(Permissions.StockManage);

        // ---------- Naplata usluga ----------
        api.MapGet("/billing/services", (HttpContext ctx) => BillingService.Services.Select(s => new ServiceInfo(s.Key, MessageCatalog.Translate(s.Value.Name, Lang(ctx)), MessageCatalog.Translate(s.Value.Unit, Lang(ctx)))).ToList()).Need(Permissions.BillingManage);
        api.MapGet("/billing/contracts", (BillingService b) => b.Contracts()).Need(Permissions.BillingManage);
        api.MapPost("/billing/contracts", (ServiceContract c, BillingService b) => { c.Id = 0; return b.Save(c); }).Need(Permissions.BillingManage);
        api.MapPut("/billing/contracts/{id:int}", (int id, ServiceContract c, BillingService b) => { c.Id = id; Concurrency.Require(c.Version); return b.Save(c); }).Need(Permissions.BillingManage);
        api.MapDelete("/billing/contracts/{id:int}", (int id, BillingService b) => { b.Delete(id); return Results.NoContent(); }).Need(Permissions.BillingManage);
        api.MapGet("/billing/preview", (int contractId, int year, int month, BillingService b) => b.Preview(contractId, year, month)).Need(Permissions.BillingManage);
        api.MapGet("/billing/statements", (BillingService b) => b.Statements()).Need(Permissions.BillingManage);
        api.MapPost("/billing/statements", (PeriodRequest r, BillingService b) => b.Issue(r.ContractId, r.Year, r.Month)).Need(Permissions.BillingManage);
        api.MapPost("/billing/statements/{id:int}/cancel", (int id, ReasonRequest r, BillingService b) => b.Cancel(id, r.Reason)).Need(Permissions.BillingManage);
        api.MapGet("/billing/statements/{id:int}/check", (int id, BillingService b) => b.Recheck(id)).Need(Permissions.BillingManage);
        api.MapGet("/billing/statements/{id:int}/xlsx", (int id, string? lang, HttpContext ctx, ITmsStore s, BillingService b) => File(b, s.Get<ServiceStatement>(id), lang ?? Lang(ctx))).Need(Permissions.BillingManage);

        // ---------- Zahtevi sa portala ----------
        api.MapGet("/load-requests", (LoadRequestStatus? status, PortalService p) => p.AllRequests(status));
        api.MapPost("/load-requests/{id:int}/accept", (int id, PortalService p) => p.Accept(id)).Need(Permissions.OrdersEdit);
        api.MapPost("/load-requests/{id:int}/reject", (int id, ReasonRequest r, PortalService p) => p.Reject(id, r.Reason)).Need(Permissions.OrdersEdit);

        // ---------- Portal ----------
        var portal = api.MapGroup("/portal").WithMetadata(new PortalAccess());
        portal.MapGet("/home", (PortalService p, HttpContext ctx) => { var h = p.Home(); return h with { Notices = h.Notices.Select(n => n with { Text = MessageCatalog.Translate(n.Text, Lang(ctx)) }).ToList() }; });
        portal.MapGet("/stock", (PortalService p) => p.Stock());
        portal.MapGet("/balance", (DateOnly from, DateOnly to, PortalService p) => p.Balance(from, to));
        portal.MapGet("/movements", (DateOnly from, DateOnly to, PortalService p) => p.Movements(from, to));
        portal.MapGet("/orders", (PortalService p) => p.Orders());
        portal.MapGet("/shipments", (PortalService p) => p.Shipments());
        portal.MapGet("/documents/{id:int}", (int id, PortalService p, AttachmentService a, HttpContext ctx) =>
        {
            var d = p.Document(id);
            if (d.AttachmentId is not { } file) return Endpoints.Page(d);
            var (info, data) = a.Read(file);
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(data, info.ContentType, info.FileName);
        });
        portal.MapGet("/slots", (DateOnly day, PortalService p) => p.Slots(day));
        portal.MapGet("/appointments", (PortalService p) => p.Appointments());
        portal.MapPost("/appointments", (PortalBooking r, PortalService p) => { p.Book(r); return Results.NoContent(); });
        portal.MapPost("/appointments/{id:int}/cancel", (int id, PortalService p) => { p.CancelAppointment(id); return Results.NoContent(); });
        portal.MapGet("/fleet", (PortalService p) => p.Fleet());
        portal.MapGet("/limits", (PortalService p) => p.Limits());
        portal.MapGet("/statements", (PortalService p) => p.Statements());
        portal.MapGet("/statements/{id:int}/xlsx", (int id, string? lang, HttpContext ctx, PortalService p, BillingService b) => File(b, p.Statement(id), lang ?? Lang(ctx)));
        portal.MapGet("/requests", (PortalService p) => p.Requests());
        portal.MapPost("/requests", (LoadRequestInput r, PortalService p) => p.Submit(r));
        portal.MapPost("/requests/{id:int}/withdraw", (int id, PortalService p) => p.Withdraw(id));
    }

    private static IResult File(BillingService b, ServiceStatement s, string language) => Results.File(b.Export(s, text => MessageCatalog.Translate(text, language)), Excel, $"{s.Number}.xlsx");
}
