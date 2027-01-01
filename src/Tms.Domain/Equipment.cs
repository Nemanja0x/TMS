namespace Tms.Domain;

// ---------- Oprema koja se povezuje neposredno, bez sistema automatike ----------
public enum DeviceProtocol { ModbusTcp, AccuLoad, MtSics, ToledoContinuous, VeederRoot }
/// <summary>Šta uređaj meri ili pokreće.</summary>
public enum EquipmentTarget { Tank, Scale, Arm, Bay, Gate }
/// <summary>Jedinice koje uređaj šalje. Servis ih svodi na litre, milimetre i stepene Celzijusa.</summary>
public enum DeviceUnits { Metric, Us }

public enum RegisterArea { Holding, Input, Coil, Discrete }
/// <summary>Pulse: izlaz se uključi na pola sekunde, pa isključi (otvaranje rampe).</summary>
public enum PointType { Int16, UInt16, Int32, UInt32, Float32, Float64, Bool, Text, Pulse }
/// <summary>Redosled bajtova broja koji zauzima više registara. ABCD je redosled iz opisa protokola; ostali se sreću u praksi.</summary>
public enum WordOrder { ABCD, CDAB, BADC, DCBA }

/// <summary>Gde u uređaju stoji jedan signal i kako se čita.</summary>
public class EquipmentPoint
{
    /// <summary>Naziv signala bez vrste uređaja, npr. "Level" za rezervoar.</summary>
    public string Signal { get; set; } = "";
    public RegisterArea Area { get; set; }
    /// <summary>Adresa od nule, onako kako ide kroz mrežu. Registar koji uputstvo piše kao 40001 ovde je Holding 0.</summary>
    public int Address { get; set; }
    public PointType Type { get; set; }
    public WordOrder Order { get; set; }
    /// <summary>Koliko registara zauzima tekst.</summary>
    public int Length { get; set; }
    /// <summary>Vrednost u servisu = vrednost iz uređaja × Scale + Offset.</summary>
    public decimal Scale { get; set; } = 1m;
    public decimal Offset { get; set; }
    /// <summary>Koji bit registra, kada je signal jedan bit statusne reči.</summary>
    public int? Bit { get; set; }
    /// <summary>Vrednost signala pri kojoj je izlaz uključen, npr. 2 za zeleno svetlo.</summary>
    public int? Match { get; set; }
}

/// <summary>
/// Uređaj sa kojim servis razgovara neposredno. Dok čovek ne uporedi očitavanje sa pokazivačem na uređaju i ne potvrdi ga,
/// uređaj se ne koristi u radu; svaka izmena veze ili opisa signala poništava tu potvrdu.
/// </summary>
public class Equipment : Entity
{
    public string Name { get; set; } = "";
    public DeviceProtocol Protocol { get; set; }
    public EquipmentTarget Target { get; set; }
    /// <summary>Rezervoar, ruka ili ostrvo; za rampu redni broj iz CardReader; prazno za vagu.</summary>
    public int? TargetId { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 502;
    /// <summary>Adresa uređaja na vezi: Modbus jedinica, broj ruke ili broj rezervoara u konzoli.</summary>
    public int UnitId { get; set; } = 1;
    public DeviceUnits Units { get; set; }
    public int PollMs { get; set; } = 2000;
    public int TimeoutMs { get; set; } = 2000;
    public bool Active { get; set; } = true;
    public List<EquipmentPoint> Points { get; set; } = new();
    public string? Note { get; set; }
    public DateTime? VerifiedUtc { get; set; }
    public string? VerifiedBy { get; set; }
    /// <summary>Šta je upoređeno pri potvrdi, npr. "Volume: uređaj 12500, pokazivač 12498".</summary>
    public string? VerifiedNote { get; set; }
}
