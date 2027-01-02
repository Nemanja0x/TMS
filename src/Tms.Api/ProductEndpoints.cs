using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record DecideRequest(bool Release, string? Reason);
public record WaiveRequest(string? Reason);
public record CreditImport(string CustomerCode, decimal? Limit, decimal? Exposure, bool? OnHold, string? HoldReason);

/// <summary>Rute za kvalitet, kvote i kredit, termine, izveštaje i podešavanja terminala.</summary>
public static class ProductEndpoints
{
    public static void MapProductEndpoints(this RouteGroupBuilder api)
    {
        static string Lang(HttpContext ctx) => ctx.Request.Headers.AcceptLanguage.ToString();
        static string Tr(string text, string lang) => MessageCatalog.Translate(text, lang);
        static LiftingCheck Check(LiftingCheck c, string lang) => c with { Findings = c.Findings.Select(f => f with { Message = Tr(f.Message, lang), Fix = Tr(f.Fix, lang) }).ToList() };
        List<T> All<T>(ITmsStore s) where T : Entity => s.Set<T>().OrderBy(x => x.Id).ToList();
        void Editable<T>(string route, string permission, Func<IServiceProvider, T, T> save) where T : Entity
        {
            api.MapPost(route, (T e, IServiceProvider sp) => { e.Id = 0; return save(sp, e); }).Need(permission);
            api.MapPut(route + "/{id:int}", (int id, T e, IServiceProvider sp) => { e.Id = id; Concurrency.Require(e.Version); return save(sp, e); }).Need(permission);
        }

        // ---------- Terminal ----------
        api.MapGet("/terminal", (TerminalService t) => t.Current());
        api.MapPut("/terminal", (TerminalSettings s, TerminalService t, ApprovalService approvals) => approvals.Run("terminal", s, () => t.Save(s))).Need(Permissions.MasterEdit);
        api.MapGet("/terminal/time-zones", () => TimeZoneInfo.GetSystemTimeZones().Select(z => z.HasIanaId ? z.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(z.Id, out var iana) ? iana : null)
            .Where(z => z is not null).Select(z => z!).Distinct().OrderBy(z => z).ToList());

        // ---------- Kvalitet ----------
        api.MapGet("/quality/specs", (ITmsStore s) => All<QualitySpec>(s));
        Editable<QualitySpec>("/quality/specs", Permissions.QualityManage, (sp, e) => sp.GetRequiredService<QualityService>().Save(e));
        api.MapDelete("/quality/specs/{id:int}", (int id, QualityService q) => { q.DeleteSpec(id); return Results.NoContent(); }).Need(Permissions.QualityManage);
        api.MapGet("/quality/tests", (int? tankId, int? take, ITmsStore s) => s.Set<QualityTest>().Where(t => tankId == null || t.TankId == tankId).OrderByDescending(t => t.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToList());
        api.MapGet("/quality/tests/{id:int}/checks", (int id, ITmsStore s, QualityService q) => q.Evaluate(s.Get<QualityTest>(id)));
        api.MapPost("/quality/tests", (QualityTestInput r, QualityService q) => q.SaveTest(0, r)).Need(Permissions.QualityManage);
        api.MapPut("/quality/tests/{id:int}", (int id, QualityTestInput r, QualityService q) => { Concurrency.Require(r.Version); return q.SaveTest(id, r); }).Need(Permissions.QualityManage);
        api.MapPost("/quality/tests/{id:int}/decide", (int id, DecideRequest r, QualityService q, IOperatorContext op) => q.Decide(id, r.Release, r.Reason, op.Has(Permissions.Override))).Need(Permissions.QualityManage);
        api.MapGet("/quality/tanks", (QualityService q, HttpContext ctx) => q.States().Select(s => s with { Reason = s.Reason is null ? null : Tr(s.Reason, Lang(ctx)) }).ToList());

        // ---------- Fajlovi uz zapise ----------
        api.MapGet("/attachments", (string entityType, int entityId, AttachmentService a) => a.For(entityType, entityId));
        api.MapPost("/attachments", async (string entityType, int entityId, AttachmentKind kind, bool withDelivery, string fileName, HttpRequest request, AttachmentService a, CancellationToken ct) =>
        {
            if (request.ContentLength > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413);
            // Čita se najviše jedan bajt preko granice, i kada pošiljalac ne kaže koliki je fajl.
            using var data = new MemoryStream(); var buffer = new byte[81920]; int n;
            while ((n = await request.Body.ReadAsync(buffer, ct)) > 0) { data.Write(buffer, 0, n); if (data.Length > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413); }
            return a.Add(entityType, entityId, kind, withDelivery, fileName, data.ToArray());
        }).Accepts<byte[]>("application/octet-stream").Need(Permissions.QualityManage);
        api.MapGet("/attachments/{id:int}/content", (int id, AttachmentService a, HttpContext ctx) =>
        {
            var (info, data) = a.Read(id);
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(data, info.ContentType, info.FileName);
        });
        api.MapDelete("/attachments/{id:int}", (int id, AttachmentService a) => { a.Delete(id); return Results.NoContent(); }).Need(Permissions.QualityManage);

        // ---------- Kvote i kredit ----------
        api.MapGet("/lifting/quotas", (LiftingService l) => l.QuotaOverview());
        Editable<Quota>("/lifting/quotas", Permissions.CreditManage, (sp, e) => sp.GetRequiredService<LiftingService>().Save(e));
        api.MapDelete("/lifting/quotas/{id:int}", (int id, LiftingService l) => { l.Delete<Quota>(id); return Results.NoContent(); }).Need(Permissions.CreditManage);
        api.MapGet("/lifting/credit", (LiftingService l) => l.CreditOverview()).Need(Permissions.CreditManage);
        Editable<CreditAccount>("/lifting/credit", Permissions.CreditManage, (sp, e) => sp.GetRequiredService<LiftingService>().Save(e));
        api.MapDelete("/lifting/credit/{id:int}", (int id, LiftingService l) => { l.Delete<CreditAccount>(id); return Results.NoContent(); }).Need(Permissions.CreditManage);
        api.MapGet("/shipments/{id:int}/lifting", (int id, LiftingService l, HttpContext ctx) => Check(l.Check(id), Lang(ctx))).Need(Permissions.ShipmentsEdit, or: Permissions.CreditManage);
        api.MapPost("/shipments/{id:int}/waive", (int id, WaiveRequest r, LiftingService l) => l.Waive(id, r.Reason)).Need(Permissions.CreditManage);
        api.MapPost("/erp/credit", (CreditImport r, LiftingService l) => l.Import(r.CustomerCode, r.Limit, r.Exposure, r.OnHold, r.HoldReason)).Need(Permissions.Erp);

        // ---------- Termini ----------
        api.MapGet("/appointments/schedules", (ITmsStore s) => All<SlotSchedule>(s));
        Editable<SlotSchedule>("/appointments/schedules", Permissions.MasterEdit, (sp, e) => sp.GetRequiredService<AppointmentService>().Save(e));
        api.MapDelete("/appointments/schedules/{id:int}", (int id, AppointmentService a) => { a.DeleteSchedule(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        api.MapGet("/appointments/slots", (DateOnly day, AppointmentService a) => a.Slots(day));
        api.MapGet("/appointments", (DateOnly day, int? days, AppointmentService a, TerminalService t) =>
            a.List(t.ToUtc(day.ToDateTime(TimeOnly.MinValue)), t.ToUtc(day.AddDays(Math.Clamp(days ?? 1, 1, 62)).ToDateTime(TimeOnly.MinValue))));
        api.MapGet("/appointments/suggestions", (AppointmentService a, CredentialService c, HttpContext ctx) => a.Suggest(s => c.Problems(s).FirstOrDefault())
            .Select(x => x with { Reason = MessageCatalog.Translate(x.Reason, ctx.Request.Headers.AcceptLanguage.ToString()), Problem = x.Problem is null ? null : MessageCatalog.Translate(x.Problem, ctx.Request.Headers.AcceptLanguage.ToString()) }).ToList()).Need(Permissions.AppointmentsManage);
        api.MapPost("/appointments", (BookRequest r, AppointmentService a) => a.Book(r)).Need(Permissions.AppointmentsManage);
        api.MapPost("/appointments/{id:int}/cancel", (int id, AppointmentService a) => a.Cancel(id)).Need(Permissions.AppointmentsManage);

        // ---------- Izveštaji ----------
        api.MapGet("/reports", (HttpContext ctx) => ReportService.All.Select(r => r with { Title = Tr(r.Title, Lang(ctx)), Description = Tr(r.Description, Lang(ctx)) }));
        api.MapGet("/reports/{id}", (string id, DateOnly from, DateOnly to, int? customerId, int? productId, string? format, string? lang, HttpContext ctx, ReportService svc) =>
        {
            var language = lang ?? Lang(ctx);
            var report = svc.Run(id, new ReportFilter(from, to, customerId, productId)).Localize(language);
            if (format != "xlsx") return Results.Ok(report);
            var rows = report.Totals is null ? report.Rows : report.Rows.Append(report.Totals.Select((v, i) => i == 0 && v is null ? Tr("Ukupno", language) : v).ToList());
            return Results.File(Spreadsheet.Write(report.Title, report.Columns.Select(c => c.Title).ToList(), rows), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                report.From is null ? $"{id}.xlsx" : $"{id}_{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.xlsx");
        }).Produces<Report>();
    }

    /// <summary>Prevodi naslov, kolone i reči koje je upisao sam izveštaj; nazivi iz matičnih podataka ostaju kakvi jesu.</summary>
    private static Report Localize(this Report r, string language)
    {
        string T(string s) => MessageCatalog.Translate(s, language);
        var translated = r.Columns.Select((c, i) => (c.Title, i)).Where(x => x.Title is "Način otpreme" or "Status" or "Vrsta" or "Događaj" or "Proizvod").Select(x => x.i).ToHashSet();
        var allProducts = T("Svi proizvodi");
        object? Cell(object? v, int i) => v is not string s || !translated.Contains(i) ? v : r.Columns[i].Title == "Proizvod" ? (s == "Svi proizvodi" ? allProducts : s) : T(s);
        return r with { Title = T(r.Title), Columns = r.Columns.Select(c => c with { Title = T(c.Title) }).ToList(), Rows = r.Rows.Select(row => row.Select(Cell).ToList()).ToList() };
    }
}
