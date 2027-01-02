using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Planning;

namespace Tms.Api;

public record PlanPlace(int Id, string Name);
/// <param name="ComputedUtc">Kada je plan izračunat; prazno: još nijednom.</param>
/// <param name="Error">Zašto poslednji račun nije uspeo.</param>
public record PlanningBoard(DateTime? ComputedUtc, string? Error, PlanResult? Plan, List<PlanPlace> Arms, List<PlanPlace> Bays);
/// <param name="Permission">Pravo koje je potrebno za prihvatanje, pored prava za planiranje.</param>
public record PlanningTaskView(PlanTask Task, string? Permission);
public record PlanningDayView(int Version, DateOnly? Day, DateTime? ComputedUtc, List<PlanningTaskView> Tasks);
public record PlanningSettingsView(PlanningSettings Settings, List<PlanningSupplyRule> Rules);

/// <summary>Rute za funkciju: planiranje unapred.</summary>
public static class PlanningEndpoints
{
    public static void MapPlanningEndpoints(this RouteGroupBuilder api)
    {
        static Func<string, string> Language(HttpContext ctx) { var language = ctx.Request.Headers.AcceptLanguage.ToString(); return s => MessageCatalog.Translate(s, language); }
        static PlanResult Plan(PlanResult p, Func<string, string> tr) => p with
        {
            Goods = p.Goods.Select(g => g with { Explanation = g.Explanation.Select(tr).ToList(), Order = g.Order is { } o ? o with { Reasons = o.Reasons.Select(tr).ToList() } : null, NextArrival = g.NextArrival is { } a ? a with { Label = tr(a.Label) } : null }).ToList(),
            Moves = p.Moves.Select(m => m with { Label = tr(m.Label), Lane = tr(m.Lane) }).ToList(), Issues = Issues(p.Issues, tr)
        };
        static List<PlanIssue> Issues(List<PlanIssue> list, Func<string, string> tr) => list.Select(i => i with { Text = tr(i.Text), Advice = tr(i.Advice) }).ToList();
        // Prevodi se kopija: stavka iz skladišta mora da ostane na srpskom.
        static PlanTask Words(PlanTask t, Func<string, string> tr) => new() { Key = t.Key, Kind = t.Kind, Status = t.Status, DueUtc = t.DueUtc, Text = tr(t.Text), Reason = tr(t.Reason), Saving = tr(t.Saving), Route = t.Route, FromTankId = t.FromTankId, ToTankId = t.ToTankId, SublotId = t.SublotId, QuantityL = t.QuantityL, AppointmentId = t.AppointmentId, ScheduleId = t.ScheduleId, SlotUtc = t.SlotUtc, BatchId = t.BatchId, DecidedBy = t.DecidedBy, DecidedUtc = t.DecidedUtc, Note = t.Note, Result = t.Result };
        static PlanningDayView Day(PlanningDayPlan? p, Func<string, string> tr) => new(p?.Version ?? 0, p?.Day, p?.ComputedUtc, (p?.Tasks ?? new()).Select(t => new PlanningTaskView(Words(t, tr), PlanningService.Needs(t.Kind))).ToList());
        static PlanningBoard Board(PlanningService s, PlanningClock clock, ITmsStore store, HttpContext ctx)
        {
            var tr = Language(ctx); var plan = s.Current(); var bays = store.Set<Bay>().Where(b => b.Kind == BayKind.TruckLoading).OrderBy(b => b.Name).ToList(); var ids = bays.Select(b => b.Id).ToHashSet();
            return new(plan?.NowUtc, clock.LastError is { } e ? tr(e) : null, plan is null ? null : Plan(plan, tr), store.Set<Arm>().Where(a => a.ProductId != null).OrderBy(a => a.Name).ToList().Where(a => ids.Contains(a.BayId)).Select(a => new PlanPlace(a.Id, a.Name)).ToList(), bays.Select(b => new PlanPlace(b.Id, b.Name)).ToList());
        }

        var x = api.MapGroup("/planning");
        x.MapGet("/board", (PlanningService s, PlanningClock clock, ITmsStore store, HttpContext ctx) => Board(s, clock, store, ctx));
        x.MapPost("/recalculate", (PlanningService s, PlanningClock clock, ITmsStore store, HttpContext ctx) => { s.Recalculate(); return Board(s, clock, store, ctx); }).Need(PlanningFeature.Manage);
        x.MapGet("/accuracy", (int? days, PlanningService s) => s.Accuracy(days ?? 60));
        // Ne menja ništa, pa je dovoljna prijava; telo je potrebno samo zbog spiska pretpostavki.
        x.MapPost("/what-if", (WhatIfInput r, PlanningService s, HttpContext ctx) => { var tr = Language(ctx); var v = s.WhatIf(r); return new WhatIfView(v.Difference with { Added = Issues(v.Difference.Added, tr), Removed = Issues(v.Difference.Removed, tr) }, Plan(v.Plan, tr)); });
        x.MapGet("/day", (PlanningService s, HttpContext ctx) => Day(s.Today(), Language(ctx)));
        x.MapPost("/day/accept", (PlanTaskDecision d, PlanningService s, HttpContext ctx) => { Concurrency.Require(d.Version); return Day(s.Accept(d), Language(ctx)); }).Need(PlanningFeature.Manage);
        x.MapPost("/day/reject", (PlanTaskDecision d, PlanningService s, HttpContext ctx) => { Concurrency.Require(d.Version); return Day(s.Reject(d), Language(ctx)); }).Need(PlanningFeature.Manage);
        x.MapGet("/settings", (PlanningService s) => new PlanningSettingsView(s.Settings(), s.Rules()));
        x.MapPut("/settings", (PlanningSettings r, PlanningService s) => s.Save(r)).Need(PlanningFeature.Manage);
        x.MapPut("/rules", (PlanningSupplyRule r, PlanningService s) => s.Save(r)).Need(PlanningFeature.Manage);
    }
}
