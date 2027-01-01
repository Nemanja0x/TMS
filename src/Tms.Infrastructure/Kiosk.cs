using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podešavanja kioska za vozače (odeljak "Kiosk" u podešavanjima servisa). Kiosk ih čita od servisa, pa se na samom kiosku ne podešava ništa osim ključa.</summary>
public class KioskOptions
{
    /// <summary>Naziv terminala u zaglavlju kioska; prazno = bez naziva.</summary>
    public string TerminalName { get; set; } = "";
    /// <summary>
    /// Kako kiosk čita karticu: "Keyboard" (čitač koji se računaru javlja kao tastatura), "Simulation" (kartica se bira na ekranu),
    /// ili "Auto": simulacija dok se uređaji na terenu simuliraju, inače čitač.
    /// </summary>
    public string CardReader { get; set; } = "Auto";
    /// <summary>Posle koliko sekundi bez dodira kiosk briše prikazane podatke i vraća se na početni ekran.</summary>
    public int IdleSeconds { get; set; } = 60;
    /// <summary>Koliko sekundi stoji završna poruka (redni broj, razlog odbijanja) pre povratka na početni ekran.</summary>
    public int ResultSeconds { get; set; } = 20;
}

public record KioskCard(string TagSerial, string Registration);
public record KioskInfo(string Terminal, bool Simulation, string CardReader, int IdleSeconds, int ResultSeconds, IReadOnlyList<KioskCard> DemoCards);

public class KioskService
{
    public const string ReaderKeyboard = "Keyboard", ReaderSimulation = "Simulation";
    private readonly ITmsStore _store; private readonly IntegrationModes _modes; private readonly KioskOptions _options;
    public KioskService(ITmsStore store, IntegrationModes modes, IOptions<KioskOptions> options) { _store = store; _modes = modes; _options = options.Value; }

    /// <summary>Naziv iz podešavanja kioska (ako jedan servis opslužuje više čekaonica), inače naziv terminala.</summary>
    private string Name() => _options.TerminalName.Trim() is { Length: > 0 } own ? own : _store.Set<TerminalSettings>().OrderBy(t => t.Id).FirstOrDefault()?.Name ?? "";

    public KioskInfo Info()
    {
        var simulated = _modes.Ports.TryGetValue("FieldDevices", out var mode) && mode == IntegrationMode.Simulation;
        var reader = _options.CardReader.Trim().ToLowerInvariant() switch
        {
            "simulation" => ReaderSimulation,
            "keyboard" => ReaderKeyboard,
            _ => simulated ? ReaderSimulation : ReaderKeyboard
        };
        // Spisak kartica ide samo kiosku čiji se čitač simulira (kartica se tada bira na ekranu). Kiosk sa pravim čitačem ga ne dobija.
        var cards = reader == ReaderSimulation
            ? _store.Set<TransportUnit>().Where(u => u.TagSerial != null && u.TagSerial != "").OrderBy(u => u.Id).ToList().Select(u => new KioskCard(u.TagSerial!, u.RegistrationNumber)).ToList()
            : new List<KioskCard>();
        return new KioskInfo(Name(), simulated, reader, Math.Clamp(_options.IdleSeconds, 15, 600), Math.Clamp(_options.ResultSeconds, 5, 120), cards);
    }
}
