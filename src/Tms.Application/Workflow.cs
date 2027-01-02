using Microsoft.Extensions.Options;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record ManualQuantity(decimal NetVolumeL15, decimal GrossVolumeL, decimal MassKg, decimal DensityKgM3, decimal TemperatureC, bool MeasurementValid = true, DateTime? StartedUtc = null, DateTime? EndedUtc = null, bool Final = false);

/// <summary>Utovar autocisterne na ostrvu (procedura utovara, koraci 05-07).</summary>
public class LoadingService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly IPresetController _controller;
    private readonly IFieldDevices _devices; private readonly QueueService _queue; private readonly ShipmentService _shipments; private readonly StockService _stock;
    private readonly DocumentService _documents; private readonly TmsOptions _options; private readonly QualityService _quality; private readonly OwnershipService _ownership; private readonly MeterService _meters;
    private readonly CredentialService _credentials; private readonly ExciseService _excise;
    public LoadingService(ITmsStore store, Journal journal, Directory dir, IPresetController controller, IFieldDevices devices, QueueService queue,
        ShipmentService shipments, StockService stock, DocumentService documents, IOptions<TmsOptions> options, QualityService quality, OwnershipService ownership, MeterService meters, CredentialService credentials, ExciseService excise)
    { _credentials = credentials; _excise = excise; _meters = meters; _store = store; _journal = journal; _dir = dir; _controller = controller; _devices = devices; _queue = queue; _shipments = shipments; _stock = stock; _documents = documents; _options = options.Value; _quality = quality; _ownership = ownership; }

    /// <summary>Vozač na računaru protoka bira komoru; TMS proverava uslove i odobrava točenje.</summary>
    public async Task<MeterAuthorization> StartAsync(int bayId, int compartmentNo, int? shipmentId, CancellationToken ct = default)
    {
        var bay = _store.Get<Bay>(bayId);
        var atBay = _queue.Open().Where(e => e.BayId == bayId && e.Status is QueueStatus.AtBay or QueueStatus.Loading && (shipmentId is null || e.ShipmentId == shipmentId)).ToList();
        if (atBay.Count == 0) throw TmsException.Conflict($"Na ostrvu {bay.Name} nema identifikovanog vozila.");
        if (atBay.Count > 1) throw TmsException.Conflict("Na ostrvu je više vozila; navedite nalog.");
        var entry = atBay[0];
        var s = _store.Get<Shipment>(entry.ShipmentId);
        if (s.Status is ShipmentStatus.Error) throw TmsException.Conflict($"Nalog je u statusu Greška: {s.ErrorText}");
        var seg = s.Loadable().FirstOrDefault(x => x.CompartmentNo == compartmentNo) ?? throw new TmsException($"Komora {compartmentNo} nije na nalogu {s.Number}.");
        if (seg.Status == SegmentStatus.Done) throw TmsException.Conflict($"Komora {compartmentNo} je već utovarena.");
        if (_store.Set<MeterAuthorization>().Any(a => a.Open && a.ShipmentId == s.Id && a.SegmentNumber == seg.Number)) throw TmsException.Conflict($"Utovar komore {compartmentNo} je već u toku.");
        var plan = entry.Plan.FirstOrDefault(p => p.SegmentNumber == seg.Number) ?? throw TmsException.Conflict("Segmentu nije dodeljena utakačka ruka.");
        var arm = _store.Get<Arm>(plan.ArmId);
        if (_store.Set<MeterAuthorization>().Any(a => a.Open && a.ArmId == arm.Id)) throw TmsException.Conflict($"Utakačka ruka {arm.Name} je zauzeta.");
        var product = _store.Get<Product>(seg.ProductId!.Value);
        if (arm.ProductId != product.Id || !arm.Active || !arm.RecipeActive || !arm.ControllerActive) throw TmsException.Conflict($"Utakačka ruka {arm.Name} trenutno ne može da toči {product.Name}.");
        _meters.EnsureUsable(arm);

        _credentials.EnsureChecked(s); _queue.EnsureUnattended(s);
        CargoGate.Ensure(_store, s, seg, product);
        // Dodela rezervoara je obavezna za svaku komponentu; roba u rezervoaru mora biti ista kao komponenta.
        var shares = new List<TankShare>();
        foreach (var c in product.Components)
        {
            var assignment = arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId)
                ?? throw TmsException.Conflict($"Ruka {arm.Name}: nije dodeljen rezervoar za {_dir.Name<Material>(c.MaterialId)}; utovar nije dozvoljen.");
            var tank = _store.Get<Tank>(assignment.TankId);
            if (tank.MaterialId != c.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži robu koja nije ista kao na nalogu.");
            if (!tank.InService) throw TmsException.Conflict($"Rezervoar {tank.Name} nije u radu.");
            _quality.EnsureReleased(tank); TankGuard.EnsureAllowed(_store, tank);
            _ownership.EnsureInTank(s, seg, tank, c);
            if (_store.Set<MeterAuthorization>().Any(a => a.Open && a.Direction == TransactionDirection.Receipt && a.TankId == tank.Id))
                throw TmsException.Conflict($"U rezervoar {tank.Name} je u toku prijem; istovremena otprema nije dozvoljena.");
            BulkService.EnsureNoReceipt(_store, tank);
            shares.Add(new TankShare(tank.Id, c.IsAdditive ? c.DosageMlPerM3 / 1_000_000m : c.Percent / 100m));
        }
        var preset = seg.OrderedQuantity - seg.LoadedQuantity;
        if (preset <= 0) throw TmsException.Conflict("Na segmentu nema preostale količine.");
        var auth = new MeterAuthorization
        {
            Reference = $"{s.Number}-{seg.Number}-{Guid.NewGuid().ToString("N")[..6]}", ShipmentId = s.Id, SegmentNumber = seg.Number, ArmId = arm.Id,
            Direction = TransactionDirection.Dispatch, TankIds = shares.Select(x => x.TankId).ToList(), PresetQuantity = preset, StartedUtc = _journal.Now
        };
        // Prvo računar protoka: ako odobrenje ne prođe, stanje naloga ostaje netaknuto.
        await _controller.AuthorizeAsync(new LoadAuthorization(auth.Reference, arm.Id, arm.Name, product.RecipeNumber, TransactionDirection.Dispatch, preset, preset, product.Density15, shares), ct);
        _store.Add(auth);
        seg.Status = SegmentStatus.Active; seg.ArmId = arm.Id;
        s.Status = ShipmentStatus.InProgress; entry.Status = QueueStatus.Loading;
        await _devices.SetTrafficLightAsync(bay, LightPosition.Entry, LightColor.Red, ct);
        await _devices.SetTrafficLightAsync(bay, LightPosition.Exit, LightColor.Red, ct);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: odobren utovar komore {compartmentNo} na ruci {arm.Name}, {preset:0} L15, recept {product.RecipeNumber}.", s.Id);
        return auth;
    }

    /// <summary>Obrada mernog listića za otpremu.</summary>
    public async Task CompleteAsync(MeterAuthorization auth, MeterTicket ticket, bool manual, CancellationToken ct = default, bool final = false)
    {
        auth.Open = false;
        var s = _store.Get<Shipment>(auth.ShipmentId);
        var seg = s.Segments.First(x => x.Number == auth.SegmentNumber);
        var arm = _store.Get<Arm>(auth.ArmId);
        var product = _store.Get<Product>(seg.ProductId!.Value);
        var tx = _store.Add(new Transaction
        {
            Reference = ticket.Reference, ShipmentId = s.Id, SegmentNumber = seg.Number, Direction = TransactionDirection.Dispatch, ArmId = arm.Id, ProductId = product.Id,
            PresetQuantity = auth.PresetQuantity, GrossVolumeL = ticket.GrossVolumeL, NetVolumeL15 = ticket.NetVolumeL15, MassKg = ticket.MassKg, DensityKgM3 = ticket.DensityKgM3,
            TemperatureC = ticket.TemperatureC, StartedUtc = ticket.StartedUtc, EndedUtc = ticket.EndedUtc, CompletedNormally = ticket.CompletedNormally,
            MeasurementValid = ticket.MeasurementValid, Manual = manual, FaultText = ticket.FaultText
        });
        // Naknadno unet listić je konačan: kamion je otišao, pa se manjak ne dotače.
        var done = final || ticket.CompletedNormally && seg.LoadedQuantity + ticket.NetVolumeL15 >= seg.OrderedQuantity - _options.CompletionToleranceL;
        // Komora sa više naloga: svaki nalog dobija svoj deo ovog točenja, pa se i zaliha skida vlasniku tog naloga.
        var originals = seg.IsControl ? s.Segments.Where(x => x.ControlNumber == seg.Number).ToList() : new List<Segment> { seg };
        var before = originals.Select(x => x.LoadedQuantity).ToList();
        _shipments.ApplyQuantity(s, seg, ticket.NetVolumeL15, ticket.GrossVolumeL, ticket.MassKg, done);
        if (ticket.NetVolumeL15 > 0) _stock.ApplyDispatch(tx, product, arm, originals.Select((x, i) => (_store.Find<Order>(x.OrderId)?.StockOwnerId, x.LoadedQuantity - before[i])).ToList());
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: komora {seg.CompartmentNo}, utočeno {ticket.NetVolumeL15:0.#} L15{(ticket.MeasurementValid ? "" : " (merenje NEVALIDNO)")}{(ticket.CompletedNormally ? "" : " - prekinuto")}.", s.Id);

        var entry = _queue.OpenEntryFor(s.Id);
        var stillRunning = _store.Set<MeterAuthorization>().Any(a => a.Open && a.ShipmentId == s.Id);
        if (!ticket.CompletedNormally && ticket.FaultText is not null)
        {
            s.Status = ShipmentStatus.Error; s.ErrorText = ticket.FaultText;
            _journal.Write(LogCategory.Workflow, $"Nalog {s.Number} prešao u status Greška: {ticket.FaultText}", s.Id);
        }
        else if (s.Status != ShipmentStatus.Error && !stillRunning) s.Status = ShipmentStateMachine.AfterTransaction(s);

        if (s.Status == ShipmentStatus.Loaded)
        {
            _excise.OnCompleted(s);
            var docs = _documents.DeliveryDocuments(s);
            _journal.Write(LogCategory.Workflow, $"Nalog {s.Number} je utovaren; pripremljeno dokumenata: {docs.Count}.", s.Id);
            if (entry is not null)
            {
                entry.Status = QueueStatus.Loaded;
                await _devices.SetTrafficLightAsync(_store.Get<Bay>(entry.BayId!.Value), LightPosition.Exit, LightColor.Green, ct);
                await _queue.SignalAsync(entry, NextCallSignal.ShipmentLoaded, ct);
            }
        }
        else if (entry is not null && !stillRunning && entry.Status == QueueStatus.Loading) { entry.Status = QueueStatus.AtBay; await _queue.RefreshDisplayAsync(ct); }
    }

    /// <summary>Ručni unos transakcije od strane ovlašćenog operatera (3.6).</summary>
    public async Task<Shipment> ManualAsync(int shipmentId, int segmentNumber, int armId, ManualQuantity q, CancellationToken ct = default)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type != ShipmentType.TruckLoading) throw new TmsException("Ručni unos otpreme važi samo za naloge za utovar.");
        if (s.Status is ShipmentStatus.Processed or ShipmentStatus.Cancelled) throw TmsException.Conflict($"Nalog je u statusu {s.Status}.");
        var seg = s.Loadable().FirstOrDefault(x => x.Number == segmentNumber) ?? throw new TmsException("Segment ne postoji ili nije točiv (koristite kontrolni segment).");
        Guard.Positive(q.NetVolumeL15, "Zapremina L15");
        var arm = _store.Get<Arm>(armId);
        if (arm.ProductId != seg.ProductId) throw new TmsException($"Ruka {arm.Name} ne toči proizvod sa segmenta.");
        var now = _journal.Now;
        var auth = _store.Add(new MeterAuthorization { Reference = $"{s.Number}-{seg.Number}-RUCNO-{Guid.NewGuid().ToString("N")[..4]}", ShipmentId = s.Id, SegmentNumber = seg.Number, ArmId = arm.Id,
            Direction = TransactionDirection.Dispatch, PresetQuantity = seg.OrderedQuantity - seg.LoadedQuantity, StartedUtc = q.StartedUtc ?? now });
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: ručni unos transakcije za segment {seg.Number}.", s.Id);
        await CompleteAsync(auth, new MeterTicket(auth.Reference, arm.Id, q.GrossVolumeL, q.NetVolumeL15, q.MassKg, q.DensityKgM3, q.TemperatureC, q.StartedUtc ?? now, q.EndedUtc ?? now, true, q.MeasurementValid, null), true, ct, q.Final);
        return s;
    }

    /// <summary>Operater prekida točenje na ruci.</summary>
    public async Task AbortAsync(int armId, string reason, CancellationToken ct = default)
    {
        var arm = _store.Get<Arm>(armId);
        _journal.Write(LogCategory.Operator, $"Operater prekida točenje na ruci {arm.Name}: {reason}");
        await _controller.AbortAsync(armId, reason, ct);
    }
}

/// <summary>Istovar derivata i biokomponenti iz autocisterni i povraćaj robe.</summary>
public class ReceiptService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly IPresetController _controller;
    private readonly ITankGauging _gauging; private readonly ShipmentService _shipments; private readonly StockService _stock; private readonly DocumentService _documents;
    private readonly ErpOutbox _erp; private readonly QueueService _queue; private readonly OrderService _orders; private readonly TmsOptions _options; private readonly TankHistoryService _history; private readonly MeterService _meters;
    private readonly OutboundService _outbound; private readonly CredentialService _credentials; private readonly ExciseService _excise;
    public ReceiptService(ITmsStore store, Journal journal, Directory dir, IPresetController controller, ITankGauging gauging, ShipmentService shipments, StockService stock,
        DocumentService documents, ErpOutbox erp, QueueService queue, OrderService orders, IOptions<TmsOptions> options, TankHistoryService history, MeterService meters, OutboundService outbound, CredentialService credentials, ExciseService excise)
    { _credentials = credentials; _excise = excise; _outbound = outbound; _meters = meters; _store = store; _journal = journal; _dir = dir; _controller = controller; _gauging = gauging; _shipments = shipments; _stock = stock; _documents = documents; _erp = erp; _queue = queue; _orders = orders; _options = options.Value; _history = history; }

    private static TankMeasurement ToMeasurement(TankReading r) => new() { AtUtc = r.AtUtc, LevelMm = r.LevelMm, TemperatureC = r.TemperatureC, Density15 = r.Density15, VolumeL = r.VolumeL };

    /// <summary>Operater pokreće istovar: provere blokada, početne mere rezervoara, odobrenje računaru protoka.</summary>
    public async Task<MeterAuthorization> StartAsync(int shipmentId, int segmentNumber, int armId, int? tankId, string? overrideReason, CancellationToken ct = default)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type == ShipmentType.TruckLoading) throw new TmsException("Nalog nije nalog za prijem ili povraćaj.");
        if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict($"Istovar nije moguć u statusu {s.Status}.");
        if (string.IsNullOrWhiteSpace(s.InternalNumber)) throw new TmsException(s.Type == ShipmentType.Return ? "Interni broj povraćaja je obavezan." : "Pre istovara se mora uneti interni broj prijema.");
        var seg = s.Segments.FirstOrDefault(x => x.Number == segmentNumber) ?? throw new TmsException("Segment ne postoji.");
        if (seg.Status == SegmentStatus.Done) throw TmsException.Conflict("Segment je već istovaren.");
        var tank = _store.Find<Tank>(tankId ?? seg.TankId) ?? throw new TmsException("Prijemni rezervoar je obavezan.");
        // Blokada bez mogućnosti premošćenja: pogrešan rezervoar za vrstu robe.
        if (tank.MaterialId != seg.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži {_dir.Name<Material>(tank.MaterialId)}; prijem robe {_dir.Name<Material>(seg.MaterialId)} nije dozvoljen (mešanje robe).");
        if (!tank.InService) throw TmsException.Conflict($"Rezervoar {tank.Name} nije u radu."); TankGuard.EnsureAllowed(_store, tank);
        if (_store.Find<Order>(seg.OrderId)?.StockOwnerId is { } owner && _stock.Refuses(tank, owner) is { } refusal) throw TmsException.Conflict(refusal);
        var arm = _store.Get<Arm>(armId);
        if (_store.Get<Bay>(arm.BayId).Kind != BayKind.TruckUnloading) throw new TmsException($"{arm.Name} nije istovarno mesto.");
        if (arm.MaterialId is not null && arm.MaterialId != seg.MaterialId) throw TmsException.Conflict($"Istovarno mesto {arm.Name} nije predviđeno za ovu robu.");
        _meters.EnsureUsable(arm); _credentials.EnsureChecked(s);
        var open = _store.Set<MeterAuthorization>().Where(a => a.Open).ToList();
        if (open.Any(a => a.ArmId == arm.Id)) throw TmsException.Conflict($"Istovarno mesto {arm.Name} je zauzeto.");
        if (open.Any(a => a.Direction == TransactionDirection.Receipt && a.TankId == tank.Id)) throw TmsException.Conflict($"U rezervoar {tank.Name} je već u toku drugi prijem.");
        // Blokada sa premošćenjem: istovremeni prijem i otprema iz istog rezervoara.
        if (open.Any(a => a.Direction == TransactionDirection.Dispatch && a.TankIds.Contains(tank.Id)))
        {
            if (string.IsNullOrWhiteSpace(overrideReason)) throw new TmsException($"Iz rezervoara {tank.Name} je u toku otprema; istovremeni prijem je blokiran. Operater može premostiti blokadu uz navođenje razloga.", 409, new[] { "OVERRIDE_REQUIRED" });
            _journal.Write(LogCategory.Override, $"Premošćena blokada istovremenog prijema i otpreme za rezervoar {tank.Name}. Razlog: {overrideReason}", s.Id);
        }
        var startReading = s.StartMeasurement ?? ToMeasurement(await _history.MeasureAsync(tank, $"Početne mere, nalog {s.Number}", ct));
        var allowance = s.Type == ShipmentType.Return ? _options.ReturnAllowancePercent : _options.ReceiptAllowancePercent;
        var preset = Math.Round(seg.OrderedQuantity * (1 + allowance / 100m), 0);
        var material = _store.Get<Material>(seg.MaterialId!.Value);
        var auth = new MeterAuthorization
        {
            Reference = $"{s.Number}-{seg.Number}-{Guid.NewGuid().ToString("N")[..6]}", ShipmentId = s.Id, SegmentNumber = seg.Number, ArmId = arm.Id,
            Direction = TransactionDirection.Receipt, TankId = tank.Id, PresetQuantity = preset, StartedUtc = _journal.Now
        };
        await _controller.AuthorizeAsync(new LoadAuthorization(auth.Reference, arm.Id, arm.Name, 0, TransactionDirection.Receipt, preset, seg.OrderedQuantity,
            seg.DeclaredDensity ?? material.Density15, new[] { new TankShare(tank.Id, 1m) }), ct);
        _store.Add(auth);
        seg.TankId = tank.Id; s.StartMeasurement = startReading;
        seg.Status = SegmentStatus.Active; seg.ArmId = arm.Id; s.Status = ShipmentStatus.InProgress;
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: pokrenut istovar u rezervoar {tank.Name} preko {arm.Name}; zadato {preset:0} L15 (deklarisano {seg.OrderedQuantity:0} + {allowance:0.#} %).", s.Id);
        return auth;
    }

    /// <summary>Obrada mernog listića za prijem. Zaprimljena količina je količina sa merila.</summary>
    public Task CompleteAsync(MeterAuthorization auth, MeterTicket ticket, CancellationToken ct = default)
    {
        auth.Open = false;
        var s = _store.Get<Shipment>(auth.ShipmentId);
        var seg = s.Segments.First(x => x.Number == auth.SegmentNumber);
        var tank = _store.Get<Tank>(auth.TankId!.Value);
        var tx = _store.Add(new Transaction
        {
            Reference = ticket.Reference, ShipmentId = s.Id, SegmentNumber = seg.Number, Direction = TransactionDirection.Receipt, ArmId = auth.ArmId, TankId = tank.Id, MaterialId = seg.MaterialId,
            PresetQuantity = auth.PresetQuantity, GrossVolumeL = ticket.GrossVolumeL, NetVolumeL15 = ticket.NetVolumeL15, MassKg = ticket.MassKg, DensityKgM3 = ticket.DensityKgM3,
            TemperatureC = ticket.TemperatureC, StartedUtc = ticket.StartedUtc, EndedUtc = ticket.EndedUtc, CompletedNormally = ticket.CompletedNormally,
            MeasurementValid = ticket.MeasurementValid, FaultText = ticket.FaultText
        });
        // Prijem odmah kreira sublot; kod povraćaja se stanje menja tek ako operater izabere storniranje.
        if (s.Type == ShipmentType.TruckReceipt && ticket.NetVolumeL15 > 0)
            tx.CreatedSublotId = _stock.CreateSublot(tank, ticket.NetVolumeL15, $"Prijem {s.Number}", tx.Id, _store.Find<Order>(seg.OrderId)?.StockOwnerId, SublotKind.Receipt, s.Id).Id;
        _shipments.ApplyQuantity(s, seg, ticket.NetVolumeL15, ticket.GrossVolumeL, ticket.MassKg, ticket.CompletedNormally);
        if (!ticket.CompletedNormally && ticket.FaultText is not null) { s.Status = ShipmentStatus.Error; s.ErrorText = ticket.FaultText; }
        else if (!_store.Set<MeterAuthorization>().Any(a => a.Open && a.ShipmentId == s.Id)) s.Status = ShipmentStateMachine.AfterTransaction(s);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: istovareno {ticket.NetVolumeL15:0.#} L15 u rezervoar {tank.Name}.", s.Id);
        return Task.CompletedTask;
    }

    /// <summary>Završne mere rezervoara posle perioda stabilizacije; iz njih se računa kontrolna količina.</summary>
    public async Task<Shipment> FinalMeasurementAsync(int shipmentId, CancellationToken ct = default)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Status is not (ShipmentStatus.Loaded or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict("Završne mere se uzimaju posle završenog istovara.");
        var tank = _store.Find<Tank>(s.Segments.First().TankId) ?? throw new TmsException("Nalog nema prijemni rezervoar.");
        s.EndMeasurement = ToMeasurement(await _history.MeasureAsync(tank, $"Završne mere, nalog {s.Number}", ct));
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: preuzete završne mere rezervoara {tank.Name}.", s.Id);
        return s;
    }

    public Shipment SetWeights(int shipmentId, decimal? grossKg, decimal? tareKg, string? shiftLeader)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (grossKg is not null && tareKg is not null && tareKg > grossKg) throw new TmsException("Tara ne može biti veća od bruto mase.");
        s.GrossWeighedKg = grossKg; s.TareWeighedKg = tareKg; s.ShiftLeader = shiftLeader ?? s.ShiftLeader;
        return s;
    }

    /// <summary>Knjiženje prijema: po deklarisanoj količini ili po reklamaciji (operater unosi masu i L15).</summary>
    public async Task<Shipment> PostAsync(int shipmentId, PostingMode mode, decimal? claimVolumeL15, decimal? claimMassKg, CancellationToken ct = default, bool skipErp = false)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type != ShipmentType.TruckReceipt) throw new TmsException("Knjiženje važi samo za naloge za prijem.");
        if (s.Status != ShipmentStatus.Loaded) throw TmsException.Conflict("Knjiženje je moguće kada je istovar završen (status Utovareno).");
        if (mode == PostingMode.Claim)
        {
            if (claimVolumeL15 is null or <= 0 || claimMassKg is null or <= 0) throw new TmsException("Kod reklamacije se unose masa i zapremina L15.");
            s.BookedVolumeL15 = claimVolumeL15; s.BookedMassKg = claimMassKg;
        }
        else if (mode == PostingMode.Declared)
        {
            s.BookedVolumeL15 = s.Originals().Sum(x => x.OrderedQuantity); s.BookedMassKg = s.Originals().Sum(x => x.DeclaredMassKg ?? 0);
        }
        else throw new TmsException("Mora se izabrati način knjiženja.");
        s.Posting = mode; s.Status = ShipmentStatus.Processed;
        _excise.OnCompleted(s);
        var report = _documents.ReceiptReport(s, _options.AllowedDeviationPercent);
        _documents.Print(new[] { report });
        _outbound.Shipment(NotificationKind.ShipmentCompleted, s);
        var orders = s.Originals().Select(x => _store.Find<Order>(x.OrderId)).Where(o => o is not null).ToList();
        if (skipErp) _journal.Write(LogCategory.Erp, $"Nalog {s.Number}: operater je izabrao da se podaci ne šalju u ERP; knjiženje se radi ručno.", s.Id);
        else if (orders.Any(o => o!.InternalProcurement))
            await _erp.PostAsync("GoodsReceipt", s, new
            {
                shipmentNumber = s.Number, externalId = s.ExternalId, internalNumber = s.InternalNumber, supplierDocument = s.SupplierDocumentNumber,
                posting = mode.ToString(), volumeL15 = s.BookedVolumeL15, massKg = s.BookedMassKg, tank = _dir.Name<Tank>(s.Segments.First().TankId),
                material = _store.Find<Material>(s.Segments.First().MaterialId)?.Code, meteredL15 = s.Originals().Sum(x => x.LoadedQuantity)
            }, ct);
        else _journal.Write(LogCategory.Erp, $"Nalog {s.Number}: nije interna nabavka, prijem se ne knjiži u ERP.", s.Id);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: prijem proknjižen ({(mode == PostingMode.Claim ? "po reklamaciji" : "po deklarisanoj količini")}).", s.Id);
        return s;
    }

    /// <summary>Zaključenje povraćaja: storniranje razduženja ili bez promene stanja; opciono ponovni utovar po prioritetu.</summary>
    public async Task<Shipment> SettleReturnAsync(int shipmentId, bool reverseStock, bool requeueOriginal, CancellationToken ct = default)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type != ShipmentType.Return) throw new TmsException("Nalog nije nalog za povraćaj.");
        if (s.Status != ShipmentStatus.Loaded) throw TmsException.Conflict("Povraćaj se zaključuje kada je istovar završen.");
        var seg = s.Segments.First();
        var tank = _store.Get<Tank>(seg.TankId!.Value);
        if (reverseStock && seg.LoadedQuantity > 0)
        {
            var tx = _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList().Last();
            // Roba se vraća onome čija je i bila: kada je na nalogu bilo više vlasnika, srazmerno utovarenom.
            var loaded = (_store.Find<Shipment>(s.OriginalShipmentId)?.Originals() ?? Enumerable.Empty<Segment>()).Where(x => x.LoadedQuantity > 0 && _store.Find<Product>(x.ProductId)?.Components.Any(c => c.MaterialId == tank.MaterialId) == true)
                .GroupBy(x => _store.Find<Order>(x.OrderId)?.StockOwnerId).Select(g => (Owner: g.Key, Quantity: g.Sum(x => x.LoadedQuantity))).ToList();
            if (loaded.Count == 0) loaded.Add((null, 1));
            decimal left = seg.LoadedQuantity, total = loaded.Sum(x => x.Quantity);
            for (var i = 0; i < loaded.Count; i++)
            {
                var part = i == loaded.Count - 1 ? left : Math.Round(seg.LoadedQuantity * loaded[i].Quantity / total, 1); left -= part;
                if (part > 0) tx.CreatedSublotId = _stock.CreateSublot(tank, part, $"Povraćaj {s.Number} (storno razduženja)", tx.Id, loaded[i].Owner, SublotKind.Return, s.Id).Id;
            }
            s.StockReversed = true;
        }
        s.Status = ShipmentStatus.Processed;
        var report = _documents.ReceiptReport(s);
        _documents.Print(new[] { report });
        _outbound.Shipment(NotificationKind.ShipmentCompleted, s);
        _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: povraćaj zaključen ({(reverseStock ? "storno razduženja" : "bez promene stanja")}). ERP interfejs se ne aktivira.", s.Id);

        if (requeueOriginal)
        {
            var original = _store.Find<Shipment>(s.OriginalShipmentId) ?? throw new TmsException("Povraćaj nije vezan za nalog za utovar.");
            if (_queue.OpenEntryFor(original.Id) is { } old) { old.Status = QueueStatus.Removed; old.SlotReleased = true; }
            if (reverseStock)
            {
                // Roba je vraćena u rezervoar: nalog se točí ispočetka.
                foreach (var tx in _store.Set<Transaction>().Where(t => t.ShipmentId == original.Id && !t.Reversed).ToList()) tx.Reversed = true;
                foreach (var x in original.Segments) { x.LoadedQuantity = 0; x.LoadedGrossL = 0; x.LoadedMassKg = 0; x.Status = SegmentStatus.Pending; }
                foreach (var id in original.Originals().Select(x => x.OrderId).Distinct()) _orders.Recalculate(id);
            }
            original.Status = original.Segments.Any(x => x.LoadedQuantity > 0) ? ShipmentStatus.PartiallyLoaded : ShipmentStatus.Created;
            original.ErrorText = null;
            foreach (var x in original.Segments.Where(x => x.Status == SegmentStatus.Active)) x.Status = SegmentStatus.Partial;
            await _queue.EnqueueAsync(original.Id, true, ct);
            _journal.Write(LogCategory.Workflow, $"Nalog {original.Number} ponovo aktiviran kao prioritetni posle povraćaja {s.Number}.", original.Id);
        }
        return s;
    }
}

/// <summary>Događaji sa uređaja: kartice, LPR kamera, merni listići, periodični takt.</summary>
public class FieldEventService : IFieldEvents
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly IFieldDevices _devices;
    private readonly QueueService _queue; private readonly LoadingService _loading; private readonly ReceiptService _receipts; private readonly ShipmentService _shipments; private readonly DocumentService _documents; private readonly RailService _rail; private readonly ErpOutbox _erp; private readonly TankHistoryService _tankHistory; private readonly SignInLog _signIns; private readonly BalanceService _balances;
    private readonly NoticeService _notices; private readonly IEnumerable<IFeature> _features;
    public FieldEventService(ITmsStore store, Journal journal, Directory dir, IFieldDevices devices, QueueService queue, LoadingService loading, ReceiptService receipts, ShipmentService shipments, DocumentService documents, RailService rail, ErpOutbox erp, TankHistoryService tankHistory, SignInLog signIns, BalanceService balances, NoticeService notices, IEnumerable<IFeature> features)
    { _features = features; _notices = notices; _balances = balances; _store = store; _journal = journal; _dir = dir; _devices = devices; _queue = queue; _loading = loading; _receipts = receipts; _shipments = shipments; _documents = documents; _rail = rail; _erp = erp; _tankHistory = tankHistory; _signIns = signIns; }

    public async Task OnMeterTicketAsync(MeterTicket ticket, CancellationToken ct = default)
    {
        var auth = _store.Set<MeterAuthorization>().FirstOrDefault(a => a.Reference == ticket.Reference && a.Open);
        if (auth is null) { _journal.Write(LogCategory.Device, $"Stigao merni listić bez otvorenog odobrenja: {ticket.Reference}."); return; }
        var type = _store.Find<Shipment>(auth.ShipmentId)?.Type;
        if (type is ShipmentType.RailLoading or ShipmentType.RailReceipt) await _rail.CompleteAsync(auth, ticket, ct);
        else if (auth.Direction == TransactionDirection.Dispatch) await _loading.CompleteAsync(auth, ticket, false, ct);
        else await _receipts.CompleteAsync(auth, ticket, ct);
    }

    public async Task OnTickAsync(CancellationToken ct = default) { await _queue.TickAsync(ct); await _erp.SendPendingAsync(ct); await _tankHistory.TickAsync(ct); _balances.Tick(); _signIns.Tick(); _notices.Tick(); foreach (var feature in _features) await feature.TickAsync(ct); }

    /// <summary>LPR kamera na ulaznoj rampi očitala registraciju.</summary>
    public Task<string> OnPlateReadAsync(string registration, CancellationToken ct = default)
    {
        var vehicle = _dir.VehicleByRegistration(registration) ?? throw new TmsException($"Registracija {registration} nije poznata.", 404);
        return EntryAsync(vehicle, $"LPR {registration}", ct);
    }

    /// <summary>Očitana kartica vozila na jednom od čitača.</summary>
    public async Task<string> OnCardReadAsync(CardReader reader, string tagSerial, int? bayId, CancellationToken ct = default)
    {
        var vehicle = _dir.VehicleByTag(tagSerial) ?? throw new TmsException("Kartica nije dodeljena nijednom vozilu.", 404);
        if (reader == CardReader.EntryBarrier) return await EntryAsync(vehicle, "kartica", ct);
        var entry = _queue.OpenEntryForVehicle(vehicle.Id) ?? throw TmsException.Conflict("Vozilo nije u toku rada (nije u redu čekanja).");
        var s = _store.Get<Shipment>(entry.ShipmentId);
        var reg = _dir.Registration(s);
        switch (reader)
        {
            case CardReader.Island:
                if (entry.BayId != bayId) throw TmsException.Conflict($"Vozilo {reg} nije predviđeno za ovo ostrvo (dodeljeno: {_dir.Name<Bay>(entry.BayId)}).");
                if (entry.Status is not (QueueStatus.Called or QueueStatus.Entered or QueueStatus.AtBay)) throw TmsException.Conflict($"Vozilo {reg} je u statusu {entry.Status}.");
                entry.Status = QueueStatus.AtBay;
                var bay = _store.Get<Bay>(bayId!.Value);
                await _devices.SetTrafficLightAsync(bay, LightPosition.Entry, LightColor.Red, ct);
                await _devices.SetTrafficLightAsync(bay, LightPosition.Exit, LightColor.Red, ct);
                _journal.Write(LogCategory.Workflow, $"Vozilo {reg} identifikovano na ostrvu {bay.Name}.", s.Id);
                await _queue.RefreshDisplayAsync(ct);
                return $"Vozilo {reg} identifikovano na ostrvu {bay.Name}.";
            case CardReader.DocumentDesk:
                if (entry.Status != QueueStatus.Loaded) throw TmsException.Conflict($"Nalog {s.Number} još nije utovaren.");
                var docs = _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type != DocumentType.LoadingPlan).ToList();
                var printed = _documents.Print(docs);
                await _shipments.ProcessAsync(s, ct);
                entry.Status = QueueStatus.DocumentsIssued;
                _journal.Write(LogCategory.Workflow, $"Vozilo {reg}: otpremna dokumentacija ({docs.Count}), na štampu poslato {printed}, nalog {s.Number} obrađen.", s.Id);
                await _queue.SignalAsync(entry, NextCallSignal.DocumentDeskCardRead, ct);
                return printed > 0 ? $"Dokumenata poslato na štampu: {printed}. Nalog {s.Number} je obrađen." : $"Nalog {s.Number} je obrađen. Dokumenta odštampajte iz naloga.";
            case CardReader.ExitGate:
                if (entry.Status is QueueStatus.Loading) throw TmsException.Conflict("Utovar je u toku.");
                if (_features.Select(f => f.ExitBlock(s)).FirstOrDefault(x => x is not null) is { } block) { _journal.Write(LogCategory.Workflow, $"Vozilo {reg} nije pušteno. {block}", s.Id); throw new TmsException(block, 409) { KeepChanges = true }; }
                var finished = entry.Status is QueueStatus.DocumentsIssued or QueueStatus.Loaded;
                entry.Status = finished ? QueueStatus.Completed : QueueStatus.Removed;
                await _devices.OpenBarrierAsync(CardReader.ExitGate, reg, ct);
                _journal.Write(LogCategory.Workflow, $"Vozilo {reg} napustilo pretakalište{(finished ? "" : " bez završenog utovara")}.", s.Id);
                entry.SlotReleased = true;
                await _queue.DispatchAsync(ct);
                return $"Vozilo {reg} je izašlo.";
            default: throw new TmsException("Nepoznat čitač.");
        }
    }

    private async Task<string> EntryAsync(Vehicle vehicle, string how, CancellationToken ct)
    {
        var entry = _queue.OpenEntryForVehicle(vehicle.Id);
        var reg = _store.Find<TransportUnit>(vehicle.TruckId)?.RegistrationNumber ?? "-";
        if (entry is null || entry.Status != QueueStatus.Called)
        {
            _journal.Write(LogCategory.Device, $"Ulazna rampa: vozilo {reg} nije predviđeno za ulaz ({how}); rampa ostaje spuštena.", entry?.ShipmentId);
            throw new TmsException($"Vozilo {reg} nije pozvano na utovar; rampa ostaje spuštena.", 409) { KeepChanges = true };
        }
        entry.Status = QueueStatus.Entered;
        await _devices.OpenBarrierAsync(CardReader.EntryBarrier, reg, ct);
        _journal.Write(LogCategory.Workflow, $"Ulazna rampa otvorena za vozilo {reg} ({how}).", entry.ShipmentId);
        await _queue.RefreshDisplayAsync(ct);
        return $"Rampa otvorena za {reg}; ostrvo {_dir.Name<Bay>(entry.BayId)}.";
    }

    /// <summary>Operater daljinski otvara rampu.</summary>
    public async Task OpenBarrierRemotelyAsync(CardReader gate, string reason, CancellationToken ct = default)
    {
        await _devices.OpenBarrierAsync(gate, reason, ct);
        _journal.Write(LogCategory.Override, $"Operater je daljinski otvorio rampu ({gate}): {reason}");
    }
}
