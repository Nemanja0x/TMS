using Microsoft.Extensions.Options;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record RailWagonRow(int SegmentNumber, int Sequence, string Wagon, string? Position, decimal OrderedL15, decimal? DeclaredGrossKg, decimal? DeclaredTareKg, decimal? DeclaredNetKg,
    decimal? WeighedGrossKg, decimal? WeighedTareKg, decimal? WeighedNetKg, decimal? WeighedVolumeL15, decimal MeteredL15, ClaimKind Claim, string? ClaimComment, decimal? PostMassKg, decimal? PostVolumeL15, string Status);
public record RailSummary(IReadOnlyList<RailWagonRow> Wagons, decimal? Density15, string DensitySource, decimal MeteredTotalL15, decimal? TankControlL, decimal? WeighedNetTotalKg, decimal? WeighedVolumeTotalL15,
    decimal? PostMassTotalKg, decimal? PostVolumeTotalL15, bool AllWeighed, decimal DeclaredTotalL15, decimal? DeclaredTotalKg, decimal AllowedL15, decimal? AllowedKg, Deviation Meter, Deviation Scale,
    decimal? TankDensityBefore, decimal? TankDensityAfterComputed);

public record RailWagonSpot(int ShipmentId, string Shipment, bool Loading, int SegmentNumber, string Wagon, string Goods, decimal QuantityL15, string Status);
public record RailPlace(int Place, RailWagonSpot? Wagon);
public record RailTrack(int Track, List<RailPlace> Places);
/// <param name="Waiting">Vagoni na otvorenim nalozima koji još nemaju mesto.</param>
public record RailBoard(List<RailTrack> Tracks, List<RailWagonSpot> Waiting);

/// <summary>
/// Utovar i istovar vagon cisterni (3.7.2, Dodatak A 5.2). Fiskalna količina je razlika vaganja na železničkoj vagi;
/// merenje preko računara protoka i mere rezervoara su kontrolne.
/// </summary>
public class RailService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly IPresetController _controller; private readonly ITankGauging _gauging;
    private readonly IRailScale _scale; private readonly ShipmentService _shipments; private readonly StockService _stock; private readonly DocumentService _documents; private readonly ErpOutbox _erp;
    private readonly OrderService _orders; private readonly ISimulationHooks _hooks; private readonly TmsOptions _options; private readonly TankHistoryService _history;
    private readonly QualityService _quality; private readonly LiftingService _lifting; private readonly OwnershipService _ownership; private readonly MeterService _meters;
    private readonly OutboundService _outbound;
    private readonly ExciseService _excise;
    public RailService(ITmsStore store, Journal journal, Directory dir, IPresetController controller, ITankGauging gauging, IRailScale scale, ShipmentService shipments, StockService stock,
        DocumentService documents, ErpOutbox erp, OrderService orders, ISimulationHooks hooks, IOptions<TmsOptions> options, TankHistoryService history, QualityService quality, LiftingService lifting, OwnershipService ownership, MeterService meters, OutboundService outbound, ExciseService excise)
    { _excise = excise; _outbound = outbound; _meters = meters; _store = store; _journal = journal; _dir = dir; _controller = controller; _gauging = gauging; _scale = scale; _shipments = shipments; _stock = stock; _documents = documents; _erp = erp; _orders = orders; _hooks = hooks; _options = options.Value; _history = history; _quality = quality; _lifting = lifting; _ownership = ownership; }

    private static TankMeasurement M(TankReading r) => new() { AtUtc = r.AtUtc, LevelMm = r.LevelMm, TemperatureC = r.TemperatureC, Density15 = r.Density15, VolumeL = r.VolumeL };
    private Shipment Rail(int id)
    {
        var s = _store.Get<Shipment>(id);
        if (s.Type is not (ShipmentType.RailLoading or ShipmentType.RailReceipt)) throw new TmsException("Nalog nije železnički.");
        return s;
    }
    private static Segment Wagon(Shipment s, int segmentNumber) => s.Originals().FirstOrDefault(x => x.Number == segmentNumber) ?? throw new TmsException("Segment (vagon) ne postoji na nalogu.");
    private string Reg(Segment seg) => _store.Find<TransportUnit>(seg.WagonId)?.RegistrationNumber ?? $"#{seg.WagonId}";

    /// <summary>Kreira železnički nalog; u simulaciji javlja postrojenju da su stigli puni vagoni.</summary>
    public Shipment Create(Shipment input)
    {
        var s = _shipments.Create(input);
        if (s.Type == ShipmentType.RailReceipt) AnnounceArrival(s);
        return s;
    }
    private void AnnounceArrival(Shipment s)
    {
        foreach (var seg in s.Originals().Where(x => x.WagonId is not null))
        {
            var density = seg.DeclaredDensity ?? _store.Find<Material>(seg.MaterialId)?.Density15 ?? 0;
            _hooks.LoadedWagonArrived(seg.WagonId!.Value, seg.DeclaredMassKg ?? Math.Round(seg.OrderedQuantity * density / 1000m, 0));
        }
    }

    /// <summary>Deklarisani podaci po vagonu; po uputstvu se mogu uneti i posle vaganja.</summary>
    public Shipment SetDeclared(int shipmentId, int segmentNumber, decimal? grossKg, decimal? tareKg, decimal? netKg, decimal? density)
    {
        var s = Rail(shipmentId);
        if (s.Status == ShipmentStatus.Processed) throw TmsException.Conflict("Nalog je obrađen.");
        var seg = Wagon(s, segmentNumber);
        if (grossKg is not null && tareKg is not null && tareKg >= grossKg) throw new TmsException("Deklarisana tara mora biti manja od bruto mase.");
        seg.DeclaredGrossKg = grossKg; seg.DeclaredTareKg = tareKg; seg.DeclaredDensity = density;
        seg.DeclaredMassKg = netKg ?? (grossKg is not null && tareKg is not null ? grossKg - tareKg : seg.DeclaredMassKg);
        return s;
    }

    public Shipment SetLabDensity(int shipmentId, decimal? density15)
    {
        var s = Rail(shipmentId);
        if (s.Status == ShipmentStatus.Processed) throw TmsException.Conflict("Nalog je obrađen.");
        if (density15 is <= 0 or > 2000) throw new TmsException("Gustina nije u očekivanom opsegu (kg/m3).");
        s.LabDensity15 = density15;
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: uneta laboratorijska gustina {density15:0.0} kg/m3.", s.Id);
        return s;
    }

    /// <summary>Vaganje vagona na železničkoj vagi. Kod utovara: tara pre, bruto posle. Kod istovara: bruto pre, tara posle.</summary>
    public async Task<Shipment> WeighAsync(int shipmentId, int segmentNumber, WeighingKind kind, int? track, int? place, decimal? manualKg, CancellationToken ct = default)
    {
        var s = Rail(shipmentId);
        if (s.Status is ShipmentStatus.Processed or ShipmentStatus.Cancelled) throw TmsException.Conflict($"Nalog je u statusu {s.Status}.");
        var seg = Wagon(s, segmentNumber);
        var wagon = _store.Find<TransportUnit>(seg.WagonId) ?? throw new TmsException("Segment nema vagon.");
        var first = s.Type == ShipmentType.RailLoading ? WeighingKind.Tare : WeighingKind.Gross;
        if (kind == first)
        {
            if (seg.Status != SegmentStatus.Pending) throw TmsException.Conflict($"Početno vaganje vagona {wagon.RegistrationNumber} mora biti pre {(s.Type == ShipmentType.RailLoading ? "utovara" : "istovara")}.");
            if (track is not null || place is not null) SetPosition(s, seg, track, place);
        }
        else if (seg.Status != SegmentStatus.Done) throw TmsException.Conflict($"Završno vaganje vagona {wagon.RegistrationNumber} je moguće tek posle {(s.Type == ShipmentType.RailLoading ? "utovara" : "istovara")}.");
        if (manualKg is <= 0) throw new TmsException("Masa mora biti veća od nule.");
        var kg = manualKg ?? await _scale.ReadAsync(wagon, ct);
        if (kind == WeighingKind.Tare) seg.WeighedTareKg = kg; else seg.WeighedGrossKg = kg;
        if (seg.WeighedGrossKg is not null && seg.WeighedTareKg is not null && seg.WeighedGrossKg <= seg.WeighedTareKg)
        {
            if (kind == WeighingKind.Tare) seg.WeighedTareKg = null; else seg.WeighedGrossKg = null;
            throw TmsException.Conflict($"Vagon {wagon.RegistrationNumber}: izmerena bruto masa nije veća od tare; vaganje nije prihvaćeno.");
        }
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: vagon {wagon.RegistrationNumber}, {(kind == WeighingKind.Tare ? "tara" : "bruto")} {kg:0} kg{(manualKg is null ? "" : " (ručni unos)")}.", s.Id);
        return s;
    }

    private void SetPosition(Shipment s, Segment seg, int? track, int? place)
    {
        var places = _options.RailTrackPlaces;
        if (track is null || place is null || track < 1 || track > places.Length || place < 1 || place > places[track.Value - 1])
            throw new TmsException($"Pozicija nije ispravna. Koloseci: {string.Join(", ", places.Select((p, i) => $"{i + 1} (mesta 1-{p})"))}.");
        if (s.Originals().Any(x => x.Number != seg.Number && x.Track == track && x.Place == place && x.Status != SegmentStatus.Done)) throw TmsException.Conflict($"Na poziciji {track}/{place} je već drugi vagon sa ovog naloga.");
        if (Occupied(s.Id).FirstOrDefault(x => x.Segment.Track == track && x.Segment.Place == place) is { Shipment: not null } other) throw TmsException.Conflict($"Na poziciji {track}/{place} stoji vagon {Reg(other.Segment)} sa naloga {other.Shipment.Number}.");
        seg.Track = track; seg.Place = place;
    }

    // ---------- Raspored vagona ----------
    /// <summary>Vagoni koji zauzimaju mesto: postavljeni su, a nalog još nije proknjižen.</summary>
    private List<(Shipment Shipment, Segment Segment)> Occupied(int? exceptShipmentId = null) => _store.Set<Shipment>()
        .Where(s => (s.Type == ShipmentType.RailLoading || s.Type == ShipmentType.RailReceipt) && s.Status != ShipmentStatus.Processed && s.Status != ShipmentStatus.Cancelled && s.Id != exceptShipmentId).ToList()
        .SelectMany(s => s.Originals().Where(x => x.Track is not null && !Gone(x)).Select(x => (s, x))).ToList();
    /// <summary>Vagon sa oba vaganja je gotov i mesto je slobodno za sledeći.</summary>
    private static bool Gone(Segment x) => x.Status == SegmentStatus.Done && x.WeighedGrossKg is not null && x.WeighedTareKg is not null;

    public RailBoard Board()
    {
        var open = _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.RailLoading || s.Type == ShipmentType.RailReceipt) && s.Status != ShipmentStatus.Processed && s.Status != ShipmentStatus.Cancelled).OrderBy(s => s.Id).ToList();
        RailWagonSpot Spot(Shipment s, Segment x) => new(s.Id, s.Number, s.Type == ShipmentType.RailLoading, x.Number, Reg(x), x.ProductId is not null ? _dir.Name<Product>(x.ProductId) : _dir.Name<Material>(x.MaterialId), x.OrderedQuantity, x.Status.ToString());
        var placed = Occupied().ToDictionary(o => (o.Segment.Track!.Value, o.Segment.Place!.Value), o => Spot(o.Shipment, o.Segment));
        return new RailBoard(_options.RailTrackPlaces.Select((places, t) => new RailTrack(t + 1, Enumerable.Range(1, places).Select(p => new RailPlace(p, placed.GetValueOrDefault((t + 1, p)))).ToList())).ToList(),
            open.SelectMany(s => s.Originals().Where(x => x.Track is null && x.Status == SegmentStatus.Pending).OrderBy(x => x.CompartmentNo).Select(x => Spot(s, x))).ToList());
    }

    /// <summary>Postavlja vagon na mesto pre nego što stigne na vagu, ili ga sa mesta sklanja.</summary>
    public RailBoard Place(int shipmentId, int segmentNumber, int? track, int? place)
    {
        var s = Rail(shipmentId); var seg = Wagon(s, segmentNumber);
        if (seg.Status != SegmentStatus.Pending) throw TmsException.Conflict($"Pretakanje vagona {Reg(seg)} je počelo; mesto se više ne menja.");
        if (track is null && place is null) { seg.Track = null; seg.Place = null; } else SetPosition(s, seg, track, place);
        _journal.Write(LogCategory.Workflow, track is null ? $"Nalog {s.Number}: vagon {Reg(seg)} je sklonjen sa mesta." : $"Nalog {s.Number}: vagon {Reg(seg)} je na mestu {track}/{place}.", s.Id);
        return Board();
    }

    /// <summary>
    /// Raspoređuje vagone naloga po slobodnim mestima redom kojim stoje u kompoziciji. Traži kolosek na koji staje najviše vagona
    /// zaredom, da se kompozicija što manje rastavlja; vagoni za koje nema mesta ostaju za sledeću postavu.
    /// </summary>
    public RailBoard Arrange(int shipmentId)
    {
        var s = Rail(shipmentId); if (s.Status is ShipmentStatus.Processed or ShipmentStatus.Cancelled) throw TmsException.Conflict($"Nalog je u statusu {s.Status}.");
        var taken = Occupied().Select(o => (o.Segment.Track!.Value, o.Segment.Place!.Value)).ToHashSet(); var waiting = new Queue<Segment>(s.Originals().Where(x => x.Track is null && x.Status == SegmentStatus.Pending).OrderBy(x => x.CompartmentNo));
        var runs = new List<List<(int Track, int Place)>>();
        for (var t = 1; t <= _options.RailTrackPlaces.Length; t++)
        {
            var run = new List<(int, int)>();
            for (var p = 1; p <= _options.RailTrackPlaces[t - 1] + 1; p++) { if (p <= _options.RailTrackPlaces[t - 1] && !taken.Contains((t, p))) { run.Add((t, p)); continue; } if (run.Count > 0) runs.Add(run); run = new(); }
        }
        var count = waiting.Count; if (count == 0) throw TmsException.Conflict("Svi vagoni naloga već imaju mesto.");
        while (waiting.Count > 0 && runs.Count > 0)
        {
            // Najkraći niz u koji staje sve što je ostalo; ako takvog nema, najduži.
            var run = runs.Where(r => r.Count >= waiting.Count).MinBy(r => r.Count) ?? runs.MaxBy(r => r.Count)!; runs.Remove(run);
            foreach (var (t, p) in run) { if (waiting.Count == 0) break; var x = waiting.Dequeue(); x.Track = t; x.Place = p; }
        }
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: raspoređeno {count - waiting.Count} od {count} vagona.", s.Id);
        return Board();
    }

    /// <summary>Utovar jednog vagona: operater zadaje segment (vagon), računar protoka preuzima količinu sa naloga.</summary>
    public async Task<MeterAuthorization> StartLoadingAsync(int shipmentId, int segmentNumber, int armId, CancellationToken ct = default)
    {
        var s = Rail(shipmentId);
        if (s.Type != ShipmentType.RailLoading) throw new TmsException("Nalog nije nalog za utovar vagona.");
        if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.InProgress or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict($"Utovar nije moguć u statusu {s.Status}.");
        var seg = Wagon(s, segmentNumber);
        if (seg.Status is SegmentStatus.Done or SegmentStatus.Active) throw TmsException.Conflict($"Vagon {Reg(seg)} je već utovaren ili je utovar u toku.");
        if (seg.WeighedTareKg is null) throw TmsException.Conflict($"Vagon {Reg(seg)} nema izmerenu taru; vaganje prethodi utovaru.");
        if (seg.Track is null) throw TmsException.Conflict($"Vagonu {Reg(seg)} nije upisana pozicija utovarnog mesta.");
        var arm = _store.Get<Arm>(armId);
        if (_store.Get<Bay>(arm.BayId).Kind != BayKind.RailLoading) throw new TmsException($"{arm.Name} nije utovarna ruka vagon pretakališta.");
        var product = _store.Get<Product>(seg.ProductId!.Value);
        if (arm.ProductId != product.Id || !arm.Active || !arm.RecipeActive || !arm.ControllerActive) throw TmsException.Conflict($"Ruka {arm.Name} trenutno ne može da toči {product.Name}.");
        _meters.EnsureUsable(arm);
        if (_store.Set<MeterAuthorization>().Any(a => a.Open && a.ArmId == arm.Id)) throw TmsException.Conflict($"Merna grupa {arm.Name} je zauzeta; vagoni se toče jedan po jedan.");
        if (s.Status == ShipmentStatus.Created) _lifting.Ensure(s.Id);
        CargoGate.Ensure(_store, s, seg, product);
        var shares = new List<TankShare>();
        foreach (var c in product.Components)
        {
            var assignment = arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId) ?? throw TmsException.Conflict($"Ruka {arm.Name}: nije dodeljen rezervoar za {_dir.Name<Material>(c.MaterialId)}; utovar nije dozvoljen.");
            var tank = _store.Get<Tank>(assignment.TankId);
            if (tank.MaterialId != c.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži robu koja nije ista kao na nalogu.");
            if (!tank.InService) throw TmsException.Conflict($"Rezervoar {tank.Name} nije u radu.");
            _quality.EnsureReleased(tank);
            _ownership.EnsureInTank(s, seg, tank, c);
            if (_store.Set<MeterAuthorization>().Any(a => a.Open && a.Direction == TransactionDirection.Receipt && a.TankId == tank.Id)) throw TmsException.Conflict($"U rezervoar {tank.Name} je u toku prijem; istovremena otprema nije dozvoljena.");
            BulkService.EnsureNoReceipt(_store, tank); TankGuard.EnsureAllowed(_store, tank);
            shares.Add(new TankShare(tank.Id, c.IsAdditive ? c.DosageMlPerM3 / 1_000_000m : c.Percent / 100m));
        }
        var preset = seg.OrderedQuantity - seg.LoadedQuantity;
        var mainTank = _store.Get<Tank>(shares[0].TankId);
        var start = s.StartMeasurement ?? M(await _history.MeasureAsync(mainTank, $"Početne mere, nalog {s.Number}", ct));
        var auth = new MeterAuthorization { Reference = $"{s.Number}-{seg.Number}-{Guid.NewGuid().ToString("N")[..6]}", ShipmentId = s.Id, SegmentNumber = seg.Number, ArmId = arm.Id,
            Direction = TransactionDirection.Dispatch, TankIds = shares.Select(x => x.TankId).ToList(), PresetQuantity = preset, StartedUtc = _journal.Now };
        await _controller.AuthorizeAsync(new LoadAuthorization(auth.Reference, arm.Id, arm.Name, product.RecipeNumber, TransactionDirection.Dispatch, preset, preset, product.Density15, shares, new[] { seg.WagonId!.Value }), ct);
        _store.Add(auth);
        s.StartMeasurement = start; s.MeasuredTankId = mainTank.Id;
        seg.Status = SegmentStatus.Active; seg.ArmId = arm.Id; s.Status = ShipmentStatus.InProgress;
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: pokrenut utovar vagona {Reg(seg)} (segment {seg.Number}) na {arm.Name}, {preset:0} L15.", s.Id);
        return auth;
    }

    /// <summary>Istovar cele kompozicije odjednom preko kontrolnog (zbirnog) segmenta.</summary>
    public async Task<MeterAuthorization> StartUnloadingAsync(int shipmentId, int controlSegmentNumber, int armId, string? overrideReason, CancellationToken ct = default)
    {
        var s = Rail(shipmentId);
        if (s.Type != ShipmentType.RailReceipt) throw new TmsException("Nalog nije nalog za istovar vagona.");
        if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded or ShipmentStatus.InProgress)) throw TmsException.Conflict($"Istovar nije moguć u statusu {s.Status}.");
        if (string.IsNullOrWhiteSpace(s.InternalNumber)) throw new TmsException("Pre istovara se mora uneti broj prijema.");
        var control = s.Segments.FirstOrDefault(x => x.IsControl && x.Number == controlSegmentNumber) ?? throw new TmsException("Zadaje se broj zbirnog (kontrolnog) segmenta.");
        if (control.Status is SegmentStatus.Done or SegmentStatus.Active) throw TmsException.Conflict("Zbirni segment je već istovaren ili je istovar u toku.");
        var wagons = s.Originals().Where(x => x.ControlNumber == control.Number).ToList();
        var notWeighed = wagons.Where(x => x.WeighedGrossKg is null).Select(Reg).ToList();
        if (notWeighed.Count > 0) throw new TmsException("Bruto vaganje prethodi istovaru.", 409, notWeighed.Select(r => $"Vagon {r} nije izvagan."));
        var tank = _store.Find<Tank>(control.TankId) ?? throw new TmsException("Prijemni rezervoar je obavezan.");
        if (tank.MaterialId != control.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži {_dir.Name<Material>(tank.MaterialId)}; prijem robe {_dir.Name<Material>(control.MaterialId)} nije dozvoljen (mešanje robe).");
        if (!tank.InService) throw TmsException.Conflict($"Rezervoar {tank.Name} nije u radu."); TankGuard.EnsureAllowed(_store, tank);
        var arm = _store.Get<Arm>(armId);
        if (_store.Get<Bay>(arm.BayId).Kind != BayKind.RailUnloading) throw new TmsException($"{arm.Name} nije merna grupa za istovar vagona.");
        if (arm.MaterialId is not null && arm.MaterialId != control.MaterialId) throw TmsException.Conflict($"Merna grupa {arm.Name} nije predviđena za ovu robu.");
        _meters.EnsureUsable(arm);
        var open = _store.Set<MeterAuthorization>().Where(a => a.Open).ToList();
        if (open.Any(a => a.ArmId == arm.Id)) throw TmsException.Conflict($"Merna grupa {arm.Name} je zauzeta.");
        if (open.Any(a => a.Direction == TransactionDirection.Receipt && a.TankId == tank.Id)) throw TmsException.Conflict($"U rezervoar {tank.Name} je već u toku drugi prijem.");
        if (open.Any(a => a.Direction == TransactionDirection.Dispatch && a.TankIds.Contains(tank.Id)))
        {
            if (string.IsNullOrWhiteSpace(overrideReason)) throw new TmsException($"Iz rezervoara {tank.Name} je u toku otprema; istovremeni prijem je blokiran. Operater može premostiti blokadu uz navođenje razloga.", 409, new[] { "OVERRIDE_REQUIRED" });
            _journal.Write(LogCategory.Override, $"Premošćena blokada istovremenog prijema i otpreme za rezervoar {tank.Name}. Razlog: {overrideReason}", s.Id);
        }
        var start = s.StartMeasurement ?? M(await _history.MeasureAsync(tank, $"Početne mere, nalog {s.Number}", ct));
        var preset = Math.Round(control.OrderedQuantity * (1 + _options.RailReceiptAllowancePercent / 100m), 0);
        var material = _store.Get<Material>(control.MaterialId!.Value);
        var auth = new MeterAuthorization { Reference = $"{s.Number}-{control.Number}-{Guid.NewGuid().ToString("N")[..6]}", ShipmentId = s.Id, SegmentNumber = control.Number, ArmId = arm.Id,
            Direction = TransactionDirection.Receipt, TankId = tank.Id, PresetQuantity = preset, StartedUtc = _journal.Now };
        await _controller.AuthorizeAsync(new LoadAuthorization(auth.Reference, arm.Id, arm.Name, 0, TransactionDirection.Receipt, preset, control.OrderedQuantity, s.LabDensity15 ?? material.Density15,
            new[] { new TankShare(tank.Id, 1m) }, wagons.Select(w => w.WagonId!.Value).ToList()), ct);
        _store.Add(auth);
        s.StartMeasurement = start; s.MeasuredTankId = tank.Id; control.Status = SegmentStatus.Active; control.ArmId = arm.Id; s.Status = ShipmentStatus.InProgress;
        foreach (var w in wagons) w.Status = SegmentStatus.Active;
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: pokrenut istovar {wagons.Count} vagona (zbirni segment {control.Number}) u rezervoar {tank.Name}; zadato {preset:0} L15 (zbir {control.OrderedQuantity:0} + {_options.RailReceiptAllowancePercent:0.#} %).", s.Id);
        return auth;
    }

    /// <summary>Merni listić sa vagon pretakališta: kontrolno merenje, zalihe se knjiže tek po vagi.</summary>
    public Task CompleteAsync(MeterAuthorization auth, MeterTicket ticket, CancellationToken ct = default)
    {
        auth.Open = false;
        var s = _store.Get<Shipment>(auth.ShipmentId);
        var seg = s.Segments.First(x => x.Number == auth.SegmentNumber);
        _store.Add(new Transaction
        {
            Reference = ticket.Reference, ShipmentId = s.Id, SegmentNumber = seg.Number, Direction = auth.Direction, ArmId = auth.ArmId, TankId = auth.TankId ?? auth.TankIds.FirstOrDefault(), ProductId = seg.ProductId, MaterialId = seg.MaterialId,
            PresetQuantity = auth.PresetQuantity, GrossVolumeL = ticket.GrossVolumeL, NetVolumeL15 = ticket.NetVolumeL15, MassKg = ticket.MassKg, DensityKgM3 = ticket.DensityKgM3, TemperatureC = ticket.TemperatureC,
            StartedUtc = ticket.StartedUtc, EndedUtc = ticket.EndedUtc, CompletedNormally = ticket.CompletedNormally, MeasurementValid = ticket.MeasurementValid, FaultText = ticket.FaultText
        });
        seg.LoadedQuantity += ticket.NetVolumeL15; seg.LoadedGrossL += ticket.GrossVolumeL; seg.LoadedMassKg += ticket.MassKg;
        var done = ticket.CompletedNormally && (s.Type == ShipmentType.RailReceipt || seg.LoadedQuantity >= seg.OrderedQuantity - _options.CompletionToleranceL);
        seg.Status = done ? SegmentStatus.Done : SegmentStatus.Partial;
        if (seg.IsControl) foreach (var w in s.Originals().Where(x => x.ControlNumber == seg.Number)) w.Status = seg.Status;      // bez raspodele po vagonima
        if (!ticket.CompletedNormally && ticket.FaultText is not null) { s.Status = ShipmentStatus.Error; s.ErrorText = ticket.FaultText; }
        else if (!_store.Set<MeterAuthorization>().Any(a => a.Open && a.ShipmentId == s.Id)) s.Status = ShipmentStateMachine.AfterTransaction(s);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: segment {seg.Number}, merilo {ticket.NetVolumeL15:0} L15 (kontrolno){(ticket.CompletedNormally ? "" : " - prekinuto")}.", s.Id);
        return Task.CompletedTask;
    }

    public async Task<Shipment> FinalMeasurementAsync(int shipmentId, CancellationToken ct = default)
    {
        var s = Rail(shipmentId);
        var tank = _store.Find<Tank>(s.MeasuredTankId) ?? throw TmsException.Conflict("Završne mere se uzimaju posle početka pretakanja.");
        s.EndMeasurement = M(await _history.MeasureAsync(tank, $"Završne mere, nalog {s.Number}", ct));
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: preuzete završne mere rezervoara {tank.Name}.", s.Id);
        return s;
    }

    /// <summary>Reklamacija po vagonu: VSPO menja masu i zapreminu za knjiženje i beleži vrstu i komentar (ostaju u arhivi, ne idu u ERP).</summary>
    public Shipment SetClaim(int shipmentId, int segmentNumber, ClaimKind claim, decimal? massKg, decimal? volumeL15, string? comment)
    {
        var s = Rail(shipmentId);
        if (s.Type != ShipmentType.RailReceipt) throw new TmsException("Reklamacija se vodi na nalogu za istovar vagona.");
        if (s.Status == ShipmentStatus.Processed) throw TmsException.Conflict("Nalog je već proknjižen.");
        var seg = Wagon(s, segmentNumber);
        if (claim == ClaimKind.None) { seg.Claim = ClaimKind.None; seg.ClaimComment = null; seg.BookedMassKg = null; seg.BookedVolumeL15 = null; }
        else
        {
            if (massKg is null or <= 0 || volumeL15 is null or <= 0) throw new TmsException("Kod reklamacije se unose masa i zapremina na 15 °C za knjiženje.");
            seg.Claim = claim; seg.ClaimComment = comment; seg.BookedMassKg = massKg; seg.BookedVolumeL15 = volumeL15;
        }
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: vagon {Reg(seg)} - {(claim == ClaimKind.None ? "bez reklamacije" : claim == ClaimKind.Theft ? "reklamacija: otuđenje" : "reklamacija prema isporučiocu")}.", s.Id);
        return s;
    }

    private (decimal? Density, string Source) Density(Shipment s)
    {
        if (s.LabDensity15 is { } lab) return (lab, "laboratorija");
        if (s.Type == ShipmentType.RailLoading) return (_store.Find<Product>(s.Originals().First().ProductId)?.Density15, "proizvod (master podaci)");
        var declared = s.Originals().Select(x => x.DeclaredDensity).FirstOrDefault(d => d is not null);
        return declared is not null ? (declared, "deklarisana") : (_store.Find<Material>(s.Originals().First().MaterialId)?.Density15, "materijal (master podaci)");
    }

    /// <summary>Pregled sva tri merenja i količina koje će biti poslate u ERP.</summary>
    public RailSummary Summary(int shipmentId)
    {
        var s = Rail(shipmentId);
        var (density, source) = Density(s);
        var rows = s.Originals().OrderBy(x => x.CompartmentNo).Select(x =>
        {
            decimal? net = x.WeighedGrossKg is not null && x.WeighedTareKg is not null ? x.WeighedGrossKg - x.WeighedTareKg : null;
            decimal? volume = net is > 0 && density is > 0 ? RailWeighing.VolumeL15(net.Value, x.DeclaredDensity is not null && s.LabDensity15 is null && s.Type == ShipmentType.RailReceipt ? x.DeclaredDensity.Value : density.Value) : null;
            // Istovar: bez reklamacije idu deklarisani podaci, sa reklamacijom izmenjeni. Utovar: uvek po vagi.
            decimal? postMass = s.Type == ShipmentType.RailLoading ? net : x.Claim == ClaimKind.None ? x.DeclaredMassKg : x.BookedMassKg;
            decimal? postVolume = s.Type == ShipmentType.RailLoading ? volume : x.Claim == ClaimKind.None ? x.OrderedQuantity : x.BookedVolumeL15;
            return new RailWagonRow(x.Number, x.CompartmentNo, Reg(x), x.Track is null ? null : $"{x.Track}/{x.Place}", x.OrderedQuantity, x.DeclaredGrossKg, x.DeclaredTareKg, x.DeclaredMassKg,
                x.WeighedGrossKg, x.WeighedTareKg, net, volume, x.LoadedQuantity, x.Claim, x.ClaimComment, postMass, postVolume, x.Status.ToString());
        }).ToList();
        var metered = s.Loadable().Sum(x => x.LoadedQuantity);
        decimal? control = s.StartMeasurement is not null && s.EndMeasurement is not null ? Math.Abs(s.EndMeasurement.VolumeL - s.StartMeasurement.VolumeL) : null;
        var all = rows.Count > 0 && rows.All(r => r.WeighedNetKg is > 0);
        // Poređenje sa deklarisanim (izveštaj "Obračun zaprimljene količine"): merni skid i vaga.
        var declaredL = rows.Sum(r => r.OrderedL15);
        decimal? declaredKg = s.Type == ShipmentType.RailReceipt && rows.All(r => r.DeclaredNetKg is not null) ? rows.Sum(r => r.DeclaredNetKg) : null;
        var allowed = _options.AllowedDeviationPercent;
        var meteredKg = s.Loadable().Sum(x => x.LoadedMassKg);
        var meter = DeviationCheck.Compare(declaredL, declaredKg, metered > 0 ? metered : null, metered > 0 ? meteredKg : null, allowed);
        decimal? scaleKg = all ? rows.Sum(r => r.WeighedNetKg) : null, scaleL = all ? rows.Sum(r => r.WeighedVolumeL15) : null;
        var scale = DeviationCheck.Compare(declaredL, declaredKg, scaleL, scaleKg, allowed);
        decimal? before = s.StartMeasurement?.Density15 is > 0 ? s.StartMeasurement.Density15 : null, after = null;
        if (s.Type == ShipmentType.RailReceipt && before is not null && scaleKg is not null && scaleL is not null && s.StartMeasurement!.VolumeL + scaleL > 0)
            after = Math.Round((s.StartMeasurement.VolumeL * before.Value / 1000m + scaleKg.Value) / (s.StartMeasurement.VolumeL + scaleL.Value) * 1000m, 1);
        return new RailSummary(rows, density, source, metered, control, scaleKg, scaleL,
            rows.All(r => r.PostMassKg is not null) ? rows.Sum(r => r.PostMassKg) : null, rows.All(r => r.PostVolumeL15 is not null) ? rows.Sum(r => r.PostVolumeL15) : null, all,
            declaredL, declaredKg, DeviationCheck.Allowed(declaredL, allowed), declaredKg is null ? null : DeviationCheck.Allowed(declaredKg.Value, allowed), meter, scale, before, after);
    }

    /// <summary>Obračun i knjiženje: zalihe po vagi, zapisnik sa sva tri merenja, slanje u ERP.</summary>
    public async Task<Shipment> FinalizeAsync(int shipmentId, CancellationToken ct = default)
    {
        var s = Rail(shipmentId);
        if (s.Status != ShipmentStatus.Loaded) throw TmsException.Conflict("Obračun je moguć kada je pretakanje završeno (status Utovareno).");
        var summary = Summary(shipmentId);
        if (!summary.AllWeighed) throw TmsException.Conflict("Svi vagoni moraju imati bruto i taru pre obračuna.");
        if (summary.Density15 is null or <= 0) throw TmsException.Conflict("Gustina na 15 °C nije poznata; unesite laboratorijsku gustinu.");
        var txs = _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList();
        foreach (var row in summary.Wagons)
        {
            var seg = s.Segments.First(x => x.Number == row.SegmentNumber);
            if (s.Type == ShipmentType.RailLoading)
            {
                seg.BookedMassKg = row.WeighedNetKg; seg.BookedVolumeL15 = row.WeighedVolumeL15;
                var tx = txs.LastOrDefault(t => t.SegmentNumber == seg.Number) ?? throw TmsException.Conflict($"Vagon {row.Wagon} nema transakciju utovara.");
                _stock.ApplyDispatch(tx, _store.Get<Product>(seg.ProductId!.Value), _store.Get<Arm>(tx.ArmId!.Value), new[] { (_store.Find<Order>(seg.OrderId)?.StockOwnerId, row.WeighedVolumeL15 ?? 0) });
            }
            else
            {
                if (row.PostMassKg is null || row.PostVolumeL15 is null) throw TmsException.Conflict($"Vagon {row.Wagon}: nedostaju deklarisani podaci (masa i zapremina) za knjiženje.");
                var tank = _store.Get<Tank>(seg.TankId!.Value);
                _stock.CreateSublot(tank, row.WeighedVolumeL15!.Value, $"Prijem {s.Number}, vagon {row.Wagon}", null, _store.Find<Order>(seg.OrderId)?.StockOwnerId, SublotKind.Receipt, s.Id);      // svaki vagon je zaseban zapis na skladištu
                if (seg.Claim == ClaimKind.None) { seg.BookedMassKg = row.PostMassKg; seg.BookedVolumeL15 = row.PostVolumeL15; }
            }
        }
        s.BookedMassKg = summary.PostMassTotalKg; s.BookedVolumeL15 = summary.PostVolumeTotalL15; s.Status = ShipmentStatus.Processed;
        s.Posting = s.Originals().Any(x => x.Claim != ClaimKind.None) ? PostingMode.Claim : PostingMode.Declared;
        foreach (var id in s.Originals().Select(x => x.OrderId).Distinct()) _orders.Recalculate(id);
        _excise.OnCompleted(s);
        var report = _documents.RailReport(s, Summary(shipmentId));
        _documents.Print(new[] { report });
        _outbound.Shipment(NotificationKind.ShipmentCompleted, s);
        var post = s.Type == ShipmentType.RailLoading || s.Originals().Select(x => _store.Find<Order>(x.OrderId)).Any(o => o is { InternalProcurement: true });
        if (post)
            await _erp.PostAsync(s.Type == ShipmentType.RailLoading ? "RailGoodsIssue" : "RailGoodsReceipt", s, new
            {
                shipmentNumber = s.Number, externalId = s.ExternalId, internalNumber = s.InternalNumber, density15 = summary.Density15,
                totalMassKg = summary.PostMassTotalKg, totalVolumeL15 = summary.PostVolumeTotalL15,
                wagons = summary.Wagons.Select(w => new { wagon = w.Wagon, segment = w.SegmentNumber, massKg = w.PostMassKg, volumeL15 = w.PostVolumeL15 })      // vrsta reklamacije i komentar ne idu u ERP
            }, ct);
        else _journal.Write(LogCategory.Erp, $"Nalog {s.Number}: nije interna nabavka, prijem se ne knjiži u ERP.", s.Id);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: obračun po vagi završen, {summary.WeighedNetTotalKg:0} kg / {summary.WeighedVolumeTotalL15:0} L15.", s.Id);
        return s;
    }
}
