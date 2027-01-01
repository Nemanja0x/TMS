using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Simulation;

public class SimulationSettings
{
    /// <summary>Brzina točenja u simulaciji, litara u sekundi (namerno mnogo brže od stvarne).</summary>
    public decimal FlowLitersPerSecond { get; set; } = 500m;
    public decimal TemperatureC { get; set; } = 18.5m;
    /// <summary>Koliko se stvarno istovarena količina razlikuje od deklarisane, u %.</summary>
    public decimal ReceiptDeviationPercent { get; set; } = -0.15m;
    /// <summary>Razlika između merila i promene zapremine u rezervoaru pri prijemu, u %.</summary>
    public decimal TankDeviationPercent { get; set; } = -0.05m;
    public bool ErpOnline { get; set; } = true;
}

public class ArmRun
{
    public required LoadAuthorization Authorization { get; init; }
    public decimal Loaded { get; set; }
    public DateTime StartedUtc { get; init; }
    public string? Fault { get; set; }
    public bool StopRequested { get; set; }
    public bool MeasurementInvalid { get; set; }
    public decimal Target(SimulationSettings s) => Authorization.Direction == TransactionDirection.Dispatch
        ? Authorization.PresetQuantityL15
        : Math.Min(Authorization.PresetQuantityL15, Math.Round(Authorization.NominalQuantityL15 * (1 + s.ReceiptDeviationPercent / 100m), 0));
}

public class PumpRun { public int? SourceTankId { get; init; } public int? DestinationTankId { get; init; } public decimal? LitersPerSecond { get; init; } public decimal Remaining { get; set; } public string Label { get; init; } = ""; }
public record DeviceEvent(DateTime AtUtc, string Device, string Text);
public record ErpMessage(DateTime AtUtc, string Kind, string Payload, string MessageId);

/// <summary>Simulirano postrojenje: rezervoari, računari protoka, rampe, semafori, displej, ERP i štampač.</summary>
public class SimulatedPlant
{
    public SimulationSettings Settings { get; } = new();
    public Dictionary<int, decimal> TankVolumes { get; } = new();
    public Dictionary<int, decimal> TankDensities { get; } = new();
    public Dictionary<int, ArmRun> Runs { get; } = new();
    public Dictionary<int, (string Entry, string Exit)> Lights { get; } = new();
    public List<DeviceEvent> Events { get; } = new();
    public List<ErpMessage> ErpMessages { get; } = new();
    public DisplayContent Display { get; set; } = new(Array.Empty<DisplayRow>(), null);

    /// <summary>Prepumpavanja u toku: u stvarnosti ih pokreće operater u sistemu automatike, ovde ih pomera takt simulacije.</summary>
    public List<PumpRun> Pumps { get; } = new();

    /// <summary>Masa robe u svakom vagonu (kg), da simulirana vaga ima šta da izmeri.</summary>
    public Dictionary<int, decimal> WagonContentKg { get; } = new();

    public void Log(string device, string text)
    {
        Events.Add(new DeviceEvent(DateTime.UtcNow, device, text));
        if (Events.Count > 300) Events.RemoveRange(0, Events.Count - 300);
    }

    /// <summary>Pomera točenja za jedan takt i vraća listiće završenih.</summary>
    public List<MeterTicket> Advance(decimal seconds)
    {
        var tickets = new List<MeterTicket>();
        foreach (var pump in Pumps.ToList())
        {
            var step = Math.Min(pump.Remaining, (pump.LitersPerSecond ?? Settings.FlowLitersPerSecond) * seconds);
            if (pump.SourceTankId is { } source) TankVolumes[source] = TankVolumes.GetValueOrDefault(source) - step;
            if (pump.DestinationTankId is { } target) TankVolumes[target] = TankVolumes.GetValueOrDefault(target) + step * (1 + Settings.TankDeviationPercent / 100m);
            pump.Remaining -= step;
            if (pump.Remaining <= 0) { Pumps.Remove(pump); Log("Prepumpavanje", $"Završeno prepumpavanje {pump.Label}"); }
        }
        foreach (var (armId, run) in Runs.ToList())
        {
            var target = run.Target(Settings);
            var stop = run.StopRequested || run.Fault is not null;
            if (!stop) run.Loaded = Math.Min(target, run.Loaded + Settings.FlowLitersPerSecond * seconds);
            if (!stop && run.Loaded < target) continue;
            var a = run.Authorization;
            var net = Math.Round(run.Loaded, 0);
            var gross = Math.Round(net * (1 + 0.00085m * (Settings.TemperatureC - 15m)), 0);
            var mass = Math.Round(net * a.Density15 / 1000m, 0);
            foreach (var share in a.Tanks)
            {
                var delta = net * share.Fraction;
                if (a.Direction == TransactionDirection.Receipt) delta *= 1 + Settings.TankDeviationPercent / 100m;
                TankVolumes[share.TankId] = TankVolumes.GetValueOrDefault(share.TankId) + (a.Direction == TransactionDirection.Dispatch ? -delta : delta);
            }
            foreach (var wagonId in a.VesselIds ?? Array.Empty<int>())
                WagonContentKg[wagonId] = a.Direction == TransactionDirection.Dispatch ? WagonContentKg.GetValueOrDefault(wagonId) + mass : 0;
            Runs.Remove(armId);
            Log(a.ArmName, $"Završeno {a.Reference}: {net:0} L15{(stop ? " (prekid)" : "")}");
            tickets.Add(new MeterTicket(a.Reference, armId, gross, net, mass, a.Density15, Settings.TemperatureC, run.StartedUtc, DateTime.UtcNow, !stop, !run.MeasurementInvalid, run.Fault));
        }
        return tickets;
    }
}

public class SimulatedPresetController : IPresetController
{
    private readonly SimulatedPlant _plant; public SimulatedPresetController(SimulatedPlant plant) => _plant = plant;
    public Task AuthorizeAsync(LoadAuthorization a, CancellationToken ct = default)
    {
        if (_plant.Runs.ContainsKey(a.ArmId)) throw new TmsException($"Računar protoka {a.ArmName} je zauzet.", 409);
        _plant.Runs[a.ArmId] = new ArmRun { Authorization = a, StartedUtc = DateTime.UtcNow };
        _plant.Log(a.ArmName, $"Odobreno {a.Reference}: zadato {a.PresetQuantityL15:0} L15, recept {a.RecipeNumber}");
        return Task.CompletedTask;
    }
    public Task AbortAsync(int armId, string reason, CancellationToken ct = default)
    {
        if (!_plant.Runs.TryGetValue(armId, out var run)) throw new TmsException("Na toj ruci nema točenja u toku.", 409);
        run.StopRequested = true;
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<ArmLiveStatus>> GetLiveStatusAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ArmLiveStatus>>(_plant.Runs.Select(r => new ArmLiveStatus(r.Key, r.Value.Authorization.Reference, r.Value.Target(_plant.Settings), r.Value.Loaded, true)).ToList());
}

public class SimulatedTankGauging : ITankGauging
{
    private readonly SimulatedPlant _plant; public SimulatedTankGauging(SimulatedPlant plant) => _plant = plant;
    public Task<TankReading> ReadAsync(Tank tank, CancellationToken ct = default)
    {
        var volume = Math.Round(_plant.TankVolumes.GetValueOrDefault(tank.Id), 0);
        var level = tank.CapacityL <= 0 ? 0 : Math.Round(volume / tank.CapacityL * 12000m, 0);   // pretpostavljena visina 12 m
        return Task.FromResult(new TankReading(level, _plant.Settings.TemperatureC, _plant.TankDensities.GetValueOrDefault(tank.Id), volume, DateTime.UtcNow));
    }
}

public class SimulatedErpGateway : IErpGateway
{
    private readonly SimulatedPlant _plant; public SimulatedErpGateway(SimulatedPlant plant) => _plant = plant;
    public Task<ErpResult> SendAsync(string kind, string payloadJson, string messageId, CancellationToken ct = default)
    {
        if (!_plant.Settings.ErpOnline) return Task.FromResult(new ErpResult(false, "ERP nije dostupan (simulacija prekida veze)."));
        if (_plant.ErpMessages.Any(m => m.MessageId == messageId)) return Task.FromResult(new ErpResult(true, null));      // ponovljena isporuka iste poruke
        _plant.ErpMessages.Add(new ErpMessage(DateTime.UtcNow, kind, payloadJson, messageId));
        return Task.FromResult(new ErpResult(true, null));
    }
}

public class SimulatedFieldDevices : IFieldDevices
{
    private readonly SimulatedPlant _plant; public SimulatedFieldDevices(SimulatedPlant plant) => _plant = plant;
    public Task OpenBarrierAsync(CardReader gate, string reason, CancellationToken ct = default)
    { _plant.Log(gate == CardReader.ExitGate ? "Izlazna rampa" : "Ulazna rampa", $"Rampa podignuta ({reason})"); return Task.CompletedTask; }
    public Task SetTrafficLightAsync(Bay bay, LightPosition position, LightColor color, CancellationToken ct = default)
    {
        var current = _plant.Lights.GetValueOrDefault(bay.Id, ("Red", "Red"));
        var next = position == LightPosition.Entry ? (color.ToString(), current.Item2) : (current.Item1, color.ToString());
        if (next != current) _plant.Log($"Semafor {bay.Name}", $"{(position == LightPosition.Entry ? "ulaz" : "izlaz")}: {(color == LightColor.Green ? "zeleno" : "crveno")}");
        _plant.Lights[bay.Id] = next;
        return Task.CompletedTask;
    }
    public Task UpdateDriverDisplayAsync(DisplayContent content, CancellationToken ct = default) { _plant.Display = content; return Task.CompletedTask; }
}

public class SimulatedDocumentPrinter : IDocumentPrinter
{
    private readonly SimulatedPlant _plant; public SimulatedDocumentPrinter(SimulatedPlant plant) => _plant = plant;
    public Task PrintAsync(string address, string title, int copies, byte[] pdf, CancellationToken ct = default) { _plant.Log("Štampač", $"Odštampano: {title}"); return Task.CompletedTask; }
}
/// <summary>Probna oznaka pravog oblika; ne šalje se nigde.</summary>
public class SimulatedExciseGateway : IExciseGateway
{
    private readonly SimulatedPlant _plant; private readonly TimeProvider _clock; public SimulatedExciseGateway(SimulatedPlant plant, TimeProvider clock) { _plant = plant; _clock = clock; }
    public Task<string> SubmitAsync(ExciseDocument d, Tms.Domain.Rules.CountryPack pack, CancellationToken ct = default)
    {
        _plant.Log("Akciza", $"Predat dokument {d.Number}"); var year = _clock.GetUtcNow().Year % 100; var country = d.ConsignorNumber is { Length: >= 2 } c ? c[..2] : "XX";
        return Task.FromResult(pack.NumberPattern is null ? $"PROBA-{d.Id:000000}" : $"{year:00}{country}PROBA{d.Id:00000000000}0");
    }
}
public class SimulatedWebhookSender : IWebhookSender
{
    private readonly SimulatedPlant _plant; public SimulatedWebhookSender(SimulatedPlant plant) => _plant = plant;
    public Task SendAsync(OutboundJob job, CancellationToken ct = default) { _plant.Log("Webhook", $"Poslato: {job.Subject}"); return Task.CompletedTask; }
}
public class SimulatedEmailSender : IEmailSender
{
    private readonly SimulatedPlant _plant; public SimulatedEmailSender(SimulatedPlant plant) => _plant = plant;
    public Task SendAsync(OutboundJob job, IReadOnlyList<(string Name, byte[] Pdf)> files, CancellationToken ct = default) { _plant.Log("E-pošta", $"Poslato: {job.Subject}"); return Task.CompletedTask; }
}

public class SimulatedRailScale : IRailScale
{
    private readonly SimulatedPlant _plant; public SimulatedRailScale(SimulatedPlant plant) => _plant = plant;
    public Task<decimal> ReadAsync(TransportUnit wagon, CancellationToken ct = default)
    {
        var kg = Math.Round((wagon.TareKg + _plant.WagonContentKg.GetValueOrDefault(wagon.Id)) / 20m, 0) * 20m;      // podeok vage 20 kg
        _plant.Log("Železnička vaga", $"Vagon {wagon.RegistrationNumber}: {kg:0} kg");
        return Task.FromResult(kg);
    }
}

public class SimulatedArrivals : ISimulationHooks
{
    private readonly SimulatedPlant _plant; public SimulatedArrivals(SimulatedPlant plant) => _plant = plant;
    public void LoadedWagonArrived(int wagonId, decimal contentKg) => _plant.WagonContentKg[wagonId] = Math.Round(contentKg * (1 + _plant.Settings.ReceiptDeviationPercent / 100m), 0);
    // Brod i cevovod se u simulaciji završe za oko dva minuta, ma kolika bila količina.
    public void PumpStarted(int? sourceTankId, int? destinationTankId, decimal quantity, string label) =>
        _plant.Pumps.Add(new PumpRun { SourceTankId = sourceTankId, DestinationTankId = destinationTankId, Remaining = quantity, LitersPerSecond = Math.Max(_plant.Settings.FlowLitersPerSecond, quantity / 120m), Label = label });
    public void PumpStopped(string label) => _plant.Pumps.RemoveAll(p => p.Label == label);
}
