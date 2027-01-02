using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

public record AlarmNote(List<int>? Ids, string? Note);
public record AlarmShelve(int Minutes, string? Reason);

/// <summary>Rute za funkciju: nadzor rezervoara i alarmi.</summary>
public static class TankWatchEndpoints
{
    public static void MapTankWatchEndpoints(this RouteGroupBuilder api)
    {
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static string? Maybe(string? text, HttpContext ctx) => text is null ? null : Tr(text, ctx);
        static TankAlarmView Alarm(TankAlarmView a, HttpContext ctx) => a with { Text = Tr(a.Text, ctx) };
        static TankEvent Event(TankEvent e, HttpContext ctx) => e with { Title = Tr(e.Title, ctx), Cause = Tr(e.Cause, ctx), Evidence = e.Evidence.Select(x => Tr(x, ctx)).ToList(), Checks = e.Checks.Select(x => Tr(x, ctx)).ToList(), Alarms = e.Alarms.Select(a => Alarm(a, ctx)).ToList() };

        var g = api.MapGroup("/tank-watch");
        g.MapGet("", (TankWatchService w, HttpContext ctx) =>
        {
            var v = w.Overview();
            return v with
            {
                Events = v.Events.Select(e => Event(e, ctx)).ToList(), Fits = v.Fits.Select(f => f with { Operation = Tr(f.Operation, ctx) }).ToList(),
                Tanks = v.Tanks.Select(t => t with { Unknown = Maybe(t.Unknown, ctx), FlowUnknown = Maybe(t.FlowUnknown, ctx), Operations = t.Operations.Select(o => Tr(o, ctx)).ToList() }).ToList()
            };
        });
        g.MapPost("/alarms/ack", (AlarmNote r, TankWatchService w) => new { acknowledged = w.AcknowledgeMany(r.Ids ?? new(), r.Note) }).Need(TankWatchFeature.Operate);
        g.MapPost("/alarms/{id:int}/shelve", (int id, AlarmShelve r, TankWatchService w, HttpContext ctx) => Alarm(w.View(w.Shelve(id, r.Minutes, r.Reason)), ctx)).Need(TankWatchFeature.Operate);
        g.MapPost("/alarms/{id:int}/unshelve", (int id, TankWatchService w, HttpContext ctx) => Alarm(w.View(w.Unshelve(id)), ctx)).Need(TankWatchFeature.Operate);
        g.MapGet("/alarms", (int? tankId, TankAlarmKind? kind, DateTime? from, DateTime? to, int? take, TankWatchBook b, TankWatchService w, HttpContext ctx) => b.History(tankId, kind, from, to, take ?? 200).Select(a => Alarm(w.View(a), ctx)).ToList());
        g.MapGet("/month", (string? month, TankWatchBook b) => b.Month(month));

        g.MapGet("/limits", (TankWatchBook b) => b.Limits());
        g.MapPut("/limits/{tankId:int}", (int tankId, TankLimits x, TankWatchBook b, ApprovalService approvals) => { x.TankId = tankId; return approvals.Run("tank.limits", x, () => b.SaveLimits(tankId, x)); }).Need(TankWatchFeature.Manage);
        g.MapGet("/settings", (TankWatchBook b) => b.Settings());
        g.MapPut("/settings", (TankWatchSettings x, TankWatchBook b, ApprovalService approvals) => approvals.Run("tank.settings", x, () => b.SaveSettings(x))).Need(TankWatchFeature.Manage);

        g.MapGet("/tests", (TankWatchBook b) => new { tanks = b.TestStates(), tests = b.Tests() });
        g.MapPost("/tests", (OverfillTest x, TankWatchBook b) => b.AddTest(x)).Need(TankWatchFeature.Manage);
        g.MapDelete("/tests/{id:int}", (int id, TankWatchBook b) => { b.DeleteTest(id); return Results.NoContent(); }).Need(TankWatchFeature.Manage);
    }
}
