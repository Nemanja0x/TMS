using System.Globalization;
using Microsoft.Extensions.Options;
using Tms.Domain;
using Tms.Domain.Planning;

namespace Tms.Application;

/// <summary>Skuplja podatke za plan iz svih delova sistema u kopiju nad kojom se računa. Samo čita.</summary>
public class PlanBuilder
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly StockService _stock; private readonly QualityService _quality; private readonly TmsOptions _options;
    public PlanBuilder(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, StockService stock, QualityService quality, IOptions<TmsOptions> options) { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _stock = stock; _quality = quality; _options = options.Value; }

    public const int MaxHorizon = 60;
    public PlanningSettings Settings() => _store.Set<PlanningSettings>().OrderBy(s => s.Id).FirstOrDefault() ?? new PlanningSettings();
    public DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));

    /// <summary>Udeo svake robe u proizvodu; aditivi po doziranju, bez udela u zbiru.</summary>
    public static Dictionary<int, decimal> Shares(Product? p) => p is null ? new() : p.Components.GroupBy(c => c.MaterialId).ToDictionary(g => g.Key, g => g.Sum(c => c.IsAdditive ? c.DosageMlPerM3 / 1_000_000m : c.Percent / 100m));

    public PlanInput Build()
    {
        var now = _journal.Now; var s = Settings(); var zone = _terminal.Zone; var today = Today; DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone); DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(Local(utc));
        var rules = _store.Set<PlanningSupplyRule>().ToList().GroupBy(r => r.MaterialId).ToDictionary(g => g.Key, g => g.First()); var products = _store.Set<Product>().ToList().ToDictionary(p => p.Id, Shares);
        // Plan mora da gleda dalje od roka isporuke, inače bi rok za porudžbinu prošao pre nego što se manjak vidi.
        var horizon = Math.Clamp(Math.Max(s.HorizonDays, rules.Values.Select(r => (r.LeadDays ?? 0) + 7).DefaultIfEmpty(0).Max()), 14, MaxHorizon);
        var schedules = _store.Set<SlotSchedule>().Where(x => x.Active).ToList();
        var days = Enumerable.Range(0, horizon).Select(i =>
        {
            var day = today.AddDays(i); var date = day.ToDateTime(TimeOnly.MinValue); DateTime U(DateTime local) => TerminalService.ToUtc(local, zone); var open = schedules.Where(x => x.Days.Contains(day.DayOfWeek)).ToList();
            var start = U(date); var end = U(date.AddDays(1)); return open.Count == 0 ? new PlanDay(day, start, end, start, end) : new PlanDay(day, start, end, U(date.AddMinutes(open.Min(x => x.StartMinute))), U(date.AddMinutes(open.Max(x => x.EndMinute))));
        }).ToList(); var last = days[^1].EndUtc;

        // ----- Radovi po dozvoli i mešanja -----
        var closures = new List<PlanClosure>(); var off = _store.Set<EquipmentClosure>().Where(c => c.ReleasedUtc == null).ToList(); var changing = _store.Set<TankChangeover>().Where(c => c.Status == ChangeoverStatus.Open).Select(c => c.TankId).ToList().ToHashSet();
        foreach (var p in _store.Set<WorkPermit>().Where(p => p.Status == WorkPermitStatus.Approved || p.Status == WorkPermitStatus.Active || p.Status == WorkPermitStatus.Suspended).ToList())
        {
            // Odobrena dozvola zatvara mesto od početka važenja, a ona po kojoj se radi odmah. Kada važenje prođe, a dozvola nije zatvorena, kraj se ne zna.
            var started = p.Status != WorkPermitStatus.Approved || off.Any(c => c.Source == ClosureSource.Permit && c.SourceId == p.Id); if (!started && p.ValidToUtc <= now) continue;
            var begin = started || p.ValidFromUtc < now ? now : p.ValidFromUtc; if (begin >= last) continue; var end = p.ValidToUtc > now ? p.ValidToUtc : last;
            foreach (var place in p.Places.DistinctBy(x => (x.Kind, x.PlaceId))) closures.Add(new($"d{p.Id}:{place.Kind}{place.PlaceId}", PlanClosureKind.Permit, p.Id, place.Kind, place.PlaceId, begin, end, $"Dozvola {p.Number}", "/dozvole-za-rad", started));
        }
        // Oznaka „van rada“ koju drže samo dozvole prolazi sa njima; kvar, nalog za održavanje i promena robe nemaju poznat kraj.
        bool On(PlaceKind kind, int id, bool flag) => flag || off.Where(c => c.Kind == kind && c.PlaceId == id).ToList() is { Count: > 0 } mine && mine.All(c => c.Source == ClosureSource.Permit && c.WasOn) && !(kind == PlaceKind.Tank && changing.Contains(id));

        // ----- Rezervoari, ruke i ostrva -----
        var booked = _store.Set<Sublot>().Where(x => !x.Closed).Select(x => new { x.TankId, x.RemainingQuantity }).ToList().GroupBy(x => x.TankId).ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQuantity));
        var unassigned = _stock.PendingAssignment().SelectMany(t => t.Unassigned).GroupBy(u => u.TankId).ToDictionary(g => g.Key, g => g.Sum(u => u.Quantity));
        var tanks = _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(t => new PlanTank(t.Id, t.Name, t.MaterialId, t.OwnerId, t.CapacityL, Math.Max(0, booked.GetValueOrDefault(t.Id) - unassigned.GetValueOrDefault(t.Id)), On(PlaceKind.Tank, t.Id, t.InService), t.Commingled, _quality.TankState(t).CanLoad)).ToList();
        var bays = _store.Set<Bay>().Where(b => b.Kind == BayKind.TruckLoading || b.Kind == BayKind.RailLoading).ToList(); var truckBays = bays.Where(b => b.Kind == BayKind.TruckLoading).ToList(); var bayIds = truckBays.Select(b => b.Id).ToHashSet();
        var arms = _store.Set<Arm>().Where(a => a.ProductId != null).ToList().Where(a => bayIds.Contains(a.BayId)).Select(a => new PlanArm(a.Id, a.Name, a.BayId, a.Tanks.Select(t => t.TankId).ToList(), products.GetValueOrDefault(a.ProductId!.Value)?.Keys.ToList() ?? new(), On(PlaceKind.Arm, a.Id, a.Active) && a.ControllerActive && a.RecipeActive)).ToList();

        // ----- Šta je već poznato: nalozi, termini i porudžbine -----
        var known = new Dictionary<int, decimal[]>(); void Need(int? product, decimal litres, int day) { if (product is not { } p || litres <= 0 || !products.TryGetValue(p, out var parts)) return; foreach (var (m, share) in parts) (known.TryGetValue(m, out var k) ? k : known[m] = new decimal[horizon])[Math.Clamp(day, 0, horizon - 1)] += litres * share; }
        int At(DateTime utc) => LocalDay(utc).DayNumber - today.DayNumber;
        var appointments = _store.Set<Appointment>().Where(a => a.Status == AppointmentStatus.Booked && a.EndUtc >= now && a.StartUtc < last).OrderBy(a => a.StartUtc).ToList(); var slotOf = appointments.Where(a => a.ShipmentId is not null).GroupBy(a => a.ShipmentId!.Value).ToDictionary(g => g.Key, g => g.First());
        var shipments = _store.Set<Shipment>().Where(x => x.Status == ShipmentStatus.Created || x.Status == ShipmentStatus.InProgress || x.Status == ShipmentStatus.PartiallyLoaded || x.Status == ShipmentStatus.Loaded && (x.Type == ShipmentType.TruckReceipt || x.Type == ShipmentType.RailReceipt)).ToList().Where(x => x.ValidTo is null || x.ValidTo > now).ToList();
        var onShipments = new Dictionary<int, decimal>(); var moves = new List<PlanMove>(); var visits = new List<PlanVisit>(); decimal Left(Segment x) => Math.Max(0, x.OrderedQuantity - x.LoadedQuantity);
        foreach (var x in shipments)
        {
            DateTime? planned = slotOf.TryGetValue(x.Id, out var slot) ? slot.StartUtc : x.PlannedStart ?? x.ValidFrom; var begin = planned is { } at && at > now ? at : now; if (begin >= last) continue;
            foreach (var g in x.Originals()) if (g.OrderId is { } order) onShipments[order] = onShipments.GetValueOrDefault(order) + Left(g);
            if (x.Type is ShipmentType.TruckLoading or ShipmentType.RailLoading) foreach (var g in x.Originals()) Need(g.ProductId, Left(g), At(begin));
            if (x.Type is ShipmentType.TruckLoading or ShipmentType.Return) continue;
            var rail = x.Type is ShipmentType.RailLoading or ShipmentType.RailReceipt; var receipt = x.Type is ShipmentType.TruckReceipt or ShipmentType.RailReceipt; var end = slot?.EndUtc ?? (x.PlannedEnd is { } e && e > begin ? e : begin.AddHours(rail ? (double)s.RailHours : s.ServiceMinutes / 60d));
            var label = rail ? $"Voz {_dir.Registration(x)} ({x.Number})" : $"Istovar {_dir.Registration(x)} ({x.Number})"; var lane = rail ? "Vagon pretakalište" : "Istovar autocisterni"; var wagons = rail ? x.Originals().Select(g => g.WagonId).Distinct().Count() : 0;
            foreach (var group in x.Originals().SelectMany(g => receipt ? new[] { (Material: g.MaterialId ?? 0, Litres: g.OrderedQuantity, g.TankId, g.OrderId) } : (products.GetValueOrDefault(g.ProductId ?? 0) ?? new()).Select(p => (Material: p.Key, Litres: Left(g) * p.Value, g.TankId, g.OrderId)).ToArray()).Where(g => g.Material != 0 && g.Litres >= 1).GroupBy(g => g.Material))
                moves.Add(new($"{(rail ? "r" : "t")}{x.Id}:{group.Key}", rail ? PlanSource.Rail : PlanSource.Truck, x.Id, label, lane, receipt ? TransactionDirection.Receipt : TransactionDirection.Dispatch, group.Key, Owner(group.First().OrderId, group.Key), group.Sum(g => g.Litres), begin, end, rail ? "/vagoni" : $"/nalozi/{x.Id}") { TankId = receipt ? group.Select(g => g.TankId).FirstOrDefault(t => t is not null) : null, InDemand = !receipt, Wagons = wagons });
        }
        int Owner(int? order, int material) => _store.Find<Order>(order)?.StockOwnerId ?? tanks.FirstOrDefault(t => t.MaterialId == material)?.OwnerId ?? 0;
        foreach (var a in appointments)
        {
            var x = shipments.FirstOrDefault(y => y.Id == a.ShipmentId); var units = _dir.UnitsOf(a.VehicleId); var vehicle = x is not null ? _dir.Registration(x) : units.Count > 0 ? string.Join(" / ", units.Select(u => u.RegistrationNumber)) : _dir.Name<Company>(a.CarrierId);
            visits.Add(new(a.Id, a.Number, vehicle, a.StartUtc, a.EndUtc, x?.Type is null or ShipmentType.TruckLoading, x is null ? new List<int>() : x.Originals().SelectMany(g => products.GetValueOrDefault(g.ProductId ?? 0)?.Keys.ToArray() ?? Array.Empty<int>()).Distinct().ToList()));
        }
        var undated = new Dictionary<int, decimal>();
        foreach (var o in _store.Set<Order>().Where(o => (o.Status == OrderStatus.Created || o.Status == OrderStatus.InProgress) && !o.Contract && (o.SubType == TransportMode.Truck || o.SubType == TransportMode.Rail)).ToList())
        {
            if (o.ValidTo is { } until && until < now) continue; var density = (o.ProductId is null ? _store.Find<Material>(o.MaterialId)?.Density15 : _store.Find<Product>(o.ProductId)?.Density15) ?? 0;
            var left = Math.Max(0, o.Quantity - o.ProcessedQuantity); if (o.Uom == "kg") { if (density <= 0) continue; left = left / density * 1000m; }
            left -= onShipments.GetValueOrDefault(o.Id); if (left <= 0) continue;
            if (o.Type == OrderType.Purchase) { if (o.MaterialId is { } m) undated[m] = undated.GetValueOrDefault(m) + left; continue; }
            // Porudžbina bez dana utovara deli se ravnomerno do isteka, jer se ne zna kada će vozilo doći.
            int from = Math.Max(0, o.ValidFrom is { } f ? At(f) : 0), to = o.ValidTo is { } t ? At(t) : 13; if (from >= horizon) continue; for (var d = from; d <= Math.Min(Math.Max(from, to), horizon - 1); d++) Need(o.ProductId, left / (Math.Max(from, to) - from + 1), d);
        }

        // ----- Brodovi, cevovod i prepumpavanja -----
        var running = _store.Set<BulkMovement>().Where(m => m.Status == BulkStatus.InProgress || m.Status == BulkStatus.Completed).ToList().ToLookup(m => (m.Source, m.SourceId, m.Line)); decimal Done(BulkSource source, int id, int line) => running[(source, id, line)].Where(m => m.Status == BulkStatus.Completed).Sum(m => m.BookedL15 ?? 0); int? TankOf(BulkSource source, int id, int line) => running[(source, id, line)].FirstOrDefault(m => m.Status == BulkStatus.InProgress)?.TankId;
        foreach (var c in _store.Set<VesselCall>().Where(c => c.Status == VesselCallStatus.Announced || c.Status == VesselCallStatus.Accepted || c.Status == VesselCallStatus.Berthed).ToList())
        {
            var begin = c.BerthedUtc ?? (c.EtaUtc > now ? c.EtaUtc : now); if (begin >= last) continue; var end = begin.AddHours((double)c.PlannedHours); if (end < now.AddHours(1)) end = now.AddHours(1);
            foreach (var x in c.Cargo.Where(x => !x.Closed && x.NominatedL15 > Done(BulkSource.Vessel, c.Id, x.Line)))
                moves.Add(new($"v{c.Id}:{x.Line}", PlanSource.Vessel, c.Id, $"Brod {_dir.Name<Vessel>(c.VesselId)} ({c.Number})", _store.Find<Berth>(c.BerthId)?.Name ?? "Vez nije izabran", x.Direction, x.MaterialId, x.OwnerId, x.NominatedL15 - Done(BulkSource.Vessel, c.Id, x.Line), begin, end, "/pristan") { BerthId = c.BerthId, TankId = TankOf(BulkSource.Vessel, c.Id, x.Line) });
        }
        foreach (var line in _store.Set<Pipeline>().Where(p => p.Active && p.RateM3h > 0).ToList())
        {
            var batches = _store.Set<PipelineBatch>().Where(b => b.PipelineId == line.Id && (b.Status == BatchStatus.InProgress || b.Status == BatchStatus.Planned)).ToList(); DateTime? free = null;
            foreach (var b in batches.OrderBy(b => b.Status == BatchStatus.InProgress ? 0 : 1).ThenBy(b => b.Sequence))
            {
                var left = b.NominatedL15 - Done(BulkSource.Pipeline, b.Id, 0); if (left <= 0) continue; var begin = b.Status == BatchStatus.InProgress ? now : new[] { b.PlannedUtc, free ?? now, now }.Max(); if (begin >= last) break; var end = begin.AddHours((double)(left / 1000m / line.RateM3h)); free = end;
                moves.Add(new($"p{b.Id}", PlanSource.Pipeline, b.Id, $"Serija {b.Number} ({line.Name})", line.Name, b.Direction, b.MaterialId, b.OwnerId, left, begin, end, "/cevovod") { TankId = TankOf(BulkSource.Pipeline, b.Id, 0) ?? b.TankId, PlannedUtc = b.Status == BatchStatus.Planned ? b.PlannedUtc : null });
            }
        }
        foreach (var t in _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.Created || t.Status == TransferStatus.InProgress).ToList())
            moves.Add(new($"x{t.Id}", PlanSource.Transfer, t.Id, $"Transfer {t.Number}", "Prepumpavanje", TransactionDirection.Receipt, t.MaterialId, t.OwnerId, t.OrderedQuantity, now, now.AddHours(Math.Max(0.5, (double)(t.OrderedQuantity / 1000m / Math.Max(1, s.TransferM3h)))), "/zalihe") { FromTankId = t.SourceTankId, TankId = t.DestinationTankId });
        foreach (var b in _store.Set<BlendOrder>().Where(b => b.Status == BlendStatus.Approved || b.Status == BlendStatus.InProgress || b.Status == BlendStatus.Mixing).ToList())
        {
            // Nalog za mešanje nema zakazan početak, pa se odobren računa od sada, kao i transfer. Sastojci idu jedan za drugim.
            var at = now;
            if (b.Status != BlendStatus.Mixing) foreach (var c in b.Components.Where(c => c.ActualL15 is null && c.PlannedL15 > 0))
            {
                var end = at.AddHours((double)(c.PlannedL15 / 1000m / Math.Max(1, s.TransferM3h)));
                moves.Add(new($"m{b.Id}:{c.Line}", PlanSource.Blend, b.Id, $"Mešanje {b.Number}", "Mešanje", TransactionDirection.Receipt, c.MaterialId, c.OwnerId, c.PlannedL15, at, end, "/mesanje") { FromTankId = c.SourceTankId, TankId = b.TankId }); at = end;
            }
            var mixed = (b.Status == BlendStatus.Mixing ? b.PumpedUtc ?? now : at).AddMinutes(b.MixingMinutes); if (mixed > now) closures.Add(new($"m{b.Id}", PlanClosureKind.Blend, b.Id, PlaceKind.Tank, b.TankId, now, mixed, $"Mešanje {b.Number}", "/mesanje", b.Status != BlendStatus.Approved));
        }

        // ----- Prognoza -----
        var first = today.AddDays(-Math.Max(DemandForecaster.MinDays, s.HistoryDays)); var history = _store.Set<PlanningDemandDay>().Where(d => d.Day >= first && d.Day < today).ToList().GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.First()); var start = history.Count == 0 ? today : history.Keys.Min(); var length = today.DayNumber - start.DayNumber;
        var perMaterial = new Dictionary<int, decimal[]>(); var vehicles = new decimal[length];
        foreach (var (day, d) in history) { var i = day.DayNumber - start.DayNumber; vehicles[i] = d.Vehicles; foreach (var x in d.Lines) (perMaterial.TryGetValue(x.MaterialId, out var h) ? h : perMaterial[x.MaterialId] = new decimal[length])[i] += x.QuantityL; }
        var liquids = _store.Set<Material>().ToList().Where(m => m.Group is not (MaterialGroup.Additive or MaterialGroup.Marker)).Select(m => m.Id).ToHashSet(); var recent = history.Where(d => d.Key >= today.AddDays(-DemandForecaster.ProfileDays)).Select(d => d.Value).ToList(); var trips = recent.Sum(d => d.Vehicles); var shipped = recent.Sum(d => d.Lines.Where(l => liquids.Contains(l.MaterialId)).Sum(l => l.QuantityL));
        var done = Dispatched(days[0].StartUtc, now, products).Where(x => x.Utc >= days[0].StartUtc).SelectMany(x => x.Parts).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value));
        var names = _store.Set<Material>().ToList().ToDictionary(m => m.Id, m => m.Name); var goods = new List<PlanGoods>();
        foreach (var material in tanks.Select(t => t.MaterialId).Distinct())
        {
            var booking = known.GetValueOrDefault(material); if (booking is not null && done.TryGetValue(material, out var already)) { booking = booking.ToArray(); booking[0] += already; }      // danas: već otpremljeno i ono što još čeka
            var forecast = DemandForecaster.Run(perMaterial.GetValueOrDefault(material) ?? Array.Empty<decimal>(), today, horizon, booking); var rule = rules.GetValueOrDefault(material);
            if (forecast.Points.All(p => p.Expected <= 0) && forecast.DailyL <= 0 && tanks.Where(t => t.MaterialId == material).All(t => t.StockL <= 0) && moves.All(m => m.MaterialId != material && (m.Source != PlanSource.Blend || tanks.All(t => t.Id != m.TankId || t.MaterialId != material)))) continue;
            goods.Add(new(material, names.GetValueOrDefault(material) ?? "-", forecast, done.GetValueOrDefault(material), rule?.SafetyStockL ?? Math.Round(s.SafetyDays * forecast.DailyL), rule?.LeadDays, rule?.LotL, Math.Round(undated.GetValueOrDefault(material))));
        }
        var traffic = DemandForecaster.Run(vehicles, today, horizon);
        return new(now, days, goods, tanks, arms, truckBays.Select(b => new PlanBay(b.Id, b.Name, Math.Max(1, b.MaxVehicles), true)).ToList(), moves, visits)
        {
            Closures = closures, ServiceMinutes = Math.Max(1, s.ServiceMinutes), CoverDays = s.CoverDays, RailPlaces = _options.RailTrackPlaces.Sum(), Local = Local, LitersPerVehicle = trips > 0 && shipped > 0 ? shipped / trips : null,
            Vehicles = traffic.Basis == DemandBasis.None ? Array.Empty<decimal>() : traffic.Points.Select(p => p.Expected).ToList()
        };
    }

    /// <summary>Otprema kamionima i vagonima u periodu, po robi iz recepta. Brod i cevovod se ne broje: oni su u planu po najavi.</summary>
    public IEnumerable<(DateTime Utc, int ShipmentId, Dictionary<int, decimal> Parts)> Dispatched(DateTime fromUtc, DateTime toUtc, Dictionary<int, Dictionary<int, decimal>>? shares = null)
    {
        shares ??= _store.Set<Product>().ToList().ToDictionary(p => p.Id, Shares);
        // Čitaju se samo brojevi, a ne cele transakcije: godina dana istorije mora da stane u sekundu.
        foreach (var t in _store.Set<Transaction>().Where(t => t.Direction == TransactionDirection.Dispatch && !t.Reversed && t.ShipmentId != 0 && t.EndedUtc >= fromUtc && t.EndedUtc <= toUtc).Select(t => new { t.EndedUtc, t.ShipmentId, t.ProductId, t.MaterialId, t.NetVolumeL15 }).ToList())
            if (t.ProductId is { } p && shares.TryGetValue(p, out var parts)) yield return (t.EndedUtc, t.ShipmentId, parts.ToDictionary(x => x.Key, x => x.Value * t.NetVolumeL15));
            else if (t.MaterialId is { } m) yield return (t.EndedUtc, t.ShipmentId, new() { [m] = t.NetVolumeL15 });
    }
}
