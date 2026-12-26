using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Tms.Api;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>
/// Kiosk za vozače stoji u čekaonici, pred vozačima, pa njegov ključ sme samo prijavu karticom i potvrdu naloga.
/// Ovi testovi pozivaju servis preko HTTP-a, onako kako ga zove kiosk, da se prava provere tamo gde se i primenjuju.
/// </summary>
public class KioskApiTests
{
    private const string KioskKey = "kljuc-kioska-za-test", DeviceKey = "kljuc-uredjaja-za-test";

    private static WebApplicationFactory<Program> Service() => new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
        .UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Integration:Mode", "Simulation")
        .UseSetting("Security:InitialAdminPassword", "Probna-Lozinka-Testa-2026")
        .UseSetting("Security:ApiKeys:0:Name", "kiosk-test").UseSetting("Security:ApiKeys:0:Key", KioskKey).UseSetting("Security:ApiKeys:0:Permissions:0", "kiosk")
        .UseSetting("Security:ApiKeys:1:Name", "uredjaji-test").UseSetting("Security:ApiKeys:1:Key", DeviceKey).UseSetting("Security:ApiKeys:1:Permissions:0", "devices"));

    private static HttpClient Client(WebApplicationFactory<Program> service, string? key)
    {
        var client = service.CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }
    private static async Task<JsonElement> Json(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    private static string[] Details(JsonElement failure) => failure.GetProperty("details").EnumerateArray().Select(d => d.GetString()!).ToArray();

    [Fact(DisplayName = "kiosk preko HTTP-a: ključ kioska prijavljuje vozilo karticom i potvrđuje nalog samo uz tu karticu")]
    public async Task PrijavaIPotvrda()
    {
        using var service = Service(); var kiosk = Client(service, KioskKey);

        var info = await Json(await kiosk.GetAsync("/api/kiosk/info"));
        Eq("Simulation", info.GetProperty("cardReader").GetString()); True(info.GetProperty("demoCards").GetArrayLength() >= 3, "kiosk u simulaciji nije dobio spisak kartica");

        var checkIn = await kiosk.PostAsJsonAsync("/api/kiosk/check-in", new { tagSerial = "TAG-1001" });
        Eq(HttpStatusCode.OK, checkIn.StatusCode);
        var shipment = (await Json(checkIn)).EnumerateArray().Single(); var id = shipment.GetProperty("shipmentId").GetInt32();
        True(shipment.GetProperty("pinRequired").GetBoolean() && shipment.GetProperty("segments").GetArrayLength() > 0, "nalog nema komore ili ne traži PIN");
        Eq(HttpStatusCode.NotFound, (await kiosk.PostAsJsonAsync("/api/kiosk/check-in", new { tagSerial = "NEMA-TAKVE" })).StatusCode);

        // Bez kartice i sa tuđom karticom nalog se ne potvrđuje ni uz ispravan PIN.
        foreach (var body in new object[] { new { shipmentId = id, pin = "1234" }, new { shipmentId = id, pin = "1234", tagSerial = "TAG-1002" } })
        {
            var refused = await kiosk.PostAsJsonAsync("/api/kiosk/confirm", body);
            Eq(HttpStatusCode.NotFound, refused.StatusCode); True(Details(await Json(refused)).SequenceEqual(new[] { "NOT_ON_CARD" }), "odbijanje nema oznaku NOT_ON_CARD");
        }
        // Pogrešan PIN: oznaka i broj preostalih pokušaja.
        var wrong = await kiosk.PostAsJsonAsync("/api/kiosk/confirm", new { shipmentId = id, pin = "0000", tagSerial = "TAG-1001" });
        Eq(HttpStatusCode.Forbidden, wrong.StatusCode); True(Details(await Json(wrong)).SequenceEqual(new[] { "PIN_INVALID", "PIN_LEFT_4" }), "pogrešan PIN nema oznake");

        var confirmed = await kiosk.PostAsJsonAsync("/api/kiosk/confirm", new { shipmentId = id, pin = "1234", tagSerial = "TAG-1001" });
        Eq(HttpStatusCode.OK, confirmed.StatusCode);
        var result = await Json(confirmed);
        True(result.GetProperty("queueNumber").GetInt32() > 0 && result.GetProperty("status").GetString() is { Length: > 0 }, "potvrda nije vratila redni broj i status");
        // Vozilo je u redu: kartica više ne nudi nalog.
        Eq(0, (await Json(await kiosk.PostAsJsonAsync("/api/kiosk/check-in", new { tagSerial = "TAG-1001" }))).GetArrayLength());
    }

    [Fact(DisplayName = "kiosk preko HTTP-a: ključ kioska ne otvara nijednu drugu adresu servisa, ni za čitanje")]
    public async Task KljucKioskaJeUzak()
    {
        using var service = Service(); var kiosk = Client(service, KioskKey);
        var routes = service.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api") == true && e.Metadata.GetMetadata<AnonymousAccess>() is null).ToList();
        True(routes.Count > 90, $"pronađeno je samo {routes.Count} adresa; test ne vidi ceo API");
        var open = new List<string>();
        foreach (var route in routes)
        {
            var path = System.Text.RegularExpressions.Regex.Replace(route.RoutePattern.RawText!, @"\{[^}]+\}", "1");
            foreach (var method in route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "GET" })
            {
                var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (method != "GET") request.Content = JsonContent.Create(new { });
                var status = (await kiosk.SendAsync(request)).StatusCode;
                if (path.StartsWith("/api/kiosk/")) True(status != HttpStatusCode.Forbidden && status != HttpStatusCode.Unauthorized, $"{method} {path} je kiosku zatvoren ({(int)status})");
                else if (status != HttpStatusCode.Forbidden) open.Add($"{method} {path} -> {(int)status}");
            }
        }
        True(open.Count == 0, "ključ kioska otvara: " + string.Join("; ", open));
        // Samo tri adrese nose pravo kioska.
        var kioskRoutes = routes.Where(e => e.Metadata.GetMetadata<NeedPermission>() is { } need && (need.Permission == "kiosk" || need.Alternative == "kiosk")).Select(e => e.RoutePattern.RawText).OrderBy(x => x).ToArray();
        True(kioskRoutes.SequenceEqual(new[] { "/api/kiosk/check-in", "/api/kiosk/confirm", "/api/kiosk/info" }), "pravo kioska nose: " + string.Join(", ", kioskRoutes));
    }

    [Fact(DisplayName = "kiosk preko HTTP-a: bez ključa i sa pogrešnim ključem nema pristupa; ključ uređaja radi kao i do sada")]
    public async Task OstaliKljucevi()
    {
        using var service = Service();
        Eq(HttpStatusCode.Unauthorized, (await Client(service, null).GetAsync("/api/kiosk/info")).StatusCode);
        Eq(HttpStatusCode.Unauthorized, (await Client(service, "pogresan-kljuc").PostAsJsonAsync("/api/kiosk/check-in", new { tagSerial = "TAG-1001" })).StatusCode);
        // Ključ sa pravom "devices" (strana Tok vozila, uređaji na terenu): kiosk adrese, čitanja i potvrda bez kartice rade kao pre.
        var devices = Client(service, DeviceKey);
        Eq(HttpStatusCode.OK, (await devices.GetAsync("/api/kiosk/info")).StatusCode);
        Eq(HttpStatusCode.OK, (await devices.GetAsync("/api/shipments")).StatusCode);
        var id = (await Json(await devices.PostAsJsonAsync("/api/kiosk/check-in", new { tagSerial = "TAG-1002" }))).EnumerateArray().Single().GetProperty("shipmentId").GetInt32();
        Eq(HttpStatusCode.OK, (await devices.PostAsJsonAsync("/api/kiosk/confirm", new { shipmentId = id, pin = "4321" })).StatusCode);
    }
}
