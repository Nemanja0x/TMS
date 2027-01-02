using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Funkcija: vozač na telefonu i utovar bez posade.</summary>
public sealed class DriverAppFeature : IFeature
{
    public const string ManageLinks = "driver.links", ManageUnattended = "unattended.manage";
    public static readonly (string Key, string Description)[] Permissions = { (ManageLinks, "Veze i podešavanja strane za vozača"), (ManageUnattended, "Rad terminala bez posade") };

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, DriverAppFeature>().AddSingleton<UnattendedClock>()
        .AddScoped<UnattendedService>().AddScoped<UnattendedWatch>().AddScoped<DriverLinkService>().AddScoped<DriverTripService>().AddScoped<CompartmentService>().AddScoped<TransportExport>();

    private readonly ITmsStore _store; private readonly DriverLinkService _links; private readonly UnattendedWatch _watch; private readonly TerminalService _terminal;
    public DriverAppFeature(ITmsStore store, DriverLinkService links, UnattendedWatch watch, TerminalService terminal) { _store = store; _links = links; _watch = watch; _terminal = terminal; }

    public IEnumerable<AttentionItem> Attention() => _store.Set<UnattendedAlert>().Where(a => a.TakenUtc == null).OrderBy(a => a.Id).ToList()
        .Select(a => new AttentionItem(AttentionLevel.Now, "unattended", a.Text, a.EscalatedUtc is null ? "Dežurni treba da preuzme upozorenje." : "Dežurni nije preuzeo upozorenje; prosleđeno je dalje.", "/bez-posade"));

    /// <summary>Bez imena vozača: odgovor može da ode modelu.</summary>
    public IEnumerable<FeatureTool> Tools() => new[]
    {
        new FeatureTool("vozaci_na_putu", "Vozila koja tek dolaze ili su na terminalu: termin, stanje naloga, da li je vozač otvorio svoju stranu, potvrdio bezbednosno obaveštenje i završio pregled cisterne.", Array.Empty<(string, string, string, bool)>(), _ => Coming(),
            new[] { "na putu", "vozaci dolaz", "on the way", "on the road", "drivers coming" })
    };
    private ToolAnswer Coming() => new("Vozači na putu", "/vozaci-na-putu", new() { "Nalog", "Vozilo", "Prevoznik", "Termin", "Stanje naloga", "Strana otvorena", "Obaveštenje potvrđeno", "Pregled cisterne" }, _links.Rows().Select(r => new List<string>
    {
        r.Number ?? "", r.Vehicle, r.Carrier, r.StartUtc is { } at ? _terminal.ToLocal(at).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "", r.Status is { } s ? Words.Of(Enum.Parse<ShipmentStatus>(s)) : "",
        r.Link is null ? "nema veze" : r.Link.LastUsedUtc is null ? "ne" : "da", r.SafetyConfirmed ? "da" : "ne", r.Check == "Done" ? "da" : "ne"
    }).ToList());

    public Task TickAsync(CancellationToken ct = default) => _watch.TickAsync(ct);
}
