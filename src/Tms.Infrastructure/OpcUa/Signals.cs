namespace Tms.Infrastructure.OpcUa;

// =====================================================================================
// SIGNALI: šta servis razmenjuje sa sistemom automatike preko OPC UA.
//
// Ovde je spisak signala onako kako ih servis vidi (logička imena). Gde koji signal živi na serveru
// automatike (adresa čvora) kaže mapa u podešavanjima (SignalMap): to je deo koji se popunjava kada
// stigne spisak adresa sa terminala. Probni server (tools/Tms.PlantEmulator) pravi čvorove iz istog spiska.
// =====================================================================================

public enum SignalType { Bool, Int32, UInt32, Double, String, DateTime }

/// <param name="Key">Logičko ime: vrsta uređaja i signal, npr. "Arm.State".</param>
/// <param name="FromTms">Signal upisuje servis (komanda); ostale upisuje automatika, a servis ih čita.</param>
public record SignalDef(string Key, SignalType Type, bool FromTms, string Description)
{
    public string Kind => Key[..Key.IndexOf('.')];
    public string Name => Key[(Key.IndexOf('.') + 1)..];
}

/// <summary>Vrste uređaja. Uređaj je vrsta i naziv iz master podataka (ruka, rezervoar, ostrvo) ili stalno ime (čitač, vaga).</summary>
public static class DeviceKind
{
    public const string Plant = "Plant", Arm = "Arm", Tank = "Tank", Bay = "Bay", Gate = "Gate", Lpr = "Lpr", Scale = "Scale";
}

/// <summary>Stanje ruke kako ga javlja automatika.</summary>
public static class ArmState
{
    public const int Idle = 0, Authorized = 1, Loading = 2, TicketReady = 3, Fault = 9;
}

/// <summary>Komande računaru protoka i odgovori na njih.</summary>
public static class ArmCommand
{
    public const int Authorize = 1, Abort = 2;
    public const int Accepted = 1, Busy = 2, NothingToAbort = 3, InvalidData = 4, ControllerOffline = 5;
}

public static class LightValue { public const int Red = 1, Green = 2; }

public static class SignalCatalog
{
    public static readonly IReadOnlyList<SignalDef> All = new SignalDef[]
    {
        new("Plant.Heartbeat", SignalType.UInt32, false, "Brojač koji automatika uvećava bar jednom u sekundi; po njemu servis zna da su podaci živi."),

        // Računar protoka na ruci: stanje
        new("Arm.Connected", SignalType.Bool, false, "Automatika ima vezu sa računarom protoka."),
        new("Arm.State", SignalType.Int32, false, "0 slobodna, 1 odobreno, 2 toči, 3 završeno (listić čeka potvrdu), 9 greška."),
        new("Arm.Reference", SignalType.String, false, "Oznaka odobrenja koje je na ruci."),
        new("Arm.Preset", SignalType.Double, false, "Zadata količina, L na 15 °C."),
        new("Arm.Loaded", SignalType.Double, false, "Do sada natočeno, L na 15 °C."),
        // Računar protoka na ruci: komanda (servis upiše podatke, pa uveća CmdSeq) i odgovor
        new("Arm.CmdReference", SignalType.String, true, "Oznaka odobrenja."),
        new("Arm.CmdRecipe", SignalType.Int32, true, "Broj recepta."),
        new("Arm.CmdPreset", SignalType.Double, true, "Zadata količina, L na 15 °C."),
        new("Arm.CmdDensity", SignalType.Double, true, "Gustina na 15 °C, kg/m³."),
        new("Arm.CmdDirection", SignalType.Int32, true, "0 otprema (utovar), 1 prijem (istovar)."),
        new("Arm.CmdCode", SignalType.Int32, true, "1 odobri, 2 prekini."),
        new("Arm.CmdSeq", SignalType.UInt32, true, "Redni broj komande; promena znači novu komandu."),
        new("Arm.AckSeq", SignalType.UInt32, false, "Redni broj komande na koju je automatika odgovorila."),
        new("Arm.AckResult", SignalType.Int32, false, "1 prihvaćeno, 2 ruka zauzeta, 3 nema šta da se prekine, 4 neispravni podaci, 5 računar protoka nije na vezi."),
        // Merni listić
        new("Arm.TicketSeq", SignalType.UInt32, false, "Redni broj listića; promena znači nov listić. Automatika ga uvećava tek kada su ostala polja listića upisana."),
        new("Arm.TicketReference", SignalType.String, false, "Oznaka odobrenja na koje se listić odnosi."),
        new("Arm.TicketGross", SignalType.Double, false, "Bruto zapremina, L."),
        new("Arm.TicketNet", SignalType.Double, false, "Neto zapremina, L na 15 °C."),
        new("Arm.TicketMass", SignalType.Double, false, "Masa, kg."),
        new("Arm.TicketDensity", SignalType.Double, false, "Gustina, kg/m³."),
        new("Arm.TicketTemperature", SignalType.Double, false, "Temperatura, °C."),
        new("Arm.TicketStarted", SignalType.DateTime, false, "Početak točenja (UTC)."),
        new("Arm.TicketEnded", SignalType.DateTime, false, "Kraj točenja (UTC)."),
        new("Arm.TicketCompleted", SignalType.Bool, false, "Točenje je završeno redovno (nije prekinuto)."),
        new("Arm.TicketValid", SignalType.Bool, false, "Merenje je ispravno."),
        new("Arm.TicketFault", SignalType.String, false, "Opis greške, ako je ima."),
        new("Arm.TicketAck", SignalType.UInt32, true, "Redni broj listića koji je servis preuzeo i proknjižio."),

        // Merenje rezervoara
        new("Tank.Level", SignalType.Double, false, "Nivo, mm."),
        new("Tank.Temperature", SignalType.Double, false, "Temperatura, °C."),
        new("Tank.Density", SignalType.Double, false, "Gustina na 15 °C, kg/m³."),
        new("Tank.Volume", SignalType.Double, false, "Zapremina, L."),

        // Ostrvo: semafori i čitač kartica
        new("Bay.LightEntry", SignalType.Int32, true, "Semafor na ulazu ostrva: 1 crveno, 2 zeleno."),
        new("Bay.LightExit", SignalType.Int32, true, "Semafor na izlazu ostrva: 1 crveno, 2 zeleno."),
        new("Bay.CardSeq", SignalType.UInt32, false, "Redni broj očitavanja na čitaču ostrva."),
        new("Bay.Card", SignalType.String, false, "Serijski broj poslednje očitane kartice."),

        // Rampe sa čitačima: EntryBarrier, DocumentDesk, ExitGate
        new("Gate.OpenSeq", SignalType.UInt32, true, "Nalog za otvaranje rampe; svaka promena je jedno otvaranje."),
        new("Gate.CardSeq", SignalType.UInt32, false, "Redni broj očitavanja na čitaču."),
        new("Gate.Card", SignalType.String, false, "Serijski broj poslednje očitane kartice."),

        // Kamera za tablice na ulazu
        new("Lpr.Seq", SignalType.UInt32, false, "Redni broj očitavanja."),
        new("Lpr.Plate", SignalType.String, false, "Poslednja očitana registracija."),

        // Železnička vaga
        new("Scale.Weight", SignalType.Double, false, "Masa na vagi, kg."),
        new("Scale.Stable", SignalType.Bool, false, "Očitavanje je mirno."),
    };

    public static readonly IReadOnlyDictionary<string, SignalDef> ByKey = All.ToDictionary(s => s.Key);
    public static IEnumerable<SignalDef> Of(string kind) => All.Where(s => s.Kind == kind);
}

/// <summary>Podešavanja OPC UA veze i mape signala (odeljak Integration:OpcUa).</summary>
public class OpcUaOptions
{
    /// <summary>Adresa servera automatike, npr. opc.tcp://pcs7-server:4840. Prazno samo kada su svi uređaji povezani neposredno.</summary>
    public string EndpointUrl { get; set; } = "";
    /// <summary>"None" (bez zaštite, samo za probu u zatvorenoj mreži) ili "Basic256Sha256" (potpis i šifrovanje).</summary>
    public string SecurityPolicy { get; set; } = "None";
    /// <summary>Korisnik na serveru automatike; prazno = bez prijave (anonimno).</summary>
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>Folder sa sertifikatom servisa (own) i sertifikatima servera kojima se veruje (trusted). Relativna putanja je u odnosu na folder servisa.</summary>
    public string CertificateFolder { get; set; } = "pki";
    /// <summary>Prihvati bilo koji sertifikat servera. Samo za puštanje u rad; u redovnom radu sertifikat servera ide u folder trusted.</summary>
    public bool TrustAnyServerCertificate { get; set; }
    /// <summary>Na koliko automatika javlja promene (ms).</summary>
    public int PublishingIntervalMs { get; set; } = 500;
    /// <summary>Koliko se čeka odgovor na čitanje ili upis (ms).</summary>
    public int RequestTimeoutMs { get; set; } = 5000;
    /// <summary>Koliko se čeka da automatika potvrdi komandu (odobrenje, prekid) (ms).</summary>
    public int CommandTimeoutMs { get; set; } = 5000;
    /// <summary>Najduža pauza između pokušaja povezivanja (s); prvi pokušaj je posle 1 s.</summary>
    public int ReconnectMaxSeconds { get; set; } = 30;
    /// <summary>Posle koliko sekundi bez promene brojača Plant.Heartbeat podaci važe za zamrznute; 0 = brojač se ne koristi.</summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// Adrese čvorova po signalu, sa {tag} na mestu oznake uređaja: "Arm.State": "ns=3;s=\"DB_TMS\".\"Arm\"[{tag}].\"State\"".
    /// Signal koga ovde nema ima adresu ns=2;s=Vrsta.{tag}.Signal (tako ih pravi probni server).
    /// </summary>
    public Dictionary<string, string> Nodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Oznaka uređaja u automatici kada nije ista kao naziv u master podacima: "Arm/FKIC A1L-1": "LA01", "Tank/T1": "TK-101".</summary>
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Puna adresa za jedan signal jednog uređaja, kada ne prati obrazac: "Arm/FKIC A1L-1/State": "ns=3;s=...".</summary>
    public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Faktor za signal čija jedinica u automatici nije ona iz spiska: vrednost iz automatike × faktor = vrednost u servisu
    /// (pri upisu obrnuto). Npr. nivo u metrima: "Tank.Level": 1000.
    /// </summary>
    public Dictionary<string, decimal> Scales { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Uređaj u mapi: vrsta i naziv. Uređaji kojih ima po jedan (vaga, kamera, postrojenje) imaju prazan naziv.</summary>
public readonly record struct DeviceRef(string Kind, string Name)
{
    public override string ToString() => Name.Length == 0 ? Kind : $"{Kind} {Name}";
}

/// <summary>Prevodi logički signal uređaja u adresu čvora na serveru automatike.</summary>
public class SignalMap
{
    private readonly OpcUaOptions _options; private readonly Devices.DeviceHub? _devices;
    public SignalMap(OpcUaOptions options, Devices.DeviceHub? devices = null) { _options = options; _devices = devices; }

    public string NodeId(DeviceRef device, string signal)
    {
        var key = $"{device.Kind}.{signal}";
        if (!SignalCatalog.ByKey.ContainsKey(key)) throw new ArgumentException($"Signal {key} nije u spisku signala.");
        if (_devices?.NodeId(device, signal) is { } direct) return direct;
        if (_options.Overrides.TryGetValue($"{device.Kind}/{device.Name}/{signal}", out var exact) && exact.Length > 0) return exact;
        var tag = _options.Tags.TryGetValue($"{device.Kind}/{device.Name}", out var mapped) && mapped.Length > 0 ? mapped : device.Name;
        if (_options.Nodes.TryGetValue(key, out var template) && template.Length > 0) return template.Replace("{tag}", tag);
        return tag.Length == 0 ? $"ns=2;s={device.Kind}.{signal}" : $"ns=2;s={device.Kind}.{tag}.{signal}";
    }

    /// <summary>Uređaj povezan neposredno već daje vrednosti u jedinicama servisa.</summary>
    public decimal Scale(DeviceRef device, string signal) => _devices?.NodeId(device, signal) is not null ? 1m :
        _options.Scales.TryGetValue($"{device.Kind}.{signal}", out var factor) && factor != 0 ? factor : 1m;

    /// <summary>Sve adrese jednog uređaja: za pretplatu i za spisak koji se šalje inženjerima automatike.</summary>
    public IEnumerable<(SignalDef Signal, string NodeId)> NodesOf(DeviceRef device) =>
        SignalCatalog.Of(device.Kind).Select(s => (s, NodeId(device, s.Name)));
}
