using System.Text.Json;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record StartTraining(string Exercise);
public record TrainingHint(string Step);
public record FinishTraining(bool Abandon);

/// <summary>Rute za funkciju: brzo postavljanje i obuka.</summary>
public static class OnboardingEndpoints
{
    public static void MapOnboardingEndpoints(this RouteGroupBuilder api)
    {
        string Tr(string s, HttpContext ctx) => MessageCatalog.Translate(s, Language(ctx)); string? Maybe(string? s, HttpContext ctx) => s is null ? null : Tr(s, ctx);

        // ----- Postavljanje -----
        api.MapGet("/setup", (SetupService s, HttpContext ctx) =>
        {
            var o = s.Overview();
            return o with { Steps = o.Steps.Select(x => x with { Title = Tr(x.Title, ctx), Why = Tr(x.Why, ctx), Facts = x.Facts.Select(f => Tr(f, ctx)).ToList(), Issues = x.Issues.Select(i => i with { Text = Tr(i.Text, ctx) }).ToList(), Skipped = x.Skipped.Select(i => i with { Text = Tr(i.Text, ctx) }).ToList() }).ToList() };
        }).Need(OnboardingFeature.Manage, Permissions.MasterEdit);
        api.MapPost("/setup/skips", (SkipInput input, SetupService s) => s.Skip(input)).Need(OnboardingFeature.Manage);
        api.MapDelete("/setup/skips/{id:int}", (int id, int version, SetupService s, ITmsStore store) => { Concurrency.Require(version); Concurrency.Check(store.Get<SetupSkip>(id), version); s.Unskip(id); return Results.NoContent(); }).Need(OnboardingFeature.Manage);

        api.MapPost("/setup/import/{kind}/columns", async (string kind, string fileName, string? map, HttpRequest request, ImportService import, HttpContext ctx, CancellationToken ct) =>
        {
            var c = import.Inspect(kind, TableReader.Read(await Body(request, ct), fileName), Map(map)); return c with { Missing = c.Missing.Select(m => Tr(m, ctx)).ToList() };
        }).Accepts<byte[]>("application/octet-stream").Need(Permissions.MasterEdit);
        api.MapPost("/setup/import/{kind}", async (string kind, string fileName, bool apply, string? map, HttpRequest request, ImportService import, HttpContext ctx, CancellationToken ct) =>
        {
            if (!ImportService.SetupKeys.Contains(kind)) throw TmsException.NotFound("Vrsta uvoza");
            var r = import.Run(kind, TableReader.Read(await Body(request, ct), fileName), fileName, apply, Map(map));
            return r with { Columns = r.Columns.Select(c => Tr(c, ctx)).ToList(), Rows = r.Rows.Where(x => x.Action != ImportAction.Same).OrderBy(x => x.Action == ImportAction.Error ? 0 : 1).ThenBy(x => x.Row).Take(500).Select(x => x with { Errors = x.Errors.Select(e => Tr(e, ctx)).ToList() }).ToList() };
        }).Accepts<byte[]>("application/octet-stream").Need(Permissions.MasterEdit);

        // ----- Uporedni rad i prelazak -----
        api.MapGet("/setup/compare", (DateOnly from, DateOnly to, decimal? tolerance, CutoverService c, HttpContext ctx) => { var r = c.Compare(from, to, tolerance ?? CutoverService.DefaultTolerance); return r with { Rows = r.Rows.Take(1000).Select(x => x with { Explanation = Tr(x.Explanation, ctx) }).ToList() }; }).Need(OnboardingFeature.Manage);
        api.MapDelete("/setup/legacy/{day}", (DateOnly day, CutoverService c) => new { removed = c.ClearDay(day) }).Need(OnboardingFeature.Manage);
        CutoverView Cutover(CutoverService c, HttpContext ctx) { var v = c.View(); return v with { Items = v.Items.Select(i => i.Own ? i : i with { Title = Tr(i.Title, ctx), Why = Tr(i.Why, ctx), Evidence = Maybe(i.Evidence, ctx) }).ToList() }; }
        api.MapGet("/setup/cutover", (CutoverService c, HttpContext ctx) => Cutover(c, ctx)).Need(OnboardingFeature.Manage);
        api.MapPost("/setup/cutover", (ConfirmInput input, CutoverService c, HttpContext ctx) => { c.Confirm(input); return Cutover(c, ctx); }).Need(OnboardingFeature.Manage);
        api.MapPost("/setup/cutover/conditions", (ConditionInput input, CutoverService c, HttpContext ctx) => { c.AddCondition(input); return Cutover(c, ctx); }).Need(OnboardingFeature.Manage);
        api.MapDelete("/setup/cutover/{id:int}", (int id, int version, CutoverService c) => { Concurrency.Require(version); c.Remove(id, version); return Results.NoContent(); }).Need(OnboardingFeature.Manage);

        // ----- Uputstva: čita ih svako ko je prijavljen -----
        api.MapGet("/guides", (string? q, HttpContext ctx) => GuideBook.Find(q).Select(g => GuideBook.View(g, Language(ctx))));

        // ----- Obuka -----
        TrainingRunView Run(TrainingRunView r, HttpContext ctx) => r with { Title = Tr(r.Title, ctx), Mistakes = r.Mistakes.Select(m => Tr(m, ctx)).ToList(), Advice = r.Advice.Select(a => a with { Text = Tr(a.Text, ctx) }).ToList() };
        TrainingCurrent Current(TrainingCurrent c, HttpContext ctx) => c with { Title = Tr(c.Title, ctx), Task = Tr(c.Task, ctx), Mistakes = c.Mistakes.Select(m => Tr(m, ctx)).ToList(), Steps = c.Steps.Select(s => s with { Text = Tr(s.Text, ctx), Hint = Maybe(s.Hint, ctx) }).ToList() };
        api.MapGet("/training", (TrainingService t, IOperatorContext op, HttpContext ctx) =>
        {
            var o = t.Overview(op.Has(OnboardingFeature.Manage)); return o with { Refusal = Maybe(o.Refusal, ctx), Exercises = o.Exercises.Select(e => e with { Title = Tr(e.Title, ctx), About = Tr(e.About, ctx) }).ToList(), Runs = o.Runs.Select(r => Run(r, ctx)).ToList() };
        }).Need(OnboardingFeature.Train, OnboardingFeature.Manage);
        api.MapPost("/training", (StartTraining input, TrainingService t, HttpContext ctx) => Current(t.Start(input.Exercise, MessageCatalog.IsEnglish(Language(ctx)) ? "en" : "sr"), ctx)).Need(OnboardingFeature.Train);
        api.MapGet("/training/{id:int}/current", (int id, TrainingService t, HttpContext ctx) => Current(t.Current(id), ctx)).Need(OnboardingFeature.Train);
        api.MapPost("/training/{id:int}/hint", (int id, TrainingHint input, TrainingService t, HttpContext ctx) => Current(t.Hint(id, input.Step), ctx)).Need(OnboardingFeature.Train);
        api.MapPost("/training/{id:int}/finish", (int id, FinishTraining input, TrainingService t, HttpContext ctx) => Run(t.Finish(id, input.Abandon), ctx)).Need(OnboardingFeature.Train);
    }

    private static string Language(HttpContext ctx) => ctx.Request.Headers.AcceptLanguage.ToString();
    private static Dictionary<string, string>? Map(string? json) { if (string.IsNullOrWhiteSpace(json)) return null; try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json); } catch (JsonException) { throw new TmsException("Izbor kolona nije ispravan."); } }
    private static async Task<byte[]> Body(HttpRequest request, CancellationToken ct)
    {
        using var data = new MemoryStream(); var buffer = new byte[81920]; int n;
        while ((n = await request.Body.ReadAsync(buffer, ct)) > 0) { data.Write(buffer, 0, n); if (data.Length > AttachmentService.MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413); }
        return data.ToArray();
    }
}

/// <summary>
/// Zahtev iz vežbe se ceo izvršava u probnom terminalu. Ono što nije deo vežbe se odbija, a nikada ne propušta do pravih podataka.
/// </summary>
public static class TrainingRequests
{
    public const string Header = "X-Tms-Training";
    /// <summary>Rute koje i za vreme vežbe rade sa pravim servisom: sama vežba, uputstva i prijava.</summary>
    private static readonly string[] Outside = { "/api/training", "/api/guides", "/api/auth/login", "/api/auth/logout", "/api/auth/password", "/api/auth/password-policy", "/api/auth/company" };
    /// <summary>Šta se u vežbi sme menjati.</summary>
    private static readonly string[] Inside = { "/api/shipments", "/api/queue", "/api/orders", "/api/stock", "/api/quality", "/api/lifting", "/api/loading", "/api/kiosk", "/api/devices", "/api/documents", "/api/receipts", "/api/transactions", "/api/sim", "/api/credentials", "/api/credential-types", "/api/persons", "/api/vehicles", "/api/transport-units", "/api/tanks", "/api/arms", "/api/bays", "/api/companies", "/api/products", "/api/materials" };

    public static IDisposable? Enter(HttpContext ctx, IOperatorContext op)
    {
        var given = ctx.Request.Headers[Header].FirstOrDefault() ?? (HttpMethods.IsGet(ctx.Request.Method) ? ctx.Request.Query["training"].FirstOrDefault() : null);
        if (string.IsNullOrEmpty(given) || Outside.Any(p => ctx.Request.Path.StartsWithSegments(p))) return null;
        var ground = ctx.RequestServices.GetRequiredService<ITrainingGround>(); if (ground.Refusal() is { } refusal) throw TmsException.Conflict(refusal);
        if (!int.TryParse(given, out var id) || op.UserId is not { } user || ground.Find(id) is not { } session || session.UserId != user) throw TmsException.Conflict("Ova vežba više nije u toku. Počnite je ponovo.");
        if (!HttpMethods.IsGet(ctx.Request.Method) && !Inside.Any(p => ctx.Request.Path.StartsWithSegments(p))) throw TmsException.Conflict("Ova radnja nije deo vežbe. Završite vežbu, pa je uradite na pravom terminalu.");
        session.LastUsedUtc = ctx.RequestServices.GetRequiredService<Journal>().Now; var outer = ctx.RequestServices; var scope = session.Services.CreateScope(); ctx.RequestServices = scope.ServiceProvider;
        var trainee = scope.ServiceProvider.GetRequiredService<IOperatorContext>(); trainee.Name = op.Name; trainee.UserId = session.TraineeId; trainee.ClientAddress = op.ClientAddress; trainee.ClientAgent = op.ClientAgent;
        foreach (var right in TrainingService.Rights) trainee.Permissions.Add(right);
        return new Practice(ctx, outer, scope);
    }
    private sealed class Practice(HttpContext ctx, IServiceProvider outer, IServiceScope scope) : IDisposable { public void Dispose() { ctx.RequestServices = outer; scope.Dispose(); } }
}
