using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.OpcUa;
using Tms.Infrastructure.Simulation;

namespace Tms.Api;

public record StatusRequest(ShipmentStatus Status);
public record EnqueueRequest(bool Priority);
public record ManualTransactionRequest(int SegmentNumber, int ArmId, decimal NetVolumeL15, decimal GrossVolumeL, decimal MassKg, decimal DensityKgM3, decimal TemperatureC, bool MeasurementValid = true);
public record CheckInRequest(string TagSerial);
public record ConfirmRequest(int ShipmentId, string? Pin, string? TagSerial = null);
public record MoveRequest(int Position);
public record AssignBayRequest(int BayId);
public record CardRequest(CardReader Reader, string TagSerial, int? BayId);
public record PlateRequest(string Registration);
public record BarrierRequest(CardReader Gate, string Reason);
public record StartLoadingRequest(int BayId, int CompartmentNo, int? ShipmentId);
public record AbortRequest(int ArmId, string Reason);
public record StartReceiptRequest(int SegmentNumber, int ArmId, int? TankId, string? OverrideReason);
public record WeightsRequest(decimal? GrossKg, decimal? TareKg, string? ShiftLeader, string? InternalNumber);
public record PostReceiptRequest(PostingMode Mode, decimal? VolumeL15, decimal? MassKg, bool SkipErp = false);
public record SettleReturnRequest(bool ReverseStock, bool RequeueOriginal);
public record ActiveRequest(bool Active);
public record CloseSublotRequest(int PartnerId, int? ProductId, string? Note);
public record AssignSublotRequest(int MaterialId, int SublotId);
public record LossRequest(int SublotId, decimal Quantity, int PartnerId, int? ProductId, string? Note);
public record GainRequest(int TankId, decimal Quantity, string? Note);
public record BlockRequest(bool Blocked, string? Reason);
public record FaultRequest(string? Text, bool InvalidMeasurement);
public record OffsetRequest(decimal DeltaL);
public record OverrideRequest(string? OverrideReason);
public record QuantityRequest(decimal Quantity);
public record WeighRequest(int SegmentNumber, WeighingKind Kind, int? Track, int? Place, decimal? ManualKg);
public record DeclaredRequest(int SegmentNumber, decimal? GrossKg, decimal? TareKg, decimal? NetKg, decimal? Density);
public record DensityRequest(decimal? Density15);
public record RailStartRequest(int SegmentNumber, int ArmId, string? OverrideReason);
public record ClaimRequest(int SegmentNumber, ClaimKind Claim, decimal? MassKg, decimal? VolumeL15, string? Comment);
public record LoginRequest(string? Username, string? Password);
public record PasswordRequest(string? Current, string? New);
public record NoteRequest(string? Note);
/// <summary>Unos osobe. PIN se ne može pročitati: Pin postavlja novi, ClearPin ga uklanja, a bez oba ostaje postojeći.</summary>
public record PersonInput(string? FirstName, string? LastName, int CarrierId, PersonType Type, DateTime? AdrValidUntil, bool Blocked, string? Pin, bool ClearPin = false, int Version = 0);

/// <summary>Ruta traži navedeno pravo. Bez ove oznake dovoljna je prijava.</summary>
/// <summary>Ruta traži pravo <paramref name="Permission"/>; ako je zadato i <paramref name="Alternative"/>, dovoljno je bilo koje od ta dva.</summary>
public record NeedPermission(string Permission, string? Alternative = null);
/// <summary>Ruta je dostupna bez prijave.</summary>
public record AnonymousAccess;
/// <summary>Ruta portala: otvorena samo korisnicima kupaca i prevoznika.</summary>
public record PortalAccess;
/// <summary>Ruta koja radi i dok korisnik mora da promeni lozinku (sve ostale su mu do tada zatvorene).</summary>
public record AllowedBeforePasswordChange;
public class ApiKeyEntry { public string Name { get; set; } = ""; public string Key { get; set; } = ""; public List<string> Permissions { get; set; } = new(); }

/// <summary>U opisu API-ja (Swagger) ne prikazuje tajna polja, koja API ni ne vraća ni ne prima.</summary>
public class HideSecretsSchemaFilter : Swashbuckle.AspNetCore.SwaggerGen.ISchemaFilter
{
    public void Apply(Microsoft.OpenApi.IOpenApiSchema schema, Swashbuckle.AspNetCore.SwaggerGen.SchemaFilterContext context)
    {
        if (schema.Properties is null) return;
        foreach (var property in context.Type.GetProperties().Where(p => p.IsDefined(typeof(SecretAttribute), true)))
            foreach (var key in schema.Properties.Keys.Where(k => string.Equals(k, property.Name, StringComparison.OrdinalIgnoreCase)).ToList()) schema.Properties.Remove(key);
    }
}

/// <summary>
/// Usklađuje opis API-ja sa stvarnim odgovorima: nabrajanja su tekst (kao u JSON-u), a svojstva koja ne mogu biti null
/// su označena kao obavezna. Bez toga bi tipovi napravljeni iz opisa tvrdili da je svako polje neobavezno, a status broj.
/// </summary>
public class ApiContractSchemaFilter : Swashbuckle.AspNetCore.SwaggerGen.ISchemaFilter
{
    public void Apply(Microsoft.OpenApi.IOpenApiSchema schema, Swashbuckle.AspNetCore.SwaggerGen.SchemaFilterContext context)
    {
        var type = Nullable.GetUnderlyingType(context.Type) ?? context.Type;
        if (type.IsEnum)
        {
            if (schema is not Microsoft.OpenApi.OpenApiSchema values || values.AllOf is { Count: > 0 }) return;      // svojstvo koje samo upućuje na opis nabrajanja
            values.Type = Microsoft.OpenApi.JsonSchemaType.String; values.Format = null; values.Enum = new List<System.Text.Json.Nodes.JsonNode>();
            // Nabrajanje sa više vrednosti odjednom (tipovi kompanije) stiže kao tekst "A, B", pa nema zatvoren spisak.
            if (!type.IsDefined(typeof(FlagsAttribute), false))
                foreach (var name in Enum.GetNames(type)) values.Enum.Add(System.Text.Json.Nodes.JsonValue.Create(name));
            return;
        }
        if (schema is not Microsoft.OpenApi.OpenApiSchema target || target.Properties is null || target.Properties.Count == 0 || schema.Properties is null) return;
        target.Required ??= new HashSet<string>();
        var nullability = new System.Reflection.NullabilityInfoContext();
        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            var key = schema.Properties.Keys.FirstOrDefault(k => string.Equals(k, property.Name, StringComparison.OrdinalIgnoreCase));
            if (key is null) continue;
            var canBeNull = property.PropertyType.IsValueType
                ? Nullable.GetUnderlyingType(property.PropertyType) is not null
                : nullability.Create(property).ReadState != System.Reflection.NullabilityState.NotNull;
            if (!canBeNull) target.Required.Add(key);
        }
    }
}

public static class EndpointSecurity
{
    public static TBuilder Need<TBuilder>(this TBuilder builder, string permission, string? or = null) where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new NeedPermission(permission, or));
}

public static class Endpoints
{
    /// <summary>Dnevnik se čuva kako je upisan; prevodi se kopija koja ide klijentu.</summary>
    private static LogEntry Translated(LogEntry l, HttpContext ctx) => new() { Id = l.Id, Version = l.Version, AtUtc = l.AtUtc, Category = l.Category, Operator = l.Operator, ShipmentId = l.ShipmentId, Message = Tr(l.Message, ctx)! };
    private static string? Tr(string? text, HttpContext ctx) => text is null ? null : Tms.Application.Localization.MessageCatalog.Translate(text, ctx.Request.Headers.AcceptLanguage.ToString());

    /// <summary>Dokument koji je napravio TMS, kao strana za gledanje i štampu.</summary>
    public static IResult Page(Document d)
    {
        const string css = "body{font:14px/1.45 system-ui,sans-serif;margin:32px;color:#111}h1{font-size:20px;border-bottom:2px solid #111;padding-bottom:8px}table{border-collapse:collapse;margin:12px 0}" +
                           ".kv th{text-align:left;padding:3px 18px 3px 0;font-weight:600;vertical-align:top}.kv td{padding:3px 0}.grid th,.grid td{border:1px solid #999;padding:5px 10px;text-align:left}.foot{color:#666;font-size:12px;margin-top:24px}";
        return Results.Content($"<!doctype html><html lang=\"sr\"><head><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(d.Title)}</title><style>{css}</style></head><body>{d.Html}</body></html>", "text/html; charset=utf-8");
    }

    public static void MapTmsEndpoints(this WebApplication app, IntegrationModes modes)
    {
        var api = app.MapGroup("/api");
        // Pre nego što se odgovor na izmenu ispiše, izmene se šalju skladištu: zapisi u odgovoru tada nose konačnu verziju,
        // koju klijent vraća uz sledeću izmenu. Čitanje (GET) ništa ne menja, pa se tu ne radi ništa.
        api.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            if (!HttpMethods.IsGet(context.HttpContext.Request.Method))
                await context.HttpContext.RequestServices.GetRequiredService<ITmsStore>().SaveChangesAsync(context.HttpContext.RequestAborted);
            return result;
        });

        api.MapProductEndpoints();
        api.MapOwnerEndpoints();
        api.MapBalanceEndpoints();
        api.MapOutboundEndpoints(); api.MapBulkEndpoints(); api.MapComplianceEndpoints(); api.MapContinuityEndpoints(); api.MapAssistantEndpoints(); api.MapEquipmentEndpoints();
        api.MapDeliveryNotesEndpoints(); api.MapTankWatchEndpoints(); api.MapPlanningEndpoints(); api.MapDriverAppEndpoints(); api.MapMaintenanceEndpoints(); api.MapBlendingEndpoints(); api.MapSitesEndpoints(); api.MapOnboardingEndpoints();

        // ---------- Sistem ----------
        api.MapGet("/system", (UserService users, Microsoft.Extensions.Options.IOptions<CompanyOptions> company) => new
        {
            name = "Tank Management Service", version = "0.1.0",
            ports = modes.Ports.ToDictionary(p => p.Key, p => p.Value.ToString()), simulation = modes.AnySimulated, cardSignIn = users.CardEnabled, cardNeedsPin = users.CardNeedsPin,
            companySignIn = company.Value.Enabled ? company.Value.Name : null
        }).WithMetadata(new AnonymousAccess());
        // Stanje veze sa sistemom automatike (OPC UA); kada nijedan priključak na automatiku nije u produkciji, veze nema ni u planu.
        api.MapGet("/integration/automation", (IServiceProvider sp) => sp.GetService<OpcUaPlant>()?.Status
            ?? new OpcUaStatusInfo(false, "Disabled", "", null, null, true, Array.Empty<string>()));
        api.MapGet("/routes", (IEnumerable<EndpointDataSource> sources) => sources.SelectMany(x => x.Endpoints).OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText?.StartsWith("/api") == true)
            .Select(e => new { method = string.Join(",", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "GET" }), route = e.RoutePattern.RawText, permission = e.Metadata.GetMetadata<NeedPermission>()?.Permission })
            .OrderBy(x => x.route).ToList());
        // Redosled je uvek po Id: baza bez zadatog redosleda vraća redove kako su fizički zapisani, pa bi se posle svake izmene lista ispremeštala.
        List<T> All<T>(ITmsStore s) where T : Entity => s.Set<T>().OrderBy(x => x.Id).ToList();
        api.MapGet("/lookups", (ITmsStore s) => new
        {
            companies = All<Company>(s), materials = All<Material>(s), products = All<Product>(s), persons = All<Person>(s),
            transportUnits = All<TransportUnit>(s), vehicles = All<Vehicle>(s), consists = All<Consist>(s), tanks = All<Tank>(s), bays = All<Bay>(s), arms = All<Arm>(s)
        });


        // ---------- Prijava, korisnici i role ----------
        api.MapPost("/auth/login", (LoginRequest r, UserService users, HttpContext ctx) => SignIn(users.Authenticate(r.Username, r.Password), ctx)).WithMetadata(new AnonymousAccess());
        api.MapPost("/auth/card", (CardLoginRequest r, UserService users, HttpContext ctx) => SignIn(users.AuthenticateCard(r.Card, r.Pin), ctx)).WithMetadata(new AnonymousAccess());
        static async Task<UserInfo> SignIn(UserInfo info, HttpContext ctx)
        {
            info = ctx.RequestServices.GetRequiredService<SessionGuard>().Entering(info);
            var identity = new ClaimsIdentity(new[] { new Claim("uid", info.Id.ToString()), new Claim(ClaimTypes.Name, info.Username) }, CookieAuthenticationDefaults.AuthenticationScheme);
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return info;
        }
        api.MapPost("/auth/logout", async (HttpContext ctx, IOperatorContext op, UserService users) =>
        {
            if (op.UserId is { } id) users.SignOut(id);
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).WithMetadata(new AnonymousAccess());
        api.MapGet("/auth/password-policy", (UserService users, HttpContext ctx) => new
        {
            minLength = users.Policy.EffectiveMinLength, maxLength = PasswordPolicy.MaxLength, requireUppercase = users.Policy.RequireUppercase, requireLowercase = users.Policy.RequireLowercase,
            requireDigit = users.Policy.RequireDigit, requireSymbol = users.Policy.RequireSymbol, rejectCommon = users.Policy.RejectCommon,
            changeOnFirstLogin = users.Policy.ChangeOnFirstLogin, maxAgeDays = users.Policy.MaxAgeDays, warnDays = users.Policy.WarnDays, history = users.Policy.History, description = Tr(users.Policy.Describe(), ctx)!
        }).WithMetadata(new AllowedBeforePasswordChange());
        // Zapis o prijavama i odjavama: svoje vidi svaki korisnik, sve vidi ko upravlja korisnicima.
        api.MapGet("/auth/sign-ins", (int? take, IOperatorContext op, SignInLog log) => op.UserId is { } id ? log.Query(id, null, null, null, null, take ?? 50) : new List<SignInEvent>());
        api.MapGet("/sign-ins", (int? userId, string? username, SignInEventKind? kind, DateTime? from, DateTime? to, int? take, SignInLog log) =>
            log.Query(userId, username, kind, from, to, take ?? 200)).Need(Permissions.UsersManage);
        api.MapGet("/auth/me", (IOperatorContext op, UserService users, ITmsStore s, SessionGuard session) => op.UserId is { } id ? Results.Ok(session.Shape(users.Info(s.Get<User>(id)))) : Results.Ok(new { apiClient = op.Name, permissions = op.Permissions }))
            .WithMetadata(new AllowedBeforePasswordChange());
        api.MapPost("/auth/password", (PasswordRequest r, IOperatorContext op, UserService users) =>
        {
            users.ChangeOwnPassword(op.UserId ?? throw new TmsException("Lozinku može da menja samo prijavljen korisnik.", 403), r.Current, r.New);
            return Results.NoContent();
        }).WithMetadata(new AllowedBeforePasswordChange());
        api.MapGet("/permissions", (HttpContext ctx) => Permissions.All.Select(p => new { key = p.Key, description = Tr(p.Description, ctx)! }));
        api.MapGet("/roles", (ITmsStore s) => s.Set<Role>().OrderBy(r => r.Id).ToList());
        api.MapPost("/roles", (Role r, UserService users, ApprovalService approvals) => { r.Id = 0; return approvals.Run("role", r, () => users.SaveRole(r)); }).Need(Permissions.UsersManage);
        api.MapPut("/roles/{id:int}", (int id, Role r, UserService users, ApprovalService approvals) => { r.Id = id; Concurrency.Require(r.Version); return approvals.Run("role", r, () => users.SaveRole(r)); }).Need(Permissions.UsersManage);
        api.MapDelete("/roles/{id:int}", (int id, UserService users, ApprovalService approvals) => { approvals.Run("role.delete", new IdInput(id), () => users.DeleteRole(id)); return Results.NoContent(); }).Need(Permissions.UsersManage);
        api.MapGet("/users", (UserService users) => users.List()).Need(Permissions.UsersManage);
        api.MapPost("/users", (UserInput input, UserService users, ApprovalService approvals) => approvals.Run("user", new UserChange(0, input), () => users.Save(0, input))).Need(Permissions.UsersManage);
        api.MapPut("/users/{id:int}", async (int id, UserInput input, UserService users, ApprovalService approvals, ITmsStore s, CancellationToken ct) =>
        {
            Concurrency.Require(input.Version);
            approvals.Run("user", new UserChange(id, input), () => users.Save(id, input));
            await s.SaveChangesAsync(ct);           // da odgovor nosi verziju posle izmene
            return users.Info(s.Get<User>(id));
        }).Need(Permissions.UsersManage);

        // ---------- Master podaci i oprema ----------
        Crud<Company>("companies", (m, e) => m.Save(e)); Crud<Material>("materials", (m, e) => m.Save(e)); Crud<Product>("products", (m, e) => m.Save(e));
        Crud<TransportUnit>("transport-units", (m, e) => m.Save(e)); Crud<Vehicle>("vehicles", (m, e) => m.Save(e));
        Crud<Consist>("consists", (m, e) => m.Save(e)); Crud<Tank>("tanks", (m, e) => m.Save(e)); Crud<Bay>("bays", (m, e) => m.Save(e)); Crud<Arm>("arms", (m, e) => m.Save(e));
        api.MapPost("/transport-units/{id:int}/block", (int id, BlockRequest r, MasterDataService m) => m.SetBlocked(id, r.Blocked, r.Reason)).Need(Permissions.MasterEdit);

        // Osobe se unose kroz poseban oblik zahteva, jer se PIN prima, ali se nikada ne vraća.
        ReadAndDelete<Person>("persons");
        // Blokadu PIN-a zbog pogrešnih unosa u čekaonici skida dispečer.
        api.MapPost("/persons/{id:int}/pin/unlock", (int id, QueueService q) => q.UnlockPin(id)).Need(Permissions.QueueManage);
        Person FromInput(int id, PersonInput i) => new() { Id = id, Version = i.Version, FirstName = i.FirstName ?? "", LastName = i.LastName ?? "", CarrierId = i.CarrierId, Type = i.Type, AdrValidUntil = i.AdrValidUntil, Blocked = i.Blocked };
        api.MapPost("/persons", (PersonInput i, MasterDataService m) => m.Save(FromInput(0, i), i.Pin, i.ClearPin)).Need(Permissions.MasterEdit);
        api.MapPut("/persons/{id:int}", (int id, PersonInput i, MasterDataService m) => { Concurrency.Require(i.Version); return m.Save(FromInput(id, i), i.Pin, i.ClearPin); }).Need(Permissions.MasterEdit);

        void ReadAndDelete<T>(string route) where T : Entity
        {
            api.MapGet($"/{route}", (ITmsStore s) => All<T>(s));
            api.MapGet($"/{route}/{{id:int}}", (int id, ITmsStore s) => s.Get<T>(id));
            api.MapDelete($"/{route}/{{id:int}}", (int id, MasterDataService m) => { m.Delete<T>(id); return Results.NoContent(); }).Need(Permissions.MasterEdit);
        }
        void Crud<T>(string route, Func<MasterDataService, T, T> save) where T : Entity
        {
            ReadAndDelete<T>(route);
            api.MapPost($"/{route}", (T e, MasterDataService m) => { e.Id = 0; return save(m, e); }).Need(Permissions.MasterEdit);
            api.MapPut($"/{route}/{{id:int}}", (int id, T e, MasterDataService m) => { e.Id = id; Concurrency.Require(e.Version); return save(m, e); }).Need(Permissions.MasterEdit);
        }

        // ---------- Porudžbine ----------
        api.MapGet("/orders", (OrderType? type, int? take, ITmsStore s) => s.Set<Order>().Where(o => type == null || o.Type == type).OrderByDescending(o => o.Id).Take(Math.Clamp(take ?? 500, 1, 5000)).ToList());
        api.MapPost("/orders", (Order o, OrderService svc) => { o.Id = 0; return svc.Save(o); }).Need(Permissions.OrdersEdit);
        api.MapPut("/orders/{id:int}", (int id, Order o, OrderService svc) => { o.Id = id; Concurrency.Require(o.Version); return svc.Save(o); }).Need(Permissions.OrdersEdit);
        api.MapDelete("/orders/{id:int}", (int id, OrderService svc) => { svc.Delete(id); return Results.NoContent(); }).Need(Permissions.OrdersEdit);
        api.MapPost("/orders/{id:int}/loaded", (int id, OrderService svc) => svc.SetLoaded(id)).Need(Permissions.OrdersEdit);

        // ---------- Nalozi ----------
        api.MapGet("/shipments", (ShipmentType? type, int? take, ITmsStore s, Tms.Application.Directory d) => s.Set<Shipment>().Where(x => type == null || x.Type == type).OrderByDescending(x => x.Id).Take(Math.Clamp(take ?? 200, 1, 2000)).ToList()
            .Select(x => new { shipment = x, registration = d.Registration(x), driver = d.Name<Person>(x.DriverId), carrier = d.Name<Company>(x.CarrierId) }));
        api.MapGet("/shipments/{id:int}", (int id, HttpContext ctx, ITmsStore s, Tms.Application.Directory d, QueueService q, Microsoft.Extensions.Options.IOptions<TmsOptions> options) =>
        {
            var x = s.Get<Shipment>(id);
            if (x.ErrorText is not null) { x = Audit.Copy(x); x.ErrorText = Tr(x.ErrorText, ctx); }      // prevodi se kopija, ne zapis
            var declaredL = x.Originals().Sum(o => o.OrderedQuantity);
            decimal? declaredKg = x.Originals().All(o => o.DeclaredMassKg is not null) ? x.Originals().Sum(o => o.DeclaredMassKg) : null;
            var loadedL = x.Originals().Sum(o => o.LoadedQuantity);
            return new
            {
                shipment = x, registration = d.Registration(x), driver = d.Name<Person>(x.DriverId), carrier = d.Name<Company>(x.CarrierId),
                transactions = s.Set<Transaction>().Where(t => t.ShipmentId == id).OrderBy(t => t.Id).ToList(),
                documents = s.Set<Document>().Where(doc => doc.ShipmentId == id).OrderBy(doc => doc.Id).ToList().Select(doc => new { doc.Id, doc.Type, doc.Title, doc.CreatedUtc, doc.Printed, doc.AttachmentId }),
                comparison = x.Type != ShipmentType.TruckReceipt || loadedL <= 0 ? null : new
                {
                    declaredL15 = declaredL, declaredKg, allowedL15 = Tms.Domain.Rules.DeviationCheck.Allowed(declaredL, options.Value.AllowedDeviationPercent), allowedPercent = options.Value.AllowedDeviationPercent,
                    meter = Tms.Domain.Rules.DeviationCheck.Compare(declaredL, declaredKg, loadedL, x.Originals().Sum(o => o.LoadedMassKg), options.Value.AllowedDeviationPercent)
                },
                queue = q.OpenEntryFor(id), erp = s.Set<ErpPosting>().Where(p => p.ShipmentId == id).OrderBy(p => p.Id).ToList(),
                controlQuantityL = x.StartMeasurement is not null && x.EndMeasurement is not null ? x.EndMeasurement.VolumeL - x.StartMeasurement.VolumeL : (decimal?)null,
                log = s.Set<LogEntry>().Where(l => l.ShipmentId == id).OrderByDescending(l => l.Id).Take(60).ToList().Select(l => Translated(l, ctx)).ToList()
            };
        });
        api.MapPost("/shipments", (Shipment x, ShipmentService svc, RailService rail) => x.Type is ShipmentType.RailLoading or ShipmentType.RailReceipt ? rail.Create(x) : svc.Create(x)).Need(Permissions.ShipmentsEdit);
        api.MapPut("/shipments/{id:int}", (int id, Shipment x, ShipmentService svc) => { x.Id = id; Concurrency.Require(x.Version); return svc.Update(x); }).Need(Permissions.ShipmentsEdit);
        api.MapDelete("/shipments/{id:int}", (int id, ShipmentService svc) => { svc.Delete(id); return Results.NoContent(); }).Need(Permissions.ShipmentsEdit);
        api.MapPost("/shipments/{id:int}/status", (int id, StatusRequest r, ShipmentService svc, CancellationToken ct) => svc.SetStatusAsync(id, r.Status, ct)).Need(Permissions.ShipmentsStatus);
        api.MapPost("/shipments/{id:int}/enqueue", (int id, EnqueueRequest r, QueueService q, CancellationToken ct) => q.EnqueueAsync(id, r.Priority, ct)).Need(Permissions.ShipmentsEdit);
        api.MapPost("/shipments/{id:int}/manual-transaction", (int id, ManualTransactionRequest r, LoadingService l, CancellationToken ct) =>
            l.ManualAsync(id, r.SegmentNumber, r.ArmId, new ManualQuantity(r.NetVolumeL15, r.GrossVolumeL, r.MassKg, r.DensityKgM3, r.TemperatureC, r.MeasurementValid), ct)).Need(Permissions.ManualTransaction);
        api.MapDelete("/transactions/{id:int}", (int id, ShipmentService svc) => svc.ReverseTransaction(id)).Need(Permissions.ShipmentsStatus);

        // ---------- Čekaonica i red čekanja ----------
        // Kiosk za vozače (src/Tms.Kiosk) se javlja ključem koji ima samo pravo "kiosk": ove tri rute i ništa drugo.
        // Pravo "devices" ih i dalje otvara, zbog strane Tok vozila koja kiosk zamenjuje u simulaciji.
        api.MapGet("/kiosk/info", (KioskService k) => k.Info()).Need(Permissions.Kiosk, or: Permissions.Devices);
        api.MapPost("/kiosk/check-in", (CheckInRequest r, QueueService q) => q.CheckIn(r.TagSerial)).Need(Permissions.Kiosk, or: Permissions.Devices);
        api.MapPost("/kiosk/confirm", async (ConfirmRequest r, QueueService q, Tms.Application.Directory d, IOperatorContext op, CancellationToken ct) =>
        {
            // Kiosk potvrđuje samo nalog vozila čiju je karticu očitao, pa je uz pravo "kiosk" kartica obavezna.
            // Strana Tok vozila (pravo "devices") je sme izostaviti: tamo operater sam bira vozilo.
            var entry = await q.ConfirmAsync(r.ShipmentId, r.Pin, op.Has(Permissions.Devices) ? r.TagSerial : r.TagSerial ?? "", ct);
            return new KioskConfirmation(entry.QueueNumber, entry.Status.ToString(), entry.BayId is null ? null : d.Name<Bay>(entry.BayId));
        }).Need(Permissions.Kiosk, or: Permissions.Devices);
        api.MapGet("/queue", async (HttpContext ctx, QueueService q, ITmsStore s, Tms.Application.Directory d, IPresetController pc, CancellationToken ct) =>
        {
            var live = await pc.GetLiveStatusAsync(ct);
            return new
            {
                settings = q.Settings(),
                entries = q.Open().Select(e =>
                {
                    var x = s.Find<Shipment>(e.ShipmentId);
                    var shown = Audit.Copy(e); shown.WaitingReason = Tr(e.WaitingReason, ctx);      // prevodi se kopija, ne zapis
                    return new { entry = shown, shipmentNumber = x?.Number, shipmentStatus = x?.Status.ToString(), registration = x is null ? "-" : d.Registration(x), bay = e.BayId is null ? null : d.Name<Bay>(e.BayId),
                        progress = q.Progress(e, live), plan = e.Plan.OrderBy(p => p.Sequence).ThenBy(p => p.CompartmentNo).Select(p =>
                        {
                            // Količina i stanje segmenta, da pregled pretakališta zna šta tek sledi na ruci, a šta je već natočeno.
                            var segment = x?.Segments.FirstOrDefault(g => g.Number == p.SegmentNumber);
                            return new { p.CompartmentNo, p.SegmentNumber, p.Sequence, arm = d.Name<Arm>(p.ArmId), p.ArmId, quantity = segment?.OrderedQuantity, status = segment?.Status.ToString() };
                        }) };
                })
            };
        });
        api.MapGet("/queue/monitor", (QueueService q, CancellationToken ct) => q.DisplayAsync(ct));
        api.MapPut("/queue/settings", (QueueSettings input, QueueService q) => { Concurrency.Require(input.Version); return q.SaveSettings(input); }).Need(Permissions.QueueManage);
        api.MapDelete("/queue/{id:int}", async (int id, string? reason, QueueService q, CancellationToken ct) => { await q.RemoveAsync(id, reason, ct); return Results.NoContent(); }).Need(Permissions.QueueManage);
        api.MapPost("/queue/{id:int}/move", async (int id, MoveRequest r, QueueService q, CancellationToken ct) => { await q.MoveAsync(id, r.Position, ct); return Results.NoContent(); }).Need(Permissions.QueueManage);
        api.MapPost("/queue/{id:int}/release", async (int id, QueueService q, CancellationToken ct) => { await q.ReleaseSlotAsync(id, ct); return Results.NoContent(); }).Need(Permissions.Override);
        api.MapPost("/queue/{id:int}/assign", (int id, AssignBayRequest r, QueueService q, CancellationToken ct) => q.AssignManuallyAsync(id, r.BayId, ct)).Need(Permissions.QueueManage);
        api.MapPost("/queue/dispatch", async (QueueService q, CancellationToken ct) => { await q.DispatchAsync(ct); return Results.NoContent(); }).Need(Permissions.QueueManage);

        // ---------- Uređaji ----------
        api.MapPost("/devices/card", async (CardRequest r, FieldEventService f, HttpContext ctx, CancellationToken ct) => new { message = Tr(await f.OnCardReadAsync(r.Reader, r.TagSerial, r.BayId, ct), ctx)! }).Need(Permissions.Devices);
        api.MapPost("/devices/plate", async (PlateRequest r, FieldEventService f, HttpContext ctx, CancellationToken ct) => new { message = Tr(await f.OnPlateReadAsync(r.Registration, ct), ctx)! }).Need(Permissions.Devices);
        api.MapPost("/devices/barrier", async (BarrierRequest r, FieldEventService f, CancellationToken ct) => { await f.OpenBarrierRemotelyAsync(r.Gate, r.Reason, ct); return Results.NoContent(); }).Need(Permissions.Override);

        // ---------- Utovar ----------
        api.MapPost("/loading/start", (StartLoadingRequest r, LoadingService l, CancellationToken ct) => l.StartAsync(r.BayId, r.CompartmentNo, r.ShipmentId, ct)).Need(Permissions.Devices);
        api.MapPost("/loading/abort", async (AbortRequest r, LoadingService l, CancellationToken ct) => { await l.AbortAsync(r.ArmId, r.Reason, ct); return Results.NoContent(); }).Need(Permissions.LoadingOperate);
        api.MapGet("/loading/arms", async (ITmsStore s, IPresetController pc, CancellationToken ct) =>
        {
            var live = (await pc.GetLiveStatusAsync(ct)).ToDictionary(l => l.ArmId);
            var open = s.Set<MeterAuthorization>().Where(a => a.Open).ToList();
            return s.Set<Arm>().OrderBy(a => a.Id).ToList().Select(a => new { arm = a, live = live.GetValueOrDefault(a.Id), authorization = open.FirstOrDefault(o => o.ArmId == a.Id) });
        });

        // ---------- Prijem i povraćaj ----------
        api.MapPost("/receipts/{id:int}/start", (int id, StartReceiptRequest r, ReceiptService svc, IOperatorContext op, CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(r.OverrideReason) && !op.Has(Permissions.Override)) throw new TmsException("Premošćenje blokade zahteva posebno pravo (vođa smene).", 403);
            return svc.StartAsync(id, r.SegmentNumber, r.ArmId, r.TankId, r.OverrideReason, ct);
        }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/receipts/{id:int}/details", (int id, WeightsRequest r, ReceiptService svc, ITmsStore s) =>
        {
            var x = svc.SetWeights(id, r.GrossKg, r.TareKg, r.ShiftLeader);
            if (!string.IsNullOrWhiteSpace(r.InternalNumber)) x.InternalNumber = r.InternalNumber;
            return x;
        }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/receipts/{id:int}/final-measurement", (int id, ReceiptService svc, CancellationToken ct) => svc.FinalMeasurementAsync(id, ct)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/receipts/{id:int}/post", (int id, PostReceiptRequest r, ReceiptService svc, CancellationToken ct) => svc.PostAsync(id, r.Mode, r.VolumeL15, r.MassKg, ct, r.SkipErp)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/returns/{id:int}/settle", (int id, SettleReturnRequest r, ReceiptService svc, CancellationToken ct) => svc.SettleReturnAsync(id, r.ReverseStock, r.RequeueOriginal, ct)).Need(Permissions.ReceiptsOperate);

        // ---------- Železnica: vagon cisterne ----------
        api.MapGet("/rail/{id:int}/summary", (int id, RailService rail) => rail.Summary(id));
        api.MapPost("/rail/{id:int}/weigh", (int id, WeighRequest r, RailService rail, CancellationToken ct) => rail.WeighAsync(id, r.SegmentNumber, r.Kind, r.Track, r.Place, r.ManualKg, ct)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/declared", (int id, DeclaredRequest r, RailService rail) => rail.SetDeclared(id, r.SegmentNumber, r.GrossKg, r.TareKg, r.NetKg, r.Density)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/density", (int id, DensityRequest r, RailService rail) => rail.SetLabDensity(id, r.Density15)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/start-loading", (int id, RailStartRequest r, RailService rail, CancellationToken ct) => rail.StartLoadingAsync(id, r.SegmentNumber, r.ArmId, ct)).Need(Permissions.LoadingOperate);
        api.MapPost("/rail/{id:int}/start-unloading", (int id, RailStartRequest r, RailService rail, IOperatorContext op, CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(r.OverrideReason) && !op.Has(Permissions.Override)) throw new TmsException("Premošćenje blokade zahteva posebno pravo (vođa smene).", 403);
            return rail.StartUnloadingAsync(id, r.SegmentNumber, r.ArmId, r.OverrideReason, ct);
        }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/final-measurement", (int id, RailService rail, CancellationToken ct) => rail.FinalMeasurementAsync(id, ct)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/claim", (int id, ClaimRequest r, RailService rail) => rail.SetClaim(id, r.SegmentNumber, r.Claim, r.MassKg, r.VolumeL15, r.Comment)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/rail/{id:int}/finalize", (int id, RailService rail, CancellationToken ct) => rail.FinalizeAsync(id, ct)).Need(Permissions.ReceiptsOperate);

        // ---------- Transfer iz rezervoara u rezervoar ----------
        api.MapGet("/transfers", (ITmsStore s) => s.Set<TankTransfer>().OrderByDescending(t => t.Id).Take(200).ToList());
        api.MapPost("/transfers", (TankTransfer t, TransferService svc) => { t.Id = 0; return svc.Save(t); }).Need(Permissions.ReceiptsOperate);
        api.MapPut("/transfers/{id:int}", (int id, TankTransfer t, TransferService svc) => { t.Id = id; Concurrency.Require(t.Version); return svc.Save(t); }).Need(Permissions.ReceiptsOperate);
        api.MapDelete("/transfers/{id:int}", (int id, TransferService svc) => { svc.Delete(id); return Results.NoContent(); }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/transfers/{id:int}/start", async (int id, OverrideRequest r, TransferService svc, IOperatorContext op, IServiceProvider sp, CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(r.OverrideReason) && !op.Has(Permissions.Override)) throw new TmsException("Premošćenje blokade zahteva posebno pravo (vođa smene).", 403);
            var t = await svc.StartAsync(id, r.OverrideReason, ct);
            // U simulaciji nema operatera koji pokreće pumpe u sistemu automatike, pa prepumpavanje kreće samo.
            if (modes.Ports["TankGauging"] == IntegrationMode.Simulation)
                sp.GetRequiredService<SimulatedPlant>().Pumps.Add(new PumpRun { SourceTankId = t.SourceTankId, DestinationTankId = t.DestinationTankId, Remaining = t.OrderedQuantity, Label = t.Number });
            return t;
        }).Need(Permissions.ReceiptsOperate);
        TankTransfer StopPump(TankTransfer t, IServiceProvider sp) { sp.GetRequiredService<SimulatedPlant>().Pumps.RemoveAll(p => p.Label == t.Number); return t; }
        api.MapPost("/transfers/{id:int}/stop", async (int id, TransferService svc, IServiceProvider sp, CancellationToken ct) => StopPump(await svc.StopAsync(id, ct), sp)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/transfers/{id:int}/manual", (int id, QuantityRequest r, TransferService svc, IServiceProvider sp) => StopPump(svc.Manual(id, r.Quantity), sp)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/transfers/{id:int}/cancel", (int id, TransferService svc, IServiceProvider sp) => StopPump(svc.Cancel(id), sp)).Need(Permissions.ReceiptsOperate);

        // ---------- Prijem aditiva iz IBC kontejnera ----------
        api.MapGet("/additive-receipts", (ITmsStore s) => s.Set<AdditiveReceipt>().OrderByDescending(r => r.Id).Take(200).ToList());
        api.MapPost("/additive-receipts", (AdditiveReceipt r, AdditiveReceiptService svc, CancellationToken ct) => svc.CreateAsync(r, ct)).Need(Permissions.ReceiptsOperate);
        api.MapPost("/additive-receipts/{id:int}/start", async (int id, AdditiveReceiptService svc, IServiceProvider sp, CancellationToken ct) =>
        {
            var r = await svc.StartAsync(id, ct);
            // U simulaciji nema operatera sa mobilnom pumpom, pa pretakanje iz IBC kontejnera kreće samo.
            if (modes.Ports["TankGauging"] == IntegrationMode.Simulation)
                sp.GetRequiredService<SimulatedPlant>().Pumps.Add(new PumpRun { DestinationTankId = r.TankId, Remaining = r.DeclaredVolumeL, Label = r.Number });
            return r;
        }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/additive-receipts/{id:int}/stop", async (int id, AdditiveReceiptService svc, IServiceProvider sp, CancellationToken ct) =>
        {
            var r = await svc.StopAsync(id, ct);
            sp.GetRequiredService<SimulatedPlant>().Pumps.RemoveAll(p => p.Label == r.Number);
            return r;
        }).Need(Permissions.ReceiptsOperate);
        api.MapPost("/additive-receipts/{id:int}/cancel", (int id, AdditiveReceiptService svc, IServiceProvider sp) =>
        {
            var r = svc.Cancel(id);
            sp.GetRequiredService<SimulatedPlant>().Pumps.RemoveAll(p => p.Label == r.Number);
            return r;
        }).Need(Permissions.ReceiptsOperate);

        // ---------- Zalihe ----------
        api.MapGet("/stock/tanks", (StockService svc, CancellationToken ct) => svc.OverviewAsync(ct));
        api.MapGet("/stock/sublots", (int? tankId, ITmsStore s) => s.Set<Sublot>().Where(x => tankId == null || x.TankId == tankId).OrderBy(x => x.TankId).ThenBy(x => x.CreatedUtc).ToList());
        api.MapPost("/stock/sublots/{id:int}/active", (int id, ActiveRequest r, StockService svc) => svc.SetActive(id, r.Active)).Need(Permissions.StockManage);
        api.MapPost("/stock/sublots/{id:int}/close", (int id, CloseSublotRequest r, StockService svc) => svc.Close(id, r.PartnerId, r.ProductId, r.Note)).Need(Permissions.StockManage);
        api.MapGet("/stock/unassigned", (StockService svc) => svc.PendingAssignment());
        api.MapPost("/stock/transactions/{id:int}/assign", (int id, AssignSublotRequest r, StockService svc) => svc.AssignSublot(id, r.MaterialId, r.SublotId)).Need(Permissions.StockManage);
        api.MapPost("/stock/reconcile/loss", (LossRequest r, StockService svc) => svc.ReconcileLoss(r.SublotId, r.Quantity, r.PartnerId, r.ProductId, r.Note)).Need(Permissions.StockManage);
        api.MapPost("/stock/reconcile/gain", (GainRequest r, StockService svc) => svc.ReconcileGain(r.TankId, r.Quantity, r.Note)).Need(Permissions.StockManage);
        api.MapGet("/stock/adjustments", (ITmsStore s) => s.Set<StockAdjustment>().OrderByDescending(a => a.Id).Take(200).ToList());

        // ---------- Merenja rezervoara kroz vreme ----------
        api.MapGet("/tanks/{id:int}/snapshots", (int id, DateTime? from, DateTime? to, TankSnapshotSource? source, int? take, TankHistoryService h) => h.Query(id, from, to, source, take ?? 500));
        api.MapPost("/tanks/{id:int}/snapshots", (int id, NoteRequest? r, TankHistoryService h, CancellationToken ct) => h.RecordAsync(id, TankSnapshotSource.Manual, r?.Note, ct)).Need(Permissions.StockManage);
        // Stanje svih rezervoara u zadatom trenutku (bez parametra: poslednje snimljeno).
        api.MapGet("/stock/snapshots", (DateTime? at, TankHistoryService h, TimeProvider clock) => h.At(at ?? clock.GetUtcNow().UtcDateTime));
        api.MapPost("/stock/snapshots", (NoteRequest? r, TankHistoryService h, CancellationToken ct) => h.RecordAllAsync(TankSnapshotSource.Manual, r?.Note, ct)).Need(Permissions.StockManage);

        // ---------- Istorija izmena (ko je šta i kada promenio) ----------
        api.MapGet("/audit", (string? entityType, int? entityId, int? userId, DateTime? from, DateTime? to, int? take, Audit audit, IOperatorContext op) =>
            audit.Query(entityType, entityId, userId, from, to, take ?? 200, op.Has(Permissions.UsersManage)));

        // ---------- Dokumenti, dnevnik, ERP ----------
        api.MapGet("/documents/{id:int}/html", (int id, ITmsStore s) =>
        {
            var d = s.Get<Document>(id);
            if (d.AttachmentId is { } file) return Results.Redirect($"/api/attachments/{file}/content");
            return Page(d);
        });
        api.MapGet("/log", (LogCategory? category, int? take, HttpContext ctx, ITmsStore s) => s.Set<LogEntry>().Where(l => category == null || l.Category == category).OrderByDescending(l => l.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToList().Select(l => Translated(l, ctx)).ToList());
        api.MapPost("/erp/loading-orders", (ErpLoadingOrder dto, ErpInboundService svc, CancellationToken ct) => svc.ImportLoadingAsync(dto, ct)).Need(Permissions.Erp);
        api.MapPost("/erp/receipt-orders", (ErpReceiptOrder dto, ErpInboundService svc, CancellationToken ct) => svc.ImportReceiptAsync(dto, ct)).Need(Permissions.Erp);
        api.MapGet("/erp/postings", (ITmsStore s) => s.Set<ErpPosting>().OrderByDescending(p => p.Id).Take(200).ToList());
        api.MapPost("/erp/postings/{id:int}/retry", (int id, ErpOutbox outbox) => outbox.Retry(id)).Need(Permissions.Erp);

        // ---------- Simulator (samo kada je bar jedan port u simulaciji) ----------
        if (!modes.AnySimulated) return;
        var sim = api.MapGroup("/sim");
        sim.MapGet("", (HttpContext ctx, SimulatedPlant p, ITmsStore s) => new
        {
            settings = p.Settings, events = p.Events.AsEnumerable().Reverse().Take(80).Select(e => e with { Device = Tr(e.Device, ctx)!, Text = Tr(e.Text, ctx)! }), erpMessages = p.ErpMessages.AsEnumerable().Reverse().Take(30),
            lights = s.Set<Bay>().OrderBy(b => b.Id).ToList().Select(b => new { bayId = b.Id, bay = b.Name, entry = p.Lights.GetValueOrDefault(b.Id, ("Red", "Red")).Item1, exit = p.Lights.GetValueOrDefault(b.Id, ("Red", "Red")).Item2 }),
            runs = p.Runs.Select(r => new { armId = r.Key, r.Value.Authorization.ArmName, r.Value.Authorization.Reference, target = r.Value.Target(p.Settings), loaded = r.Value.Loaded })
        });
        sim.MapPut("/settings", (SimulationSettings input, SimulatedPlant p) =>
        {
            if (input.FlowLitersPerSecond <= 0) throw new TmsException("Brzina točenja mora biti veća od nule.");
            p.Settings.FlowLitersPerSecond = input.FlowLitersPerSecond; p.Settings.TemperatureC = input.TemperatureC; p.Settings.ReceiptDeviationPercent = input.ReceiptDeviationPercent;
            p.Settings.TankDeviationPercent = input.TankDeviationPercent; p.Settings.ErpOnline = input.ErpOnline;
            return p.Settings;
        }).Need(Permissions.Simulator);
        sim.MapPost("/arms/{armId:int}/fault", (int armId, FaultRequest r, SimulatedPlant p) =>
        {
            if (!p.Runs.TryGetValue(armId, out var run)) throw new TmsException("Na toj ruci nema točenja u toku.", 409);
            run.MeasurementInvalid = r.InvalidMeasurement;
            if (string.IsNullOrWhiteSpace(r.Text)) run.StopRequested = true; else run.Fault = r.Text;
            return Results.NoContent();
        }).Need(Permissions.Simulator);
        sim.MapPost("/tanks/{tankId:int}/offset", (int tankId, OffsetRequest r, SimulatedPlant p, ITmsStore s) =>
        {
            s.Get<Tank>(tankId);
            p.TankVolumes[tankId] = p.TankVolumes.GetValueOrDefault(tankId) + r.DeltaL;
            return Results.NoContent();
        }).Need(Permissions.Simulator);
    }
}
