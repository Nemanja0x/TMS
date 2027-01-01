using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Api;

public record TruckCheckStart(int? TemplateId);

/// <summary>Rute za propise: dozvole i obuke, pregled cisterne, akciza i poreklo biogoriva.</summary>
public static class ComplianceEndpoints
{
    public static void MapComplianceEndpoints(this RouteGroupBuilder api)
    {
        static string Tr(string text, HttpContext ctx) => MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());

        api.MapGet("/credential-types", (ITmsStore s) => s.Set<CredentialType>().OrderBy(t => t.Id).ToList());
        api.MapPost("/credential-types", (CredentialType t, CredentialService c) => { t.Id = 0; return c.Save(t); }).Need(Permissions.ComplianceManage);
        api.MapPut("/credential-types/{id:int}", (int id, CredentialType t, CredentialService c) => { t.Id = id; Concurrency.Require(t.Version); return c.Save(t); }).Need(Permissions.ComplianceManage);
        api.MapDelete("/credential-types/{id:int}", (int id, CredentialService c) => { c.DeleteType(id); return Results.NoContent(); }).Need(Permissions.ComplianceManage);
        api.MapGet("/credentials", (ITmsStore s) => s.Set<Credential>().OrderByDescending(t => t.Id).ToList());
        api.MapGet("/credentials/overview", (CredentialService c) => c.Overview());
        api.MapPost("/credentials", (Credential t, CredentialService c) => { t.Id = 0; return c.Save(t); }).Need(Permissions.ComplianceManage, Permissions.MasterEdit);
        api.MapPut("/credentials/{id:int}", (int id, Credential t, CredentialService c) => { t.Id = id; Concurrency.Require(t.Version); return c.Save(t); }).Need(Permissions.ComplianceManage, Permissions.MasterEdit);
        api.MapDelete("/credentials/{id:int}", (int id, CredentialService c) => { c.Delete(id); return Results.NoContent(); }).Need(Permissions.ComplianceManage);

        api.MapGet("/shipments/{id:int}/readiness", (int id, ITmsStore s, CredentialService c, TerminalService t, HttpContext ctx) =>
        { var shipment = s.Get<Shipment>(id); return new Readiness(c.For(shipment), t.Current().TruckCheckRequired, c.Check(id)); });
        api.MapPost("/shipments/{id:int}/truck-check", (int id, TruckCheckStart r, CredentialService c) => c.StartCheck(id, r.TemplateId)).Need(Permissions.LoadingOperate, Permissions.ReceiptsOperate);
        api.MapPost("/shipments/{id:int}/truck-check/{no:int}", (int id, int no, CheckAnswerInput r, CredentialService c) => c.Answer(id, no, r)).Need(Permissions.LoadingOperate, Permissions.ReceiptsOperate);

        api.MapGet("/country-packs", (HttpContext ctx) => CountryPacks.All.Select(p => p with { Name = Tr(p.Name, ctx), Document = Tr(p.Document, ctx), NumberHint = Tr(p.NumberHint, ctx), OperatorHint = Tr(p.OperatorHint, ctx) }).ToList());
        var e = api.MapGroup("/excise");
        e.MapGet("/rates", (ITmsStore s) => s.Set<ExciseRate>().OrderBy(r => r.ProductId).ThenByDescending(r => r.ValidFrom).ToList());
        e.MapPost("/rates", (ExciseRate r, ExciseService x) => { r.Id = 0; return x.Save(r); }).Need(Permissions.ComplianceManage);
        e.MapPut("/rates/{id:int}", (int id, ExciseRate r, ExciseService x) => { r.Id = id; Concurrency.Require(r.Version); return x.Save(r); }).Need(Permissions.ComplianceManage);
        e.MapDelete("/rates/{id:int}", (int id, ExciseService x) => { x.DeleteRate(id); return Results.NoContent(); }).Need(Permissions.ComplianceManage);
        e.MapGet("/documents", (ITmsStore s) => s.Set<ExciseDocument>().OrderByDescending(d => d.Id).Take(500).ToList());
        e.MapPut("/documents/{id:int}", (int id, ExciseDocumentInput r, ExciseService x) => x.Update(id, r)).Need(Permissions.ComplianceManage);
        e.MapPost("/documents/{id:int}/submit", (int id, ExciseService x, CancellationToken ct) => x.SubmitAsync(id, ct)).Need(Permissions.ComplianceManage);
        e.MapPost("/documents/{id:int}/receive", (int id, ExciseReceipt r, ExciseService x) => x.Receive(id, r)).Need(Permissions.ComplianceManage);
        e.MapPost("/documents/{id:int}/cancel", (int id, ReasonRequest r, ExciseService x) => x.Cancel(id, r.Reason)).Need(Permissions.ComplianceManage);
        e.MapPost("/documents/{id:int}/print", (int id, ExciseService x) => x.Print(id)).Need(Permissions.ComplianceManage);
        e.MapGet("/return", (DateOnly from, DateOnly to, ExciseService x, HttpContext ctx) => { var r = x.Return(from, to); return r with { Pack = Tr(r.Pack, ctx), Warnings = r.Warnings.Select(w => Tr(w, ctx)).ToList() }; });

        var b = api.MapGroup("/bio");
        b.MapGet("/lots", (BioService x) => x.Lots());
        b.MapPost("/lots", (BioLot l, BioService x) => { l.Id = 0; return x.Save(l); }).Need(Permissions.ComplianceManage);
        b.MapPut("/lots/{id:int}", (int id, BioLot l, BioService x) => { l.Id = id; Concurrency.Require(l.Version); return x.Save(l); }).Need(Permissions.ComplianceManage);
        b.MapDelete("/lots/{id:int}", (int id, BioService x) => { x.Delete(id); return Results.NoContent(); }).Need(Permissions.ComplianceManage);
        b.MapGet("/claims", (ITmsStore s) => s.Set<BioClaim>().OrderByDescending(c => c.Id).Take(500).ToList());
        b.MapPost("/claims", (BioClaimInput r, BioService x) => x.Claim(r)).Need(Permissions.ComplianceManage);
        b.MapPost("/claims/{id:int}/cancel", (int id, ReasonRequest r, BioService x) => x.Cancel(id, r.Reason)).Need(Permissions.ComplianceManage);
        b.MapGet("/balance", (DateOnly from, DateOnly to, BioService x) => x.Balance(from, to));
    }
}
public record Readiness(List<CredentialView> Credentials, bool CheckRequired, TruckCheck? Check);
