using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Api;

/// <summary>Rute uređaja koji se povezuju neposredno. Očitavanje i potvrda razgovaraju sa uređajem; komande se odavde ne šalju.</summary>
public static class EquipmentEndpoints
{
    public static void MapEquipmentEndpoints(this RouteGroupBuilder api)
    {
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());
        static EquipmentView View(EquipmentView v, HttpContext ctx) => v.State?.Error is { } error ? v with { State = v.State with { Error = Tr(error, ctx) } } : v;
        var x = api.MapGroup("/equipment");
        x.MapGet("", (EquipmentService e, HttpContext ctx) => e.Overview().Select(v => View(v, ctx)).ToList());
        x.MapGet("/signals", (EquipmentTarget target, DeviceProtocol protocol, IDeviceGateway g, HttpContext ctx) => g.Signals(target, protocol).Select(s => s with { Description = Tr(s.Description, ctx) }).ToList()).Need(Permissions.EquipmentManage);
        x.MapPost("", (Equipment e, EquipmentService s) => { e.Id = 0; return s.Save(e); }).Need(Permissions.EquipmentManage);
        x.MapPut("/{id:int}", (int id, Equipment e, EquipmentService s) => { e.Id = id; Concurrency.Require(e.Version); return s.Save(e); }).Need(Permissions.EquipmentManage);
        x.MapDelete("/{id:int}", (int id, EquipmentService s) => { s.Delete(id); return Results.NoContent(); }).Need(Permissions.EquipmentManage);
        x.MapPost("/{id:int}/read", async (int id, EquipmentService s, HttpContext ctx, CancellationToken ct) =>
        {
            var r = await s.ReadAsync(id, ct); var shot = r.Snapshot;
            return r with { Snapshot = shot with { Error = shot.Error is null ? null : Tr(shot.Error, ctx), Values = shot.Values.Select(v => v.Problem is null ? v : v with { Problem = Tr(v.Problem, ctx) }).ToList() }, Hints = r.Hints.Select(h => h with { Text = Tr(h.Text, ctx) }).ToList() };
        }).Need(Permissions.EquipmentManage);
        x.MapPost("/{id:int}/verify", (int id, VerifyInput r, EquipmentService s, CancellationToken ct) => s.VerifyAsync(id, r, ct)).Need(Permissions.EquipmentManage);
        x.MapPost("/{id:int}/suspend", (int id, EquipmentService s) => s.Suspend(id)).Need(Permissions.EquipmentManage);
    }
}
