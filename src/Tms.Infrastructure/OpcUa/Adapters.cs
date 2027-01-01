using System.Globalization;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.OpcUa;

// Adapteri priključaka nad OPC UA. Ugovor je isti kao u simulaciji, pa se ostatak servisa ne menja.
// Redosled koraka u razgovoru sa računarom protoka (komanda, potvrda, listić) je pretpostavljen i opisan u docs/opc-ua.md;
// kada stigne opis stvarnog interfejsa automatike, menja se ovaj fajl i CommandAsync/TicketAsync u OpcUaPlant.

/// <summary>Računari protoka preko sistema automatike.</summary>
public class OpcUaPresetController : IPresetController
{
    private readonly OpcUaPlant _plant;
    public OpcUaPresetController(OpcUaPlant plant) => _plant = plant;

    public async Task AuthorizeAsync(LoadAuthorization a, CancellationToken ct = default)
    {
        var arm = new OpcUaPlant.ArmDevice(a.ArmId, a.ArmName, new DeviceRef(DeviceKind.Arm, a.ArmName));
        _plant.EnsureAlive(arm.Device);
        var now = await _plant.ReadAsync(arm.Device, ct, "Connected", "State");
        if (!now[0].Good || !Convert.ToBoolean(now[0].Value, CultureInfo.InvariantCulture)) throw OpcUaPlant.Unavailable($"Računar protoka {a.ArmName} nije na vezi sa automatikom.");
        if (!now[1].Good) throw OpcUaPlant.Unavailable($"Stanje računara protoka {a.ArmName} nije poznato ({now[1].StatusText}).");
        if (Convert.ToInt32(now[1].Value, CultureInfo.InvariantCulture) != ArmState.Idle) throw new TmsException($"Računar protoka {a.ArmName} je zauzet.", 409);
        var result = await _plant.CommandAsync(arm, ArmCommand.Authorize, ct,
            ("CmdReference", a.Reference), ("CmdRecipe", a.RecipeNumber), ("CmdPreset", a.PresetQuantityL15), ("CmdDensity", a.Density15),
            ("CmdDirection", a.Direction == TransactionDirection.Dispatch ? 0 : 1));
        switch (result)
        {
            case ArmCommand.Accepted: return;
            case ArmCommand.Busy: throw new TmsException($"Računar protoka {a.ArmName} je zauzet.", 409);
            case ArmCommand.ControllerOffline: throw OpcUaPlant.Unavailable($"Računar protoka {a.ArmName} nije na vezi sa automatikom.");
            case ArmCommand.InvalidData: throw new TmsException($"Računar protoka {a.ArmName} je odbio podatke odobrenja (količina {a.PresetQuantityL15:0} L15, recept {a.RecipeNumber}).", 409);
            default: throw new TmsException($"Računar protoka {a.ArmName} je odbio odobrenje (šifra {result}).", 409);
        }
    }

    public async Task AbortAsync(int armId, string reason, CancellationToken ct = default)
    {
        var arm = _plant.Arms.FirstOrDefault(x => x.Id == armId) ?? throw new TmsException("Ruka nije poznata sistemu automatike.", 404);
        _plant.EnsureAlive(arm.Device);
        var result = await _plant.CommandAsync(arm, ArmCommand.Abort, ct);
        if (result == ArmCommand.NothingToAbort) throw new TmsException("Na toj ruci nema točenja u toku.", 409);
        if (result != ArmCommand.Accepted) throw new TmsException($"Računar protoka {arm.Name} je odbio prekid (šifra {result}).", 409);
    }

    /// <summary>Ruke na kojima je odobrenje ili točenje u toku, iz praćenih signala. Bez veze sa automatikom spisak je prazan.</summary>
    public Task<IReadOnlyList<ArmLiveStatus>> GetLiveStatusAsync(CancellationToken ct = default)
    {
        var live = new List<ArmLiveStatus>();
        foreach (var arm in _plant.Arms)
        {
            if (_plant.Cached(arm.Device, "State") is not { Good: true } state) continue;
            var value = Convert.ToInt32(state.Value, CultureInfo.InvariantCulture);
            if (value is not (ArmState.Authorized or ArmState.Loading)) continue;
            var reference = _plant.Cached(arm.Device, "Reference") is { Good: true } r ? Convert.ToString(r.Value, CultureInfo.InvariantCulture) ?? "" : "";
            live.Add(new ArmLiveStatus(arm.Id, reference, Quantity(arm.Device, "Preset"), Quantity(arm.Device, "Loaded"), true));
        }
        return Task.FromResult<IReadOnlyList<ArmLiveStatus>>(live);
    }

    private decimal Quantity(DeviceRef arm, string signal)
    {
        try { return _plant.Cached(arm, signal) is { Good: true } value ? _plant.Number(arm, signal, value) : 0; }
        catch (TmsException) { return 0; }
    }
}

/// <summary>Merenje nivoa u rezervoarima (TIS/TGS) preko sistema automatike.</summary>
public class OpcUaTankGauging : ITankGauging
{
    private static readonly string[] Signals = { "Level", "Temperature", "Density", "Volume" };
    private readonly OpcUaPlant _plant;
    public OpcUaTankGauging(OpcUaPlant plant) => _plant = plant;

    public async Task<TankReading> ReadAsync(Tank tank, CancellationToken ct = default)
    {
        var device = new DeviceRef(DeviceKind.Tank, tank.Name);
        if (_plant.Problem(device) is { } problem) throw OpcUaPlant.Unavailable($"Merenje rezervoara {tank.Name} nije dostupno. {problem}");
        // Čita se sa servera u trenutku poziva, ne iz praćenih vrednosti: merenje označava događaj (početak ili kraj operacije).
        var v = await _plant.ReadAsync(device, ct, Signals);
        for (var i = 0; i < Signals.Length; i++)
            if (!v[i].Good) throw OpcUaPlant.Unavailable($"Merenje rezervoara {tank.Name} nije dostupno: signal {Signals[i]} ima kvalitet {v[i].StatusText}.");
        return new TankReading(_plant.Number(device, "Level", v[0]), _plant.Number(device, "Temperature", v[1]), _plant.Number(device, "Density", v[2]), _plant.Number(device, "Volume", v[3]), DateTime.UtcNow);
    }
}

/// <summary>Rampe i semafori preko sistema automatike. Očitavanja kartica i kamere prima OpcUaPlant.</summary>
public class OpcUaFieldDevices : IFieldDevices
{
    private readonly OpcUaPlant _plant;
    public OpcUaFieldDevices(OpcUaPlant plant) => _plant = plant;

    public async Task OpenBarrierAsync(CardReader gate, string reason, CancellationToken ct = default)
    {
        var device = new DeviceRef(DeviceKind.Gate, gate.ToString());
        var current = await _plant.ReadAsync(device, ct, "OpenSeq");
        uint seq;
        try { seq = current[0].Good ? Convert.ToUInt32(current[0].Value, CultureInfo.InvariantCulture) : 0; } catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { seq = 0; }
        await _plant.WriteAsync(device, ct, ("OpenSeq", unchecked(seq + 1)));
    }

    public Task SetTrafficLightAsync(Bay bay, LightPosition position, LightColor color, CancellationToken ct = default) =>
        _plant.WriteAsync(new DeviceRef(DeviceKind.Bay, bay.Name), ct, (position == LightPosition.Entry ? "LightEntry" : "LightExit", color == LightColor.Green ? LightValue.Green : LightValue.Red));

    public Task UpdateDriverDisplayAsync(DisplayContent content, CancellationToken ct = default) => Task.CompletedTask;   // monitor reda je web stranica
}

/// <summary>Železnička vaga preko sistema automatike.</summary>
public class OpcUaRailScale : IRailScale
{
    private readonly OpcUaPlant _plant;
    public OpcUaRailScale(OpcUaPlant plant) => _plant = plant;

    public async Task<decimal> ReadAsync(TransportUnit wagon, CancellationToken ct = default)
    {
        if (_plant.Problem(OpcUaPlant.Scale) is { } problem) throw OpcUaPlant.Unavailable($"Vaga nije dostupna. {problem} Masa se može uneti ručno.");
        var v = await _plant.ReadAsync(OpcUaPlant.Scale, ct, "Weight", "Stable");
        if (!v[0].Good || !v[1].Good) throw OpcUaPlant.Unavailable($"Vaga nije dostupna ({(v[0].Good ? v[1] : v[0]).StatusText}). Masa se može uneti ručno.");
        if (!Convert.ToBoolean(v[1].Value, CultureInfo.InvariantCulture)) throw new TmsException("Vaga nije mirna; sačekajte da se očitavanje smiri pa ponovite.", 409);
        return _plant.Number(OpcUaPlant.Scale, "Weight", v[0]);
    }
}
