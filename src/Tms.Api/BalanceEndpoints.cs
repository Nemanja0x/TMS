using Tms.Application;
using Tms.Domain;

namespace Tms.Api;

public record ReviewRequest(LossCause Cause, string? Note);
public record RunsRequest(List<CalibrationRun> Runs);

/// <summary>Rute za dnevni bilans i merila.</summary>
public static class BalanceEndpoints
{
    public static void MapBalanceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/balance", (DateOnly day, BalanceService b) => b.Get(day));
        api.MapGet("/balance/open", (BalanceService b) => b.Open());
        api.MapGet("/balance/trend/{tankId:int}", (int tankId, int? days, BalanceService b) => b.Trend(tankId, days ?? 30));
        api.MapPost("/balance/close", (DateOnly day, BalanceService b) => b.Close(day)).Need(Permissions.StockManage);
        api.MapPost("/balance/{id:int}/review", (int id, ReviewRequest r, BalanceService b) => b.Review(id, r.Cause, r.Note)).Need(Permissions.StockManage);
        api.MapGet("/balance/rules", (BalanceService b) => b.Rules());
        api.MapPost("/balance/rules", (BalanceRule r, BalanceService b, ApprovalService approvals) => { r.Id = 0; return approvals.Run("balance.rule", r, () => b.Save(r)); }).Need(Permissions.StockManage);
        api.MapPut("/balance/rules/{id:int}", (int id, BalanceRule r, BalanceService b, ApprovalService approvals) => { r.Id = id; Concurrency.Require(r.Version); return approvals.Run("balance.rule", r, () => b.Save(r)); }).Need(Permissions.StockManage);
        api.MapDelete("/balance/rules/{id:int}", (int id, BalanceService b, ApprovalService approvals) => { approvals.Run("balance.rule.delete", new IdInput(id), () => b.DeleteRule(id)); return Results.NoContent(); }).Need(Permissions.StockManage);

        api.MapGet("/meters", (MeterService m) => m.Overview());
        api.MapPost("/meters", (Meter e, MeterService m) => { e.Id = 0; return m.Save(e); }).Need(Permissions.MasterEdit);
        api.MapPut("/meters/{id:int}", (int id, Meter e, MeterService m) => { e.Id = id; Concurrency.Require(e.Version); return m.Save(e); }).Need(Permissions.MasterEdit);
        api.MapDelete("/meters/{id:int}", (int id, MeterService m) => { m.Delete(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        api.MapPost("/meters/from-arms", (MeterService m) => new { created = m.CreateFromArms() }).Need(Permissions.MasterEdit);
        api.MapGet("/meters/{id:int}/calibrations", (int id, MeterService m) => m.Calibrations(id));
        api.MapPost("/meters/{id:int}/calibrations/preview", (int id, RunsRequest r, MeterService m) => m.Preview(id, r.Runs)).Need(Permissions.QualityManage);
        api.MapPost("/meters/{id:int}/calibrations", (int id, CalibrationInput r, MeterService m, BalanceService b) =>
        {
            var since = m.Calibrations(id).FirstOrDefault()?.AtUtc ?? DateTime.MinValue; var c = m.Calibrate(id, r);
            b.Recalculate(since);
            return c;
        }).Need(Permissions.QualityManage);
    }
}
