using Microsoft.AspNetCore.Mvc;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;

namespace Tms.Api;

public record StatusRequest(ShipmentStatus Status);
public record EnqueueRequest(bool Priority);
public record ManualTransactionRequest(int SegmentNumber, int ArmId, decimal NetVolumeL15, decimal GrossVolumeL, decimal MassKg, decimal DensityKgM3, decimal TemperatureC, bool MeasurementValid = true);
public record CheckInRequest(string TagSerial);
public record ConfirmRequest(int ShipmentId, string? Pin);
public record MoveRequest(int Position);
public record AssignBayRequest(int BayId);
public record CardRequest(CardReader Reader, string TagSerial, int? BayId);
public record PlateRequest(string Registration);
public record BarrierRequest(CardReader Gate, string Reason);
public record StartLoadingRequest(int BayId, int CompartmentNo, int? ShipmentId);
public record AbortRequest(int ArmId, string Reason);
public record StartReceiptRequest(int SegmentNumber, int ArmId, int? TankId, string? OverrideReason);
public record WeightsRequest(decimal? GrossKg, decimal? TareKg, string? ShiftLeader, string? InternalNumber);
public record PostReceiptRequest(PostingMode Mode, decimal? VolumeL15, decimal? MassKg);
public record SettleReturnRequest(bool ReverseStock, bool RequeueOriginal);
public record ActiveRequest(bool Active);
public record CloseSublotRequest(int PartnerId, int? ProductId, string? Note);
public record AssignSublotRequest(int MaterialId, int SublotId);
public record LossRequest(int SublotId, decimal Quantity, int PartnerId, int? ProductId, string? Note);
public record GainRequest(int TankId, decimal Quantity, string? Note);
public record BlockRequest(bool Blocked, string? Reason);
public record FaultRequest(string? Text, bool InvalidMeasurement);
public record OffsetRequest(decimal DeltaL);

public static class Endpoints
{
    public static void MapTmsEndpoints(this WebApplication app, IntegrationModes modes)
    {
        var api = app.MapGroup("/api");

        // ---------- Sistem ----------
        api.MapGet("/system", (IEnumerable<EndpointDataSource> sources) => new
        {
            name = "Tank Management Service", version = "0.1.0",
            ports = modes.Ports.ToDictionary(p => p.Key, p => p.Value.ToString()), simulation = modes.AnySimulated,
            routes = sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText?.StartsWith("/api") == true)
                .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "GET" })} {e.RoutePattern.RawText}").OrderBy(x => x.Split(' ')[1]).ToList()
        });
        api.MapGet("/lookups", (ITmsStore s) => new
        {
            companies = s.Set<Company>().ToList(), materials = s.Set<Material>().ToList(), products = s.Set<Product>().ToList(), persons = s.Set<Person>().ToList(),
            transportUnits = s.Set<TransportUnit>().ToList(), vehicles = s.Set<Vehicle>().ToList(), tanks = s.Set<Tank>().ToList(), bays = s.Set<Bay>().ToList(), arms = s.Set<Arm>().ToList()
        });

        // ---------- Master podaci i oprema ----------
        Crud<Company>("companies", (m, e) => m.Save(e)); Crud<Material>("materials", (m, e) => m.Save(e)); Crud<Product>("products", (m, e) => m.Save(e));
        Crud<Person>("persons", (m, e) => m.Save(e)); Crud<TransportUnit>("transport-units", (m, e) => m.Save(e)); Crud<Vehicle>("vehicles", (m, e) => m.Save(e));
        Crud<Tank>("tanks", (m, e) => m.Save(e)); Crud<Bay>("bays", (m, e) => m.Save(e)); Crud<Arm>("arms", (m, e) => m.Save(e));
        api.MapPost("/transport-units/{id:int}/block", (int id, BlockRequest r, MasterDataService m) => m.SetBlocked(id, r.Blocked, r.Reason));

        void Crud<T>(string route, Func<MasterDataService, T, T> save) where T : Entity
        {
            api.MapGet($"/{route}", (ITmsStore s) => s.Set<T>().ToList());
            api.MapGet($"/{route}/{{id:int}}", (int id, ITmsStore s) => s.Get<T>(id));
            api.MapPost($"/{route}", (T e, MasterDataService m) => { e.Id = 0; return save(m, e); });
            api.MapPut($"/{route}/{{id:int}}", (int id, T e, MasterDataService m) => { e.Id = id; return save(m, e); });
            api.MapDelete($"/{route}/{{id:int}}", (int id, MasterDataService m) => { m.Delete<T>(id); return Results.NoContent(); });
        }

        // ---------- Porudžbine ----------
        api.MapGet("/orders", (OrderType? type, ITmsStore s) => s.Set<Order>().Where(o => type == null || o.Type == type).OrderByDescending(o => o.Id).ToList());
        api.MapPost("/orders", (Order o, OrderService svc) => { o.Id = 0; return svc.Save(o); });
        api.MapPut("/orders/{id:int}", (int id, Order o, OrderService svc) => { o.Id = id; return svc.Save(o); });
        api.MapDelete("/orders/{id:int}", (int id, OrderService svc) => { svc.Delete(id); return Results.NoContent(); });
        api.MapPost("/orders/{id:int}/loaded", (int id, OrderService svc) => svc.SetLoaded(id));

        // ---------- Nalozi ----------
        api.MapGet("/shipments", (ShipmentType? type, ITmsStore s, Tms.Application.Directory d) => s.Set<Shipment>().Where(x => type == null || x.Type == type).OrderByDescending(x => x.Id).ToList()
            .Select(x => new { shipment = x, registration = d.Registration(x), driver = d.Name<Person>(x.DriverId), carrier = d.Name<Company>(x.CarrierId) }));
        api.MapGet("/shipments/{id:int}", (int id, ITmsStore s, Tms.Application.Directory d, QueueService q) =>
        {
            var x = s.Get<Shipment>(id);
            return new
            {
                shipment = x, registration = d.Registration(x), driver = d.Name<Person>(x.DriverId), carrier = d.Name<Company>(x.CarrierId),
                transactions = s.Set<Transaction>().Where(t => t.ShipmentId == id).OrderBy(t => t.Id).ToList(),
                documents = s.Set<Document>().Where(doc => doc.ShipmentId == id).OrderBy(doc => doc.Id).ToList().Select(doc => new { doc.Id, doc.Type, doc.Title, doc.CreatedUtc, doc.Printed }),
                queue = q.OpenEntryFor(id), erp = s.Set<ErpPosting>().Where(p => p.ShipmentId == id).ToList(),
                controlQuantityL = x.StartMeasurement is not null && x.EndMeasurement is not null ? x.EndMeasurement.VolumeL - x.StartMeasurement.VolumeL : (decimal?)null,
                log = s.Set<LogEntry>().Where(l => l.ShipmentId == id).OrderByDescending(l => l.Id).Take(60).ToList()
            };
        });
        api.MapPost("/shipments", (Shipment x, ShipmentService svc) => svc.Create(x));
        api.MapPut("/shipments/{id:int}", (int id, Shipment x, ShipmentService svc) => { x.Id = id; return svc.Update(x); });
        api.MapDelete("/shipments/{id:int}", (int id, ShipmentService svc) => { svc.Delete(id); return Results.NoContent(); });
        api.MapPost("/shipments/{id:int}/status", (int id, StatusRequest r, ShipmentService svc, CancellationToken ct) => svc.SetStatusAsync(id, r.Status, ct));
        api.MapPost("/shipments/{id:int}/enqueue", (int id, EnqueueRequest r, QueueService q, CancellationToken ct) => q.EnqueueAsync(id, r.Priority, ct));
        api.MapPost("/shipments/{id:int}/manual-transaction", (int id, ManualTransactionRequest r, LoadingService l, CancellationToken ct) =>
            l.ManualAsync(id, r.SegmentNumber, r.ArmId, new ManualQuantity(r.NetVolumeL15, r.GrossVolumeL, r.MassKg, r.DensityKgM3, r.TemperatureC, r.MeasurementValid), ct));
        api.MapDelete("/transactions/{id:int}", (int id, ShipmentService svc) => svc.ReverseTransaction(id));

        // ---------- Čekaonica i red čekanja ----------
        api.MapPost("/kiosk/check-in", (CheckInRequest r, QueueService q) => q.CheckIn(r.TagSerial));
        api.MapPost("/kiosk/confirm", (ConfirmRequest r, QueueService q, CancellationToken ct) => q.ConfirmAsync(r.ShipmentId, r.Pin, ct));
        api.MapGet("/queue", async (QueueService q, ITmsStore s, Tms.Application.Directory d, IPresetController pc, CancellationToken ct) =>
        {
            var live = await pc.GetLiveStatusAsync(ct);
            return new
            {
                settings = q.Settings(),
                entries = q.Open().Select(e =>
                {
                    var x = s.Find<Shipment>(e.ShipmentId);
                    return new { entry = e, shipmentNumber = x?.Number, shipmentStatus = x?.Status.ToString(), registration = x is null ? "-" : d.Registration(x), bay = e.BayId is null ? null : d.Name<Bay>(e.BayId),
                        progress = q.Progress(e, live), plan = e.Plan.OrderBy(p => p.Sequence).ThenBy(p => p.CompartmentNo).Select(p => new { p.CompartmentNo, p.SegmentNumber, p.Sequence, arm = d.Name<Arm>(p.ArmId), p.ArmId }) };
                })
            };
        });
        api.MapGet("/queue/monitor", (QueueService q, CancellationToken ct) => q.DisplayAsync(ct));
        api.MapPut("/queue/settings", (QueueSettings input, QueueService q) => q.SaveSettings(input));
        api.MapDelete("/queue/{id:int}", async (int id, string? reason, QueueService q, CancellationToken ct) => { await q.RemoveAsync(id, reason, ct); return Results.NoContent(); });
        api.MapPost("/queue/{id:int}/move", async (int id, MoveRequest r, QueueService q, CancellationToken ct) => { await q.MoveAsync(id, r.Position, ct); return Results.NoContent(); });
        api.MapPost("/queue/{id:int}/release", async (int id, QueueService q, CancellationToken ct) => { await q.ReleaseSlotAsync(id, ct); return Results.NoContent(); });
        api.MapPost("/queue/{id:int}/assign", (int id, AssignBayRequest r, QueueService q, CancellationToken ct) => q.AssignManuallyAsync(id, r.BayId, ct));
        api.MapPost("/queue/dispatch", async (QueueService q, CancellationToken ct) => { await q.DispatchAsync(ct); return Results.NoContent(); });

        // ---------- Uređaji ----------
        api.MapPost("/devices/card", async (CardRequest r, FieldEventService f, CancellationToken ct) => new { message = await f.OnCardReadAsync(r.Reader, r.TagSerial, r.BayId, ct) });
        api.MapPost("/devices/plate", async (PlateRequest r, FieldEventService f, CancellationToken ct) => new { message = await f.OnPlateReadAsync(r.Registration, ct) });
        api.MapPost("/devices/barrier", async (BarrierRequest r, FieldEventService f, CancellationToken ct) => { await f.OpenBarrierRemotelyAsync(r.Gate, r.Reason, ct); return Results.NoContent(); });

        // ---------- Utovar ----------
        api.MapPost("/loading/start", (StartLoadingRequest r, LoadingService l, CancellationToken ct) => l.StartAsync(r.BayId, r.CompartmentNo, r.ShipmentId, ct));
        api.MapPost("/loading/abort", async (AbortRequest r, LoadingService l, CancellationToken ct) => { await l.AbortAsync(r.ArmId, r.Reason, ct); return Results.NoContent(); });
        api.MapGet("/loading/arms", async (ITmsStore s, IPresetController pc, CancellationToken ct) =>
        {
            var live = (await pc.GetLiveStatusAsync(ct)).ToDictionary(l => l.ArmId);
            var open = s.Set<MeterAuthorization>().Where(a => a.Open).ToList();
            return s.Set<Arm>().OrderBy(a => a.Id).ToList().Select(a => new { arm = a, live = live.GetValueOrDefault(a.Id), authorization = open.FirstOrDefault(o => o.ArmId == a.Id) });
        });

        // ---------- Prijem i povraćaj ----------
        api.MapPost("/receipts/{id:int}/start", (int id, StartReceiptRequest r, ReceiptService svc, CancellationToken ct) => svc.StartAsync(id, r.SegmentNumber, r.ArmId, r.TankId, r.OverrideReason, ct));
        api.MapPost("/receipts/{id:int}/details", (int id, WeightsRequest r, ReceiptService svc, ITmsStore s) =>
        {
            var x = svc.SetWeights(id, r.GrossKg, r.TareKg, r.ShiftLeader);
            if (!string.IsNullOrWhiteSpace(r.InternalNumber)) x.InternalNumber = r.InternalNumber;
            return x;
        });
        api.MapPost("/receipts/{id:int}/final-measurement", (int id, ReceiptService svc, CancellationToken ct) => svc.FinalMeasurementAsync(id, ct));
        api.MapPost("/receipts/{id:int}/post", (int id, PostReceiptRequest r, ReceiptService svc, CancellationToken ct) => svc.PostAsync(id, r.Mode, r.VolumeL15, r.MassKg, ct));
        api.MapPost("/returns/{id:int}/settle", (int id, SettleReturnRequest r, ReceiptService svc, CancellationToken ct) => svc.SettleReturnAsync(id, r.ReverseStock, r.RequeueOriginal, ct));

        // ---------- Zalihe ----------
        api.MapGet("/stock/tanks", (StockService svc, CancellationToken ct) => svc.OverviewAsync(ct));
        api.MapGet("/stock/sublots", (int? tankId, ITmsStore s) => s.Set<Sublot>().Where(x => tankId == null || x.TankId == tankId).OrderBy(x => x.TankId).ThenBy(x => x.CreatedUtc).ToList());
        api.MapPost("/stock/sublots/{id:int}/active", (int id, ActiveRequest r, StockService svc) => svc.SetActive(id, r.Active));
        api.MapPost("/stock/sublots/{id:int}/close", (int id, CloseSublotRequest r, StockService svc) => svc.Close(id, r.PartnerId, r.ProductId, r.Note));
        api.MapGet("/stock/unassigned", (ITmsStore s) => s.Set<Transaction>().ToList().Where(t => !t.Reversed && t.Unassigned.Count > 0));
        api.MapPost("/stock/transactions/{id:int}/assign", (int id, AssignSublotRequest r, StockService svc) => svc.AssignSublot(id, r.MaterialId, r.SublotId));
        api.MapPost("/stock/reconcile/loss", (LossRequest r, StockService svc) => svc.ReconcileLoss(r.SublotId, r.Quantity, r.PartnerId, r.ProductId, r.Note));
        api.MapPost("/stock/reconcile/gain", (GainRequest r, StockService svc) => svc.ReconcileGain(r.TankId, r.Quantity, r.Note));
        api.MapGet("/stock/adjustments", (ITmsStore s) => s.Set<StockAdjustment>().OrderByDescending(a => a.Id).ToList());

        // ---------- Dokumenti, dnevnik, ERP ----------
        api.MapGet("/documents/{id:int}/html", (int id, ITmsStore s) =>
        {
            var d = s.Get<Document>(id);
            const string css = "body{font:14px/1.45 system-ui,sans-serif;margin:32px;color:#111}h1{font-size:20px;border-bottom:2px solid #111;padding-bottom:8px}table{border-collapse:collapse;margin:12px 0}" +
                               ".kv th{text-align:left;padding:3px 18px 3px 0;font-weight:600;vertical-align:top}.kv td{padding:3px 0}.grid th,.grid td{border:1px solid #999;padding:5px 10px;text-align:left}.foot{color:#666;font-size:12px;margin-top:24px}";
            return Results.Content($"<!doctype html><html lang=\"sr\"><head><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(d.Title)}</title><style>{css}</style></head><body>{d.Html}</body></html>", "text/html; charset=utf-8");
        });
        api.MapGet("/log", (LogCategory? category, int? take, ITmsStore s) => s.Set<LogEntry>().Where(l => category == null || l.Category == category).OrderByDescending(l => l.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToList());
        api.MapPost("/erp/loading-orders", (ErpLoadingOrder dto, ErpInboundService svc, CancellationToken ct) => svc.ImportLoadingAsync(dto, ct));
        api.MapPost("/erp/receipt-orders", (ErpReceiptOrder dto, ErpInboundService svc, CancellationToken ct) => svc.ImportReceiptAsync(dto, ct));
        api.MapGet("/erp/postings", (ITmsStore s) => s.Set<ErpPosting>().OrderByDescending(p => p.Id).ToList());
        api.MapPost("/erp/postings/{id:int}/retry", (int id, ErpOutbox outbox, CancellationToken ct) => outbox.RetryAsync(id, ct));

        // ---------- Simulator (samo kada je bar jedan port u simulaciji) ----------
        if (!modes.AnySimulated) return;
        var sim = api.MapGroup("/sim");
        sim.MapGet("", (SimulatedPlant p, ITmsStore s) => new
        {
            settings = p.Settings, events = p.Events.AsEnumerable().Reverse().Take(80), erpMessages = p.ErpMessages.AsEnumerable().Reverse().Take(30),
            lights = s.Set<Bay>().ToList().Select(b => new { bayId = b.Id, bay = b.Name, entry = p.Lights.GetValueOrDefault(b.Id, ("Red", "Red")).Item1, exit = p.Lights.GetValueOrDefault(b.Id, ("Red", "Red")).Item2 }),
            runs = p.Runs.Select(r => new { armId = r.Key, r.Value.Authorization.ArmName, r.Value.Authorization.Reference, target = r.Value.Target(p.Settings), loaded = r.Value.Loaded })
        });
        sim.MapPut("/settings", (SimulationSettings input, SimulatedPlant p) =>
        {
            if (input.FlowLitersPerSecond <= 0) throw new TmsException("Brzina točenja mora biti veća od nule.");
            p.Settings.FlowLitersPerSecond = input.FlowLitersPerSecond; p.Settings.TemperatureC = input.TemperatureC; p.Settings.ReceiptDeviationPercent = input.ReceiptDeviationPercent;
            p.Settings.TankDeviationPercent = input.TankDeviationPercent; p.Settings.ErpOnline = input.ErpOnline;
            return p.Settings;
        });
        sim.MapPost("/arms/{armId:int}/fault", (int armId, FaultRequest r, SimulatedPlant p) =>
        {
            if (!p.Runs.TryGetValue(armId, out var run)) throw new TmsException("Na toj ruci nema točenja u toku.", 409);
            run.MeasurementInvalid = r.InvalidMeasurement;
            if (string.IsNullOrWhiteSpace(r.Text)) run.StopRequested = true; else run.Fault = r.Text;
            return Results.NoContent();
        });
        sim.MapPost("/tanks/{tankId:int}/offset", (int tankId, OffsetRequest r, SimulatedPlant p, ITmsStore s) =>
        {
            s.Get<Tank>(tankId);
            p.TankVolumes[tankId] = p.TankVolumes.GetValueOrDefault(tankId) + r.DeltaL;
            return Results.NoContent();
        });
    }
}
