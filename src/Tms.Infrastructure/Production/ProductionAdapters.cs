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
// Adapteri za sistem automatike (računari protoka, rezervoari, rampe i semafori, vaga) su u folderu OpcUa.

/// <summary>Veza sa sistemom za akcizu nije napisana: svaka zemlja ima svoj pristup i traži prijavu. Oznaka se do tada upisuje ručno.</summary>
public class NationalExciseGateway : IExciseGateway
{
    public Task<string> SubmitAsync(ExciseDocument document, Tms.Domain.Rules.CountryPack pack, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("Akciza", "pristup sistemu nadležnog organa zemlje u kojoj je terminal (adresa, sertifikat, format poruka). Do tada upišite oznaku ručno.");
}
/// <summary>Knjiženje u SAP.</summary>
public class SapErpGateway : IErpGateway
{
    public Task<ErpResult> SendAsync(string kind, string payloadJson, string messageId, CancellationToken ct = default) =>
        throw new IntegrationNotImplementedException("ERP (SAP)", "specifikacija SAP-TMS interfejsa (format poruka, adresa, autentifikacija).");
}
