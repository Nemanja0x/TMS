using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record KioskShipment(int ShipmentId, string Number, string Status, string? Driver, bool PinRequired, string Vehicle,
    IReadOnlyList<KioskSegment> Segments, IReadOnlyList<string> Problems);
public record KioskSegment(int Compartment, string Product, decimal QuantityL15, string Customer, string? Address);
/// <summary>Ishod potvrde na kiosku: redni broj i, ako je vozilo odmah pozvano, ostrvo.</summary>
public record KioskConfirmation(int QueueNumber, string Status, string? Bay);
/// <summary>Oznake u detaljima greške po kojima kiosk bira ekran. Pišu se velikim slovima; ekrani takve oznake ne prikazuju čoveku.</summary>
public static class KioskCodes
{
    public const string PinInvalid = "PIN_INVALID", PinLocked = "PIN_LOCKED", AlreadyQueued = "ALREADY_QUEUED", NotOnCard = "NOT_ON_CARD";
    /// <summary>Uz PIN_INVALID: koliko pokušaja je ostalo do blokade.</summary>
    public static string Left(int attempts) => $"PIN_LEFT_{attempts}";
    /// <summary>Uz PIN_LOCKED: koliko minuta još traje blokada.</summary>
    public static string Minutes(int minutes) => $"PIN_MINUTES_{minutes}";
}

/// <summary>Čekaonica (kiosk) i automatski red čekanja (3.9, procedura utovara koraci 03-05).</summary>
public class QueueService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir;
    private readonly IFieldDevices _devices; private readonly IPresetController _controller; private readonly DocumentService _documents; private readonly Audit _audit; private readonly PinPolicy _pinPolicy;
    private readonly LiftingService _lifting; private readonly AppointmentService _appointments;
    private readonly OutboundService _outbound; private readonly CredentialService _credentials; private readonly UnattendedService _unattended;
    public QueueService(ITmsStore store, Journal journal, Directory dir, IFieldDevices devices, IPresetController controller, DocumentService documents, Audit audit, Microsoft.Extensions.Options.IOptions<SecurityOptions> security, LiftingService lifting, AppointmentService appointments, OutboundService outbound, CredentialService credentials, UnattendedService unattended)
    { _unattended = unattended; _credentials = credentials; _outbound = outbound; _store = store; _journal = journal; _dir = dir; _devices = devices; _controller = controller; _documents = documents; _audit = audit; _pinPolicy = security.Value.Pin; _lifting = lifting; _appointments = appointments; }

    // Podešavanja su jedan red; redosled se zadaje da upit bude određen (i da baza pri svakom pokretanju ne upisuje upozorenje u dnevnik).
    public QueueSettings Settings() => _store.Set<QueueSettings>().OrderBy(s => s.Id).FirstOrDefault() ?? _store.Add(new QueueSettings());
    // Uslov "otvorena stavka" je napisan nad statusom da ga baza može izvršiti; završene stavke se ne čitaju.
    private IQueryable<QueueEntry> OpenQuery() => _store.Set<QueueEntry>().Where(e => e.Status != QueueStatus.Completed && e.Status != QueueStatus.Removed && e.Status != QueueStatus.TimedOut);
    public List<QueueEntry> Open() => OpenQuery().ToList().OrderBy(e => e.Status == QueueStatus.Waiting ? 1 : 0).ThenBy(e => e.Rank).ToList();
    public QueueEntry? OpenEntryFor(int shipmentId) => OpenQuery().FirstOrDefault(e => e.ShipmentId == shipmentId);
    public QueueEntry? OpenEntryForVehicle(int vehicleId) =>
        Open().FirstOrDefault(e => _store.Find<Shipment>(e.ShipmentId)?.VehicleId == vehicleId);

    public QueueSettings SaveSettings(QueueSettings input)
    {
        var s = Settings();
        Concurrency.Check(s, input.Version);
        var before = Audit.Copy(s);
        if (input.ThresholdPercent is < 0 or > 100) throw new TmsException("Prag mora biti između 0 i 100 %.");
        if (input.CallTimeoutMinutes < 0) throw new TmsException("Vreme čekanja ne može biti negativno.");
        s.Running = input.Running; s.ThresholdPercent = input.ThresholdPercent; s.CallTimeoutMinutes = input.CallTimeoutMinutes;
        s.PriorityEnabled = input.PriorityEnabled; s.NextCallSignal = input.NextCallSignal; s.DisplayMessage = input.DisplayMessage;
        _audit.Updated(before, s);
        _journal.Write(LogCategory.Queue, $"Izmenjena podešavanja reda čekanja (automatika: {(s.Running ? "uključena" : "isključena")}, signal: {s.NextCallSignal}).");
        return s;
    }

    // ---------- Čekaonica ----------
    /// <summary>Vozač prislanja karticu vozila u čekaonici: vraća naloge koji čekaju to vozilo.</summary>
    public List<KioskShipment> CheckIn(string tagSerial)
    {
        var vehicle = _dir.VehicleByTag(tagSerial) ?? throw new TmsException("Kartica nije dodeljena nijednom vozilu.", 404);
        return _store.Set<Shipment>().Where(s => s.VehicleId == vehicle.Id && s.Type == ShipmentType.TruckLoading && (s.Status == ShipmentStatus.Created || s.Status == ShipmentStatus.PartiallyLoaded)).ToList()
            .Where(s => !ShipmentInQueue(s.Id))
            .Select(s =>
            {
                var driver = _store.Find<Person>(s.DriverId);
                return new KioskShipment(s.Id, s.Number, s.Status.ToString(), driver?.FullName, driver?.HasPin == true, _dir.Registration(s),
                    s.Originals().OrderBy(x => x.CompartmentNo).Select(x =>
                    {
                        var order = _store.Find<Order>(x.OrderId);
                        return new KioskSegment(x.CompartmentNo, _dir.Name<Product>(x.ProductId), x.OrderedQuantity, _dir.Name<Company>(x.PartnerId), order?.DeliveryAddress);
                    }).ToList(),
                    _credentials.Problems(s));
            }).ToList();
    }
    /// <summary>Dok terminal radi bez posade, nalog ide dalje samo po pravilima za taj rad.</summary>
    public void EnsureUnattended(Shipment s) => _unattended.Ensure(s);
    private bool ShipmentInQueue(int id) => OpenEntryFor(id) is not null;

    /// <summary>
    /// Vozač PIN-om potvrđuje podatke; nalog ulazi u red i dobija redni broj.
    /// Kada je zadata kartica (<paramref name="tagSerial"/>), potvrđuje se samo nalog vozila sa te kartice. Provera ide pre PIN-a,
    /// pa se sa kioska ne može ni pogađati PIN, ni blokirati PIN vozača čija kartica nije očitana.
    /// </summary>
    public async Task<QueueEntry> ConfirmAsync(int shipmentId, string? pin, string? tagSerial = null, CancellationToken ct = default)
    {
        var s = _store.Find<Shipment>(shipmentId);
        if (tagSerial is not null && (s is null || string.IsNullOrWhiteSpace(tagSerial) || _dir.VehicleByTag(tagSerial.Trim())?.Id != s.VehicleId))
            throw new TmsException("Nalog nije među nalozima vozila sa ove kartice.", 404, new[] { KioskCodes.NotOnCard });
        s ??= _store.Get<Shipment>(shipmentId);
        var driver = _store.Find<Person>(s.DriverId);
        if (driver is { HasPin: true }) CheckPin(driver, pin);
        return await EnqueueAsync(shipmentId, false, ct, driver: true);
    }

    /// <summary>
    /// Provera PIN-a sa ograničenjem pokušaja: posle dozvoljenog broja uzastopnih pogrešnih unosa PIN se blokira na zadato vreme.
    /// Brojač i blokada se čuvaju uz osobu, pa važe i posle ponovnog pokretanja servisa i ostaju i kada se zahtev odbije.
    /// </summary>
    internal void CheckPin(Person driver, string? pin)
    {
        var now = _journal.Now;
        if (driver.PinLockedUntilUtc is { } until && until > now)
            throw new TmsException($"PIN je blokiran zbog previše pogrešnih unosa. Pokušajte ponovo za {Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes))} min ili se obratite dispečeru.", 429,
                new[] { KioskCodes.PinLocked, KioskCodes.Minutes(Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes))) });
        if (PasswordHasher.Verify((pin ?? "").Trim(), driver.PinHash!)) { driver.PinFailedAttempts = 0; driver.PinLockedUntilUtc = null; return; }
        if (_pinPolicy.MaxAttempts <= 0) throw new TmsException("PIN nije ispravan.", 403, new[] { KioskCodes.PinInvalid });
        driver.PinFailedAttempts++; driver.PinLockedUntilUtc = null;
        var left = _pinPolicy.MaxAttempts - driver.PinFailedAttempts;
        if (left > 0) throw new TmsException($"PIN nije ispravan. Preostalo pokušaja: {left}.", 403, new[] { KioskCodes.PinInvalid, KioskCodes.Left(left) }) { KeepChanges = true };
        var minutes = Math.Max(1, _pinPolicy.LockMinutes);
        driver.PinFailedAttempts = 0; driver.PinLockedUntilUtc = now.AddMinutes(minutes);
        _journal.Write(LogCategory.System, $"PIN vozača {driver.FullName} je blokiran na {minutes} min posle {_pinPolicy.MaxAttempts} pogrešnih unosa.");
        throw new TmsException($"PIN nije ispravan. Unos je blokiran na {minutes} min; dispečer ga može odblokirati ranije.", 403, new[] { KioskCodes.PinLocked, KioskCodes.Minutes(minutes) }) { KeepChanges = true };
    }

    /// <summary>Dispečer skida blokadu PIN-a pre isteka (vozač se javio i potvrđen je njegov identitet).</summary>
    public Person UnlockPin(int personId)
    {
        var person = _store.Get<Person>(personId); var until = person.PinLockedUntilUtc;
        person.PinFailedAttempts = 0; person.PinLockedUntilUtc = null;
        if (until is not null && until > _journal.Now)
        {
            _audit.Updated(person, new List<AuditChange> { new() { Field = "pinLockedUntilUtc", Old = until.Value.ToString("yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture), New = null } });
            _journal.Write(LogCategory.Operator, $"Skinuta blokada PIN-a vozača {person.FullName}.");
        }
        return person;
    }

    /// <summary>Dodavanje naloga u red (iz čekaonice ili ručno od strane operatera, opciono sa prioritetom).</summary>
    public async Task<QueueEntry> EnqueueAsync(int shipmentId, bool topPriority, CancellationToken ct = default, bool driver = false)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type != ShipmentType.TruckLoading) throw new TmsException("U red čekanja ulaze samo nalozi za utovar.");
        if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict($"Nalog u statusu {s.Status} ne može u red čekanja.");
        if (ShipmentInQueue(s.Id)) throw new TmsException("Nalog je već u redu čekanja.", 409, new[] { KioskCodes.AlreadyQueued });
        var problems = _credentials.Problems(s);
        if (problems.Count > 0) throw new TmsException("Nalog ne može biti otvoren vozaču.", 409, problems);
        EnsureUnattended(s); _lifting.Ensure(s.Id, driver);
        _appointments.Arrive(s, driver);

        var settings = Settings();
        var priority = topPriority ? 0 : 9;
        if (!topPriority && settings.PriorityEnabled)
        {
            var companies = s.Originals().Select(x => x.PartnerId).Append(s.CarrierId ?? 0).Distinct();
            priority = companies.Select(id => _store.Find<Company>(id)?.Priority ?? 9).DefaultIfEmpty(9).Min();
        }
        var waiting = Open().Where(e => e.Status == QueueStatus.Waiting).OrderBy(e => e.Rank).ToList();
        var entry = _store.Add(new QueueEntry
        {
            ShipmentId = s.Id, QueueNumber = ++settings.LastQueueNumber, EnteredUtc = _journal.Now, Priority = priority,
            Rank = QueueAllocator.RankFor(waiting, priority), Status = QueueStatus.Waiting
        });
        _journal.Write(LogCategory.Queue, $"Nalog {s.Number} ušao u red čekanja, redni broj {entry.QueueNumber}{(topPriority ? " (prioritetno)" : "")}.", s.Id);
        await DispatchAsync(ct);
        return entry;
    }

    public async Task RemoveAsync(int entryId, string? reason, CancellationToken ct = default)
    {
        var e = _store.Get<QueueEntry>(entryId);
        if (e.Status is QueueStatus.Loading) throw TmsException.Conflict("Utovar je u toku; vozilo se ne može ukloniti iz reda.");
        e.Status = QueueStatus.Removed; e.SlotReleased = true;
        _journal.Write(LogCategory.Queue, $"Stavka {e.QueueNumber} uklonjena iz reda{(reason is null ? "" : $": {reason}")}.", e.ShipmentId);
        await DispatchAsync(ct);
    }

    /// <summary>Operater pomera vozilo na drugu poziciju među onima koji čekaju (0 = vrh).</summary>
    public async Task MoveAsync(int entryId, int position, CancellationToken ct = default)
    {
        var e = _store.Get<QueueEntry>(entryId);
        if (e.Status != QueueStatus.Waiting) throw TmsException.Conflict("Pomerati se mogu samo vozila koja još nisu pozvana.");
        var others = Open().Where(x => x.Status == QueueStatus.Waiting && x.Id != e.Id).OrderBy(x => x.Rank).ToList();
        position = Math.Clamp(position, 0, others.Count);
        e.Rank = others.Count == 0 ? 1000 : position == 0 ? others[0].Rank - 1000 : position == others.Count ? others[^1].Rank + 1000 : (others[position - 1].Rank + others[position].Rank) / 2;
        _journal.Write(LogCategory.Queue, $"Stavka {e.QueueNumber} pomerena na poziciju {position + 1}.", e.ShipmentId);
        await DispatchAsync(ct);
    }

    /// <summary>Ceo red odjednom, po prihvaćenom predlogu. Predlog važi samo dok čekaju ista vozila za koja je pravljen.</summary>
    public async Task ReorderAsync(IReadOnlyList<int> entryIds, CancellationToken ct = default)
    {
        var waiting = Open().Where(x => x.Status == QueueStatus.Waiting).ToList();
        if (entryIds is null || waiting.Count == 0 || entryIds.Distinct().Count() != entryIds.Count || !waiting.Select(w => w.Id).ToHashSet().SetEquals(entryIds)) throw TmsException.Conflict("Red se u međuvremenu promenio; zatražite nov predlog.");
        for (var i = 0; i < entryIds.Count; i++) waiting.First(w => w.Id == entryIds[i]).Rank = 1000 * (i + 1);
        _journal.Write(LogCategory.Queue, $"Promenjen redosled poziva za vozila koja čekaju: {waiting.Count}.");
        await DispatchAsync(ct);
    }

    /// <summary>Dispečer premošćuje signal: ostrvo se odmah smatra slobodnim.</summary>
    public async Task ReleaseSlotAsync(int entryId, CancellationToken ct = default)
    {
        var e = _store.Get<QueueEntry>(entryId);
        e.SlotReleased = true;
        _journal.Write(LogCategory.Override, $"Dispečer je oslobodio ostrvo za stavku {e.QueueNumber} pre predviđenog signala.", e.ShipmentId);
        await DispatchAsync(ct);
    }

    /// <summary>Ručna dodela ostrva kada je automatika zaustavljena.</summary>
    public async Task<QueueEntry> AssignManuallyAsync(int entryId, int bayId, CancellationToken ct = default)
    {
        var e = _store.Get<QueueEntry>(entryId);
        if (e.Status != QueueStatus.Waiting) throw TmsException.Conflict("Ostrvo se može dodeliti samo vozilu koje čeka.");
        var s = _store.Get<Shipment>(e.ShipmentId); EnsureUnattended(s);
        var bay = _store.Get<Bay>(bayId);
        var (top, bottom) = FillOptions(s);
        var load = new BayLoad(new Bay { Id = bay.Id, Name = bay.Name, Kind = bay.Kind, QueueEnabled = true, MaxVehicles = int.MaxValue }, _store.Set<Arm>().Where(a => a.BayId == bayId).ToList(), 0, 0);
        var allocation = QueueAllocator.Choose(s, new[] { load }, top, bottom, out var reason) ?? throw new TmsException($"Ostrvo {bay.Name}: {reason}");
        await CallAsync(e, s, allocation, ct);
        _journal.Write(LogCategory.Queue, $"Stavka {e.QueueNumber} ručno dodeljena ostrvu {bay.Name}.", s.Id);
        await RefreshDisplayAsync(ct);
        return e;
    }

    // ---------- Automatska dodela ----------
    public (bool Top, bool Bottom) FillOptions(Shipment s)
    {
        var units = _dir.UnitsOf(s.VehicleId).Where(u => u.Compartments.Count > 0).ToList();
        return (units.Count > 0 && units.All(u => u.TopLoading), units.Count > 0 && units.All(u => u.BottomLoading));
    }
    private static bool Occupies(QueueEntry e) => e.BayId is not null && !e.SlotReleased &&
        e.Status is QueueStatus.Called or QueueStatus.Entered or QueueStatus.AtBay or QueueStatus.Loading or QueueStatus.Loaded or QueueStatus.DocumentsIssued;

    public async Task DispatchAsync(CancellationToken ct = default)
    {
        var settings = Settings();
        if (settings.Running)
        {
            var arms = _store.Set<Arm>().ToList(); var bays = _store.Set<Bay>().ToList();
            var waiting = Open().Where(e => e.Status == QueueStatus.Waiting).OrderBy(e => e.Rank).ToList();
            // Iskorišćenost ostrva: broj završenih vozila po ostrvu, prebrojan u bazi.
            var completed = waiting.Count == 0 ? new Dictionary<int, int>() : _store.Set<QueueEntry>().Where(e => e.Status == QueueStatus.Completed && e.BayId != null)
                .GroupBy(e => e.BayId!.Value).Select(g => new { Bay = g.Key, Count = g.Count() }).ToList().ToDictionary(x => x.Bay, x => x.Count);
            foreach (var entry in waiting)
            {
                var open = Open();
                var loads = bays.Select(b => new BayLoad(b, arms.Where(a => a.BayId == b.Id).ToList(), open.Count(e => e.BayId == b.Id && Occupies(e)), completed.GetValueOrDefault(b.Id))).ToList();
                var s = _store.Get<Shipment>(entry.ShipmentId);
                if (_unattended.Refusal(s) is { } held) { entry.WaitingReason = held; continue; }
                var (top, bottom) = FillOptions(s);
                var allocation = QueueAllocator.Choose(s, loads, top, bottom, out var reason);
                if (allocation is null) { entry.WaitingReason = reason; continue; }
                await CallAsync(entry, s, allocation, ct);
            }
        }
        await RefreshDisplayAsync(ct);
    }

    private async Task CallAsync(QueueEntry entry, Shipment s, Allocation allocation, CancellationToken ct)
    {
        entry.BayId = allocation.BayId; entry.Plan = allocation.Plan; entry.Status = QueueStatus.Called; entry.CalledUtc = _journal.Now;
        entry.WaitingReason = null; entry.SlotReleased = false;
        foreach (var p in allocation.Plan) s.Segments.First(x => x.Number == p.SegmentNumber).ArmId = p.ArmId;
        var bay = _store.Get<Bay>(allocation.BayId);
        var plan = _documents.LoadingPlan(s, entry);
        _documents.Print(new[] { plan });
        await _devices.SetTrafficLightAsync(bay, LightPosition.Entry, LightColor.Green, ct);
        await _devices.SetTrafficLightAsync(bay, LightPosition.Exit, LightColor.Red, ct);
        _journal.Write(LogCategory.Queue, $"Vozilo {_dir.Registration(s)} (red. br. {entry.QueueNumber}) pozvano na ostrvo {bay.Name}.", s.Id);
        _outbound.Shipment(NotificationKind.VehicleCalled, s);
    }

    /// <summary>Signal iz toka rada koji može da oslobodi ostrvo za sledeće vozilo.</summary>
    public async Task SignalAsync(QueueEntry entry, NextCallSignal signal, CancellationToken ct = default)
    {
        var configured = Settings().NextCallSignal;
        // Kasniji signal uvek oslobađa mesto, i kada je podešen raniji.
        if (signal >= configured && !entry.SlotReleased) { entry.SlotReleased = true; await DispatchAsync(ct); }
        else await RefreshDisplayAsync(ct);
    }

    /// <summary>Periodična provera: prag utovarenosti i istek vremena za javljanje na ulaznoj rampi.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var settings = Settings();
        var changed = false;
        var live = await _controller.GetLiveStatusAsync(ct);
        foreach (var e in Open())
        {
            if (settings.CallTimeoutMinutes > 0 && e.Status == QueueStatus.Called && e.CalledUtc is { } called && _journal.Now - called > TimeSpan.FromMinutes(settings.CallTimeoutMinutes))
            {
                e.Status = QueueStatus.TimedOut; e.SlotReleased = true; changed = true;
                _journal.Write(LogCategory.Queue, $"Stavka {e.QueueNumber}: vozač se nije javio na ulaznoj rampi u roku od {settings.CallTimeoutMinutes} min; uklonjen iz reda.", e.ShipmentId);
            }
            else if (settings.ThresholdPercent > 0 && e.Status == QueueStatus.Loading && !e.SlotReleased && Progress(e, live) >= settings.ThresholdPercent)
            {
                e.SlotReleased = true; changed = true;
                _journal.Write(LogCategory.Queue, $"Stavka {e.QueueNumber}: dostignut prag od {settings.ThresholdPercent} % utovarenosti; poziva se sledeće vozilo.", e.ShipmentId);
            }
        }
        if (changed) await DispatchAsync(ct);
        else if (live.Any(l => l.Running)) await RefreshDisplayAsync(ct);
    }

    public int Progress(QueueEntry e, IReadOnlyList<ArmLiveStatus> live)
    {
        var s = _store.Find<Shipment>(e.ShipmentId);
        if (s is null) return 0;
        var ordered = s.Loadable().Sum(x => x.OrderedQuantity);
        if (ordered <= 0) return 0;
        var refs = _store.Set<MeterAuthorization>().Where(a => a.ShipmentId == s.Id && a.Open).Select(a => a.Reference).ToList();
        var loaded = s.Loadable().Sum(x => x.LoadedQuantity) + live.Where(l => refs.Contains(l.Reference)).Sum(l => l.LoadedQuantity);
        return (int)Math.Clamp(Math.Round(loaded / ordered * 100m), 0, 100);
    }

    /// <summary>Sadržaj monitora za vozače (3.9.4).</summary>
    public async Task<DisplayContent> DisplayAsync(CancellationToken ct = default)
    {
        var live = await _controller.GetLiveStatusAsync(ct);
        var rows = Open().Where(e => e.Status != QueueStatus.DocumentsIssued).Select(e =>
        {
            var s = _store.Find<Shipment>(e.ShipmentId);
            var arms = string.Join(", ", e.Plan.OrderBy(p => p.Sequence).ThenBy(p => p.CompartmentNo).Select(p => $"K{p.CompartmentNo}: {_dir.Name<Arm>(p.ArmId)}"));
            return new DisplayRow(e.QueueNumber, s is null ? "-" : _dir.Registration(s), e.BayId is null ? null : _dir.Name<Bay>(e.BayId), e.Status.ToString(), arms, Progress(e, live));
        }).ToList();
        return new DisplayContent(rows, Settings().DisplayMessage);
    }
    public async Task RefreshDisplayAsync(CancellationToken ct = default) => await _devices.UpdateDriverDisplayAsync(await DisplayAsync(ct), ct);
}
