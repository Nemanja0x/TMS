using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Api;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Roba više vlasnika, naplata usluga i portal (docs/plan-proizvoda.md, drugi krug).</summary>
public class OwnerTests
{
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = new(2026, 3, 10, 8, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class World : IDisposable
    {
        public readonly ServiceProvider Sp; public readonly Clock Clock = new(); public readonly ITmsStore Store;
        public World()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
            Sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).AddSingleton<TimeProvider>(Clock).BuildServiceProvider();
            SeedData.Run(Sp); SimulationBootstrap.Sync(Sp, false); Store = Get<ITmsStore>();
            Get<TerminalService>().Save(new TerminalSettings { Name = "T", Currency = "EUR", TimeZone = "Etc/UTC", DocumentLanguage = "sr" });
        }
        public T Get<T>() where T : notnull => Sp.GetRequiredService<T>();
        public Tank Tank(string name) => Store.Set<Tank>().First(t => t.Name == name);
        public Company Company(string code) => Store.Set<Company>().First(c => c.ExternalId == code);
        public Order Order(string code) => Store.Set<Order>().First(o => o.ExternalId == code);
        public decimal Stock(Company c, string tank) { var t = Tank(tank).Id; return Store.Set<Sublot>().Where(s => s.OwnerId == c.Id && s.TankId == t).Sum(s => s.RemainingQuantity); }
        public Sublot Give(Company c, string tank, decimal quantity) { Tank(tank).Commingled = true; return Get<StockService>().CreateSublot(Tank(tank), quantity, "test", null, c.Id, SublotKind.Receipt); }
        /// <summary>Prvi demo nalog od čekaonice do kraja: komora 1 SO-9001, komora 2 SO-9002 i SO-9003 zajedno, komora 3 benzin.</summary>
        public async Task<Shipment> Load()
        {
            var id = await Enqueue(); var entry = Store.Set<QueueEntry>().First(e => e.ShipmentId == id);
            await Get<FieldEventService>().OnPlateReadAsync("NI-123 AA"); await Get<FieldEventService>().OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId);
            foreach (var c in new[] { 1, 2, 3 }) await Get<LoadingService>().StartAsync(entry.BayId!.Value, c, null);
            var plant = Get<SimulatedPlant>();
            for (var i = 0; i < 200 && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await Get<FieldEventService>().OnMeterTicketAsync(ticket);
            // Simulirano postrojenje meri po stvarnom satu; ovde je utovar završen po satu testa.
            foreach (var t in Store.Set<Transaction>().Where(t => t.ShipmentId == id).ToList()) t.StartedUtc = t.EndedUtc = Clock.Now.UtcDateTime;
            return Store.Get<Shipment>(id);
        }
        public async Task<int> Enqueue() { var id = Get<QueueService>().CheckIn("TAG-1001").Single().ShipmentId; await Get<QueueService>().ConfirmAsync(id, "1234"); return id; }
        /// <summary>Promet se mora slagati sa zalihama: od praznog terminala do sada zbir promena daje baš ono što je u sublot-ovima.</summary>
        public void Balanced()
        {
            var all = Get<OwnershipService>().MovementsSince(DateTime.MinValue);
            foreach (var g in Store.Set<Sublot>().ToList().GroupBy(s => (s.OwnerId, s.MaterialId)))
                Eq(g.Sum(s => s.RemainingQuantity), all.Where(m => (m.OwnerId, m.MaterialId) == g.Key).Sum(m => m.Quantity), $"vlasnik {g.Key.OwnerId}, materijal {g.Key.MaterialId}:");
        }
        public void Dispose() => Sp.Dispose();
    }

    [Fact(DisplayName = "više vlasnika: roba se skida samo svom vlasniku, sa više sublot-ova, i kada se toči u zajedničku komoru")]
    public async Task OtpremaPoVlasniku()
    {
        using var w = new World(); var jug = w.Company("2002"); var vip = w.Company("2003"); var terminal = w.Company("1000");
        w.Give(jug, "T1", 2000); w.Give(jug, "T1", 2500); w.Give(vip, "T1", 9000); var before = w.Stock(terminal, "T1");
        w.Order("SO-9002").StockOwnerId = jug.Id;
        // Kupac ima 4.500 L, a nalog traži 5.000: nalog stoji dok roba ne stigne.
        var id = w.Get<QueueService>().CheckIn("TAG-1001").Single().ShipmentId; var finding = w.Get<LiftingService>().Check(id).Findings.Single();
        True(finding.Blocking && finding.Code.StartsWith("STOCK:") && finding.Overrun == 500, "nedostatak zalihe nije prijavljen");
        Throws<TmsException>(() => w.Get<LiftingService>().Ensure(id), "nije odobren");
        w.Give(jug, "T1", 1000);
        var s = await w.Load(); decimal Loaded(string order) => s.Segments.Single(x => x.OrderId == w.Order(order).Id).LoadedQuantity;
        Eq(5000m, Math.Round(Loaded("SO-9003") + Loaded("SO-9002") - 3000)); Eq(5500 - Loaded("SO-9002"), w.Stock(jug, "T1"), "zaliha kupca:");
        Eq(9000m, w.Stock(vip, "T1"), "tuđa zaliha je dirana:"); Eq(before - Loaded("SO-9001") - Loaded("SO-9003"), w.Stock(terminal, "T1"), "zaliha terminala:");
        True(w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).ToList().Sum(t => t.Draws.Count(d => d.ForOwnerId == jug.Id && d.MaterialId == w.Tank("T1").MaterialId)) == 3, "roba nije uzeta redom sa sva tri sublot-a");
        w.Balanced();
        // Poništavanje vraća robu istom vlasniku.
        foreach (var t in w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).ToList()) w.Get<ShipmentService>().ReverseTransaction(t.Id);
        Eq(5500m, w.Stock(jug, "T1")); Eq(before, w.Stock(terminal, "T1")); w.Balanced();
    }

    [Fact(DisplayName = "više vlasnika: izuzetak dozvoljava utovar bez zalihe, a višak ostaje neraspoređen umesto da se uzme tuđa roba")]
    public async Task BezZalihe()
    {
        using var w = new World(); var jug = w.Company("2002"); w.Give(jug, "T1", 1000); w.Order("SO-9002").StockOwnerId = jug.Id;
        var id = w.Get<QueueService>().CheckIn("TAG-1001").Single().ShipmentId; w.Get<LiftingService>().Waive(id, "prijem je u toku");
        await w.Load();
        Eq(1000m, w.Stock(jug, "T1")); var pending = w.Get<StockService>().PendingAssignment(); True(JsonSerializer.Serialize(pending).Length > 10, "količina nije prijavljena za dodelu");
        True(w.Store.Set<Transaction>().ToList().SelectMany(t => t.Unassigned).Single().ForOwnerId == jug.Id, "neraspoređena količina nema vlasnika"); w.Balanced();
    }

    [Fact(DisplayName = "više vlasnika: rezervoar jednog vlasnika ne prima tuđu robu; prenos vlasništva i podela razlike")]
    public void PrenosIRazlika()
    {
        using var w = new World(); var o = w.Get<OwnershipService>(); var jug = w.Company("2002"); var terminal = w.Company("1000"); var t1 = w.Tank("T1");
        OwnershipTransferInput Move(decimal q) => new(terminal.Id, jug.Id, t1.Id, q, "UG-1", null);
        Throws<TmsException>(() => o.Transfer(Move(100)), "samo robu svog vlasnika");
        t1.Commingled = true; var total = w.Stock(terminal, "T1");
        Throws<TmsException>(() => o.Transfer(Move(total + 1)), "slobodno");
        o.Transfer(Move(total / 4)); Eq(total / 4, w.Stock(jug, "T1"));
        Throws<TmsException>(() => w.Get<MasterDataService>().Save(new Tank { Id = t1.Id, Name = t1.Name, MaterialId = t1.MaterialId, OwnerId = t1.OwnerId, CapacityL = t1.CapacityL }), "drugog vlasnika");
        var loss = o.ShareDifference(t1.Id, -1000, "merenje"); Eq(1000m, loss.Sum(a => a.Quantity)); Eq(total / 4 - 250, w.Stock(jug, "T1")); Eq(total * 3 / 4 - 750, w.Stock(terminal, "T1"));
        o.ShareDifference(t1.Id, 401, null); Eq(total - 599, w.Stock(jug, "T1") + w.Stock(terminal, "T1"));
        w.Balanced();
        var b = o.Balance(w.Clock.Now.UtcDateTime.AddDays(-1), w.Clock.Now.UtcDateTime.AddDays(1), jug.Id).Single(); Eq(b.Closing, b.Opening + b.Receipts + b.Returns + b.Dispatches + b.Ownership + b.Adjustments);
        Eq(total / 4, b.Ownership); Eq(w.Stock(jug, "T1"), b.Closing);
    }

    [Fact(DisplayName = "uslužno aditiviranje: kupac koji je doneo svoj aditiv troši svoj, ostali aditiv terminala")]
    public async Task Aditiv()
    {
        using var w = new World(); var jug = w.Company("2002"); var terminal = w.Company("1000"); var additive = w.Store.Set<Material>().First(m => m.Code == "M-ADD"); var arm = w.Store.Set<Arm>().ToList().First(a => a.Tanks.Any(t => t.MaterialId == additive.Id));
        var tank = w.Store.Get<Tank>(arm.Tanks.First(t => t.MaterialId == additive.Id).TankId).Name; w.Give(jug, "T1", 20_000); w.Give(jug, tank, 100); w.Order("SO-9002").StockOwnerId = jug.Id;
        var before = w.Stock(terminal, tank); var s = await w.Load(); var fuel = s.Segments.Single(x => x.OrderId == w.Order("SO-9002").Id).LoadedQuantity;
        Eq(100 - Math.Round(fuel * 0.0003m, 3), Math.Round(w.Stock(jug, tank), 3)); True(w.Stock(terminal, tank) < before, "ostali nalozi nisu trošili aditiv terminala"); w.Balanced();
    }

    [Fact(DisplayName = "obračun: količine i cene po uslugama, izdat obračun se ne menja i ne izdaje dvaput")]
    public async Task Obracun()
    {
        using var w = new World(); var b = w.Get<BillingService>(); var jug = w.Company("2002");
        w.Clock.Now = new(2026, 3, 11, 8, 0, 0, TimeSpan.Zero); w.Give(jug, "T1", 100_000); w.Order("SO-9002").StockOwnerId = jug.Id;
        w.Clock.Now = new(2026, 3, 20, 8, 0, 0, TimeSpan.Zero); var s = await w.Load(); var loaded = s.Segments.Single(x => x.OrderId == w.Order("SO-9002").Id).LoadedQuantity;
        ServiceContract Contract() => new() { Number = "UG-1", CustomerId = jug.Id, ValidFrom = new(2026, 1, 1), TaxPercent = 20, Prices = new()
        {
            new() { Service = ServiceKind.Throughput, Price = 10, Tiers = new() { new() { From = 2, Price = 5 } } }, new() { Service = ServiceKind.Receipt, Price = 1 }, new() { Service = ServiceKind.Storage, Price = 0.1m },
            new() { Service = ServiceKind.AdditiveDosing, Price = 2 }, new() { Service = ServiceKind.AdditiveSupply, Price = 3 }, new() { Service = ServiceKind.MonthlyFee, Price = 500 }, new() { Service = ServiceKind.MinimumThroughput, Price = 4, Allowance = 50 }
        } };
        var c = b.Save(Contract());
        Throws<TmsException>(() => b.Save(Contract()), "istog vlasnika u istom periodu");
        Throws<TmsException>(() => b.Issue(c.Id, 2026, 3), "kada se period završi");
        w.Clock.Now = new(2026, 4, 2, 8, 0, 0, TimeSpan.Zero);
        var p = b.Preview(c.Id, 2026, 3); decimal Sum(ServiceKind k) => p.Lines.Where(l => l.Service == k).Sum(l => l.Amount); decimal Two(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero); var m3 = loaded / 1000m;
        Eq(20 + Two((m3 - 2) * 5), Sum(ServiceKind.Throughput)); Eq(100m, Sum(ServiceKind.Receipt)); Eq(Two((9 * 100 + 12 * (100 - m3)) * 0.1m), Sum(ServiceKind.Storage), "skladištenje:");       // 9 punih dana pre utovara, 12 posle
        Eq(Two(m3 * 2), Sum(ServiceKind.AdditiveDosing)); Eq(Two(Math.Round(m3 * 0.3m, 3) * 3), Sum(ServiceKind.AdditiveSupply)); Eq(500m, Sum(ServiceKind.MonthlyFee)); Eq(Two((50 - m3) * 4), Sum(ServiceKind.MinimumThroughput));
        Eq(p.Lines.Sum(l => l.Amount), p.Net); Eq(Two(p.Net * 1.2m), p.Total);
        Eq(100m, p.Details.Where(d => d.Service == ServiceKind.Receipt).Sum(d => d.Quantity));

        var issued = b.Issue(c.Id, 2026, 3); Eq(p.Net, issued.Net); True(b.Recheck(issued.Id).Same, "isti zapisi daju drugi iznos");
        Throws<TmsException>(() => b.Issue(c.Id, 2026, 3), "već izdat"); Throws<TmsException>(() => b.Delete(c.Id), "izdati obračuni");
        using (var zip = new ZipArchive(new MemoryStream(b.Export(issued, x => x)))) foreach (var part in zip.Entries) { using var stream = part.Open(); System.Xml.Linq.XDocument.Load(stream); }
        // Utovar poništen posle izdavanja ne menja obračun, ali se razlika vidi.
        foreach (var t in w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).ToList()) w.Get<ShipmentService>().ReverseTransaction(t.Id);
        True(!b.Recheck(issued.Id).Same && w.Store.Get<ServiceStatement>(issued.Id).Net == p.Net, "izdat obračun je promenjen");
        Throws<TmsException>(() => b.Cancel(issued.Id, " ")); b.Cancel(issued.Id, "ispravka"); Eq(issued.Id + 1, b.Issue(c.Id, 2026, 3).Id);
        // Ugovor koji važi deo meseca nosi srazmeran deo naknade i najmanjeg prometa.
        c.ValidTo = new DateOnly(2026, 4, 15); var april = b.Preview(c.Id, 2026, 4); Eq(250m, april.Lines.Single(l => l.Service == ServiceKind.MonthlyFee).Amount); Eq(25m, april.Lines.Single(l => l.Service == ServiceKind.MinimumThroughput).Quantity);
        Throws<TmsException>(() => b.Preview(c.Id, 2026, 5), "ne važi");
    }

    [Fact(DisplayName = "zadržavanje: naplaćuje se vreme od poziva do kraja utovara preko slobodnog")]
    public async Task Zadrzavanje()
    {
        using var w = new World(); var b = w.Get<BillingService>(); var terminal = w.Company("1000");
        var c = b.Save(new ServiceContract { Number = "UG-2", CustomerId = terminal.Id, ValidFrom = new(2026, 1, 1), Prices = { new() { Service = ServiceKind.Waiting, Price = 40, Allowance = 1 } } });
        var s = await w.Load(); w.Store.Set<QueueEntry>().First(e => e.ShipmentId == s.Id).CalledUtc = w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).Max(t => t.EndedUtc).AddHours(-3.5);
        var line = b.Preview(c.Id, 2026, 3).Lines.Single(); Eq(2.5m, line.Quantity); Eq(100m, line.Amount);
    }

    // ---------- Portal preko HTTP-a ----------
    private const string Password = "Probna-Lozinka-Testa-2026";
    private static WebApplicationFactory<Program> Service() => new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
        .UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Seed:Language", "sr").UseSetting("Integration:Mode", "Simulation")
        .UseSetting("Security:InitialAdminPassword", Password).UseSetting("Security:Password:ChangeOnFirstLogin", "false"));
    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> service, string username)
    {
        var client = service.CreateClient(); client.DefaultRequestHeaders.Add("X-Tms-Client", "test"); client.DefaultRequestHeaders.Add("Accept-Language", "sr");
        Eq(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new { username, password = Password })).StatusCode, username);
        return client;
    }
    private static async Task<JsonElement> Json(HttpClient c, string path) { var r = await c.GetAsync(path); Eq(HttpStatusCode.OK, r.StatusCode, path); return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement; }

    [Fact(DisplayName = "portal: spoljni korisnik ne otvara nijednu adresu van portala, ma koju ulogu imao, i vidi samo svoje")]
    public async Task Portal()
    {
        using var service = Service(); var admin = await SignIn(service, "admin"); var store = service.Services.GetRequiredService<ITmsStore>();
        int Company(string code) => store.Set<Company>().First(c => c.ExternalId == code).Id; var role = store.Set<Role>().First(r => r.Name == "Administrator").Id;
        foreach (var (name, code) in new[] { ("kupac", "2002"), ("drugi", "2003"), ("prevoznik", "3001") })
            Eq(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/users", new { username = name, firstName = "A", lastName = "B", roleId = role, active = true, password = Password, companyId = Company(code) })).StatusCode, name);
        var customer = await SignIn(service, "kupac"); var other = await SignIn(service, "drugi"); var carrier = await SignIn(service, "prevoznik");

        // Uloga administratora ovde ne znači ništa: sve van portala je zatvoreno, a portal je zatvoren zaposlenima.
        var open = new List<string>();
        foreach (var route in service.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText?.StartsWith("/api") == true && e.Metadata.GetMetadata<AnonymousAccess>() is null && e.Metadata.GetMetadata<AllowedBeforePasswordChange>() is null))
        {
            var path = Regex.Replace(route.RoutePattern.RawText!, @"\{[^}]+\}", "1"); var portal = path.StartsWith("/api/portal/");
            foreach (var method in route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "GET" })
            {
                var request = new HttpRequestMessage(new HttpMethod(method), path); if (method != "GET") request.Content = JsonContent.Create(new { });
                if ((await (portal ? admin : customer).SendAsync(request)).StatusCode != HttpStatusCode.Forbidden) open.Add($"{method} {path}");
            }
        }
        True(open.Count == 0, "otvoreno: " + string.Join("; ", open));
        Eq(0, (await Json(customer, "/api/auth/me")).GetProperty("permissions").GetArrayLength());

        // Kupac vidi svoju robu i svoje stavke; ne i tuđe stavke na istom vozilu.
        Eq(180_000m, (await Json(customer, "/api/portal/stock")).EnumerateArray().Single().GetProperty("quantity").GetDecimal());
        Eq(40_000m, (await Json(other, "/api/portal/stock")).EnumerateArray().Single().GetProperty("quantity").GetDecimal());
        JsonElement First(JsonElement list) => list.EnumerateArray().Single(s => s.GetProperty("number").GetString() == "SAP-70001");
        Eq(1, First(await Json(customer, "/api/portal/shipments")).GetProperty("items").GetArrayLength()); Eq(4, First(await Json(carrier, "/api/portal/shipments")).GetProperty("items").GetArrayLength());
        var shipment = store.Set<Shipment>().First(s => s.ExternalId == "SAP-70001"); var mine = store.Set<Order>().First(o => o.ExternalId == "SO-9002").Id;
        int Note(bool own) => store.Add(new Document { Type = DocumentType.DeliveryNote, ShipmentId = shipment.Id, SegmentNumber = shipment.Originals().First(x => x.OrderId == mine == own).Number, Title = "x", Html = "x" }).Id;
        int ownNote = Note(true), foreignNote = Note(false), plan = store.Add(new Document { Type = DocumentType.LoadingPlan, ShipmentId = shipment.Id, Title = "x", Html = "x" }).Id;
        Eq(HttpStatusCode.OK, (await customer.GetAsync($"/api/portal/documents/{ownNote}")).StatusCode); Eq(HttpStatusCode.NotFound, (await customer.GetAsync($"/api/portal/documents/{foreignNote}")).StatusCode);
        Eq(HttpStatusCode.NotFound, (await carrier.GetAsync($"/api/portal/documents/{plan}")).StatusCode); Eq(HttpStatusCode.OK, (await carrier.GetAsync($"/api/portal/documents/{foreignNote}")).StatusCode);
        Eq(HttpStatusCode.Forbidden, (await carrier.GetAsync("/api/portal/orders")).StatusCode); Eq(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/portal/fleet")).StatusCode);

        // Zahtev: šalje ga kupac, drugi kupac ga ne vidi, prihvaćen postaje porudžbina iz njegove zalihe.
        var product = store.Set<Product>().First(p => p.Code == "ED").Id; var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3));
        var sent = await customer.PostAsJsonAsync("/api/portal/requests", new { productId = product, quantity = 12000, wantedDay = day, fromOwnStock = true, reference = "K-1" }); Eq(HttpStatusCode.OK, sent.StatusCode);
        var id = JsonDocument.Parse(await sent.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
        Eq(0, (await Json(other, "/api/portal/requests")).GetArrayLength()); Eq(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/portal/requests/{id}/withdraw", new { })).StatusCode);
        Eq(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/load-requests/{id}/accept", new { })).StatusCode);
        var order = store.Set<Order>().First(o => o.ExternalId == "K-1"); True(order.StockOwnerId == Company("2002") && order.Quantity == 12000, "porudžbina se ne slaže sa zahtevom");
        Eq(HttpStatusCode.Conflict, (await customer.PostAsJsonAsync($"/api/portal/requests/{id}/withdraw", new { })).StatusCode);

        // Obračun prošlog meseca: kupac ga vidi tek kada je izdat.
        var contract = store.Set<ServiceContract>().Single(); Eq(0, (await Json(customer, "/api/portal/statements")).GetArrayLength());
        var issue = await admin.PostAsJsonAsync("/api/billing/statements", new { contractId = contract.Id, year = contract.ValidFrom.Year, month = contract.ValidFrom.Month }); Eq(HttpStatusCode.OK, issue.StatusCode, await issue.Content.ReadAsStringAsync());
        var statement = (await Json(customer, "/api/portal/statements")).EnumerateArray().Single().GetProperty("id").GetInt32();
        Eq(HttpStatusCode.OK, (await customer.GetAsync($"/api/portal/statements/{statement}/xlsx")).StatusCode); Eq(HttpStatusCode.NotFound, (await other.GetAsync($"/api/portal/statements/{statement}/xlsx")).StatusCode);

        // Prevoznik zakazuje samo svoja vozila i otkazuje samo svoje termine.
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(4)); var slot = (await Json(carrier, $"/api/portal/slots?day={tomorrow:yyyy-MM-dd}")).EnumerateArray().First();
        int Vehicle(string code) { var c = Company(code); return store.Set<Vehicle>().First(v => v.CarrierId == c).Id; }
        object Booking(int vehicle) => new { scheduleId = slot.GetProperty("scheduleId").GetInt32(), startUtc = slot.GetProperty("startUtc").GetDateTime(), vehicleId = vehicle };
        Eq(HttpStatusCode.NotFound, (await carrier.PostAsJsonAsync("/api/portal/appointments", Booking(Vehicle("3002")))).StatusCode); Eq(HttpStatusCode.NoContent, (await carrier.PostAsJsonAsync("/api/portal/appointments", Booking(Vehicle("3001")))).StatusCode);
        var foreign = store.Set<Appointment>().ToList().First(a => a.CarrierId != Company("3001")).Id; Eq(HttpStatusCode.NotFound, (await carrier.PostAsJsonAsync($"/api/portal/appointments/{foreign}/cancel", new { })).StatusCode);
        True((await Json(carrier, "/api/portal/fleet")).GetProperty("vehicles").GetArrayLength() > 0 && (await Json(carrier, "/api/portal/appointments")).EnumerateArray().All(a => a.GetProperty("carrierId").GetInt32() == Company("3001")), "vozni park ili termini");
    }
}
