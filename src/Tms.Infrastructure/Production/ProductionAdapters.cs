using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Production;

/// <summary>Port je prebačen u produkcioni režim, a adapter za stvarni sistem još nije napisan.</summary>
public class IntegrationNotImplementedException : Exception
{
    public IntegrationNotImplementedException(string port, string whatIsNeeded)
        : base($"Produkcioni adapter za '{port}' nije implementiran. Potrebno: {whatIsNeeded}") { }
}

// Svaka klasa ispod je mesto gde se priključuje stvarni sistem. Ugovor (interfejs) je isti kao u simulaciji,
// pa se ostatak servisa ne menja. Dok adapter nije napisan, poziv vraća jasnu grešku umesto lažnog uspeha.

/// <summary>Računari protoka preko sistema automatike (OPC UA).</summary>
public class OpcUaPresetController : IPresetController
{
    private const string Needed = "OPC UA klijent, adrese čvorova za zadatu količinu, recept, start/stop i povratak mernog listića; listić se prosleđuje u IFieldEvents.OnMeterTicketAsync.";
    public Task AuthorizeAsync(LoadAuthorization a, CancellationToken ct = default) => throw new IntegrationNotImplementedException("Računar protoka", Needed);
    public Task AbortAsync(int armId, string reason, CancellationToken ct = default) => throw new IntegrationNotImplementedException("Računar protoka", Needed);
    public Task<IReadOnlyList<ArmLiveStatus>> GetLiveStatusAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ArmLiveStatus>>(Array.Empty<ArmLiveStatus>());
}

/// <summary>Merenje nivoa u rezervoarima (TIS/TGS) preko OPC UA.</summary>
public class OpcUaTankGauging : ITankGauging
{
    public Task<TankReading> ReadAsync(Tank tank, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("Merenje rezervoara", "OPC UA čvorovi za nivo, temperaturu, gustinu i zapreminu po rezervoaru.");
}

/// <summary>Knjiženje u SAP.</summary>
public class SapErpGateway : IErpGateway
{
    public Task<ErpResult> SendAsync(string kind, string payloadJson, string messageId, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("ERP (SAP)", "specifikacija SAP-TMS interfejsa (format poruka, adresa, autentifikacija).");
}

/// <summary>Rampe, semafori i LCD displej preko sistema automatike.</summary>
public class OpcUaFieldDevices : IFieldDevices
{
    private const string Needed = "OPC UA čvorovi za rampe i semafore; očitavanja kartica i LPR kamere prosleđuju se u FieldEventService.";
    public Task OpenBarrierAsync(CardReader gate, string reason, CancellationToken ct = default) => throw new IntegrationNotImplementedException("Rampe", Needed);
    public Task SetTrafficLightAsync(Bay bay, LightPosition position, LightColor color, CancellationToken ct = default) => throw new IntegrationNotImplementedException("Semafori", Needed);
    public Task UpdateDriverDisplayAsync(DisplayContent content, CancellationToken ct = default) => Task.CompletedTask;   // monitor reda je web stranica
}

/// <summary>Štampa na mrežni štampač.</summary>
public class NetworkDocumentPrinter : IDocumentPrinter
{
    public Task PrintAsync(Document document, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("Štampač", "izbor načina štampe (HTML u PDF pa na red štampača) i naziv štampača po mestu štampe.");
}

/// <summary>Železnička vaga preko OPC UA.</summary>
public class OpcUaRailScale : IRailScale
{
    public Task<decimal> ReadAsync(TransportUnit wagon, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("Železnička vaga", "OPC UA čvor sa stabilnom masom na vagi; do tada se masa može uneti ručno.");
}
