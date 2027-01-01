using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure.Production;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Obaveštenja, štampa, uvoz iz tabele i prijava karticom (docs/plan-proizvoda.md, četvrti krug).</summary>
public class OutboundTests
{
    private static void Throws(Action a, string part) => Contains(part, Throws<TmsException>(a).Message + string.Join(" ", Throws<TmsException>(a).Details));
    private sealed class FakeWebhook : IWebhookSender
    {
        public List<OutboundJob> Sent = new(); public string? Error;
        public Task SendAsync(OutboundJob job, CancellationToken ct = default) { if (Error is not null) throw new TmsException(Error); Sent.Add(job); return Task.CompletedTask; }
    }
    private static NotificationRule Hook(int? company = null, params NotificationKind[] kinds) => new() { Name = "H", Channel = OutboundChannel.Webhook, Target = "https://erp.example/hook", CompanyId = company, Kinds = kinds.ToList() };

    [Fact(DisplayName = "obaveštenja: kupac dobija samo svoj deo naloga, a isto upozorenje se ne šalje dvaput")]
    public async Task Obavestenja()
    {
        var hook = new FakeWebhook(); using var w = new TestWorld(s => s.AddSingleton<IWebhookSender>(hook)); var o = w.Get<OutboundService>();
        foreach (var r in o.Rules()) o.Delete<NotificationRule>(r.Id);
        Throws(() => o.Save(Hook(), null), "bar jedan događaj"); Throws(() => o.Save(Hook(null, NotificationKind.MeterDue), "kratak"), "16 znakova");
        // Nalog sa dva kupca u istom vozilu.
        var s = w.Store.Set<Shipment>().ToList().First(x => x.Type == ShipmentType.TruckLoading && x.Originals().Count() > 1); var segments = s.Originals().ToList(); var mine = w.Store.Find<Order>(segments[0].OrderId)!;
        var other = w.Store.Set<Company>().ToList().First(c => c.Types.HasFlag(CompanyType.Customer) && c.Id != mine.PartnerId && c.Id != mine.ReceiverId);
        foreach (var x in segments.Skip(1)) { var copy = w.Store.Add(new Order { PartnerId = other.Id, ProductId = x.ProductId, Quantity = 9_000, ExternalId = "TUDJA" }); x.OrderId = copy.Id; }
        o.Save(Hook(null, NotificationKind.ShipmentCompleted), "tajna-od-bar-16-znakova"); o.Save(Hook(mine.PartnerId, NotificationKind.ShipmentCompleted), null);
        o.Save(Hook(w.Store.Add(new Company { Name = "Treći", Types = CompanyType.Customer }).Id, NotificationKind.ShipmentCompleted), null); var idle = Hook(null, NotificationKind.ShipmentCompleted); idle.Active = false; o.Save(idle, null);
        o.Shipment(NotificationKind.ShipmentCompleted, s);
        Equal(2, await w.Get<OutboundPump>().RunOnceAsync()); var all = hook.Sent.Single(j => j.Secret is not null); var part = hook.Sent.Single(j => j.Secret is null);
        Contains("TUDJA", all.Body); DoesNotContain("TUDJA", part.Body); Contains("\"event\":\"ShipmentCompleted\"", part.Body); Equal(0, await w.Get<OutboundPump>().RunOnceAsync());

        o.Save(Hook(null, NotificationKind.MeterDue), null); var meter = w.Get<MeterService>().Save(new Meter { Name = "M1", ArmId = w.Store.Set<Arm>().First().Id });
        w.Get<MeterService>().Calibrate(meter.Id, new(CalibrationKind.Proving, w.Now.AddDays(-360), new() { new() { IndicatedL = 1000, ReferenceL = 1000 } }, null, null, null, null, null)); w.Get<NoticeClock>().NextUtc = null; w.Get<NoticeService>().Tick(); var due = w.Store.Set<OutboundMessage>().Count(m => m.Kind == NotificationKind.MeterDue); True(due > 0);
        w.Clock.Now = w.Clock.Now.AddHours(2); w.Get<NoticeService>().Tick(); Equal(due, w.Store.Set<OutboundMessage>().Count(m => m.Kind == NotificationKind.MeterDue));
    }

    [Fact(DisplayName = "slanje: neuspeh se ponavlja sa sve većim razmakom, a ručno ponavljanje uzima ispravljenu adresu")]
    public async Task Ponavljanje()
    {
        var hook = new FakeWebhook { Error = "Primalac je odgovorio 500." }; using var w = new TestWorld(s => s.AddSingleton<IWebhookSender>(hook)); var o = w.Get<OutboundService>(); var pump = w.Get<OutboundPump>();
        var rule = o.Save(Hook(null, NotificationKind.ErpFailed), null); var id = o.Test(rule.Id).Id; OutboundMessage M() => w.Store.Get<OutboundMessage>(id);
        foreach (var m in w.Store.Set<OutboundMessage>().Where(m => m.Id != id).ToList()) w.Store.Remove(m);
        Equal(0, await pump.RunOnceAsync()); True(M().Status == OutboundStatus.Failed && M().Attempts == 1 && M().Error!.Contains("500") && M().NextAttemptUtc == w.Now.AddSeconds(10));
        await pump.RunOnceAsync(); Equal(1, M().Attempts); w.Clock.Now = w.Clock.Now.AddSeconds(11); await pump.RunOnceAsync(); Equal(2, M().Attempts);
        Single(w.Store.Set<LogEntry>().Where(l => l.Message.StartsWith("Slanje nije uspelo")));
        var fixedRule = Audit.Copy(rule); fixedRule.Version = w.Store.Get<NotificationRule>(rule.Id).Version; fixedRule.Target = "https://nova.example/hook"; o.Save(fixedRule, null); hook.Error = null; o.Retry(id);
        Equal(1, await pump.RunOnceAsync()); Equal("https://nova.example/hook", hook.Sent.Single().Target); Equal(OutboundStatus.Sent, M().Status); Throws(() => o.Retry(id), "već poslata");
    }

    [Fact(DisplayName = "webhook: potpis se može proveriti, http se odbija dok se ne dozvoli, a preusmerenje nije uspeh")]
    public async Task PravoSlanje()
    {
        var port = FreePort(); using var server = new HttpListener(); server.Prefixes.Add($"http://localhost:{port}/"); server.Start(); string? signature = null, stamp = null, body = null; var status = 200;
        _ = Task.Run(async () => { while (server.IsListening) { var c = await server.GetContextAsync(); signature = c.Request.Headers["X-Tms-Signature"]; stamp = c.Request.Headers["X-Tms-Timestamp"]; body = await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync(); c.Response.StatusCode = status; if (status == 302) c.Response.RedirectLocation = $"http://localhost:{port}/x"; c.Response.Close(); } });
        var job = new OutboundJob(1, OutboundChannel.Webhook, $"http://localhost:{port}/h", "S", "{\"a\":\"čšž\"}", "tajna-od-bar-16-znakova", NotificationKind.ErpFailed, 1, Array.Empty<OutboundFile>(), "TMS-N1");
        Contains("nije dozvoljeno", (await ThrowsAsync<TmsException>(() => new HttpWebhookSender(Options.Create(new WebhookOptions())).SendAsync(job))).Message);
        var sender = new HttpWebhookSender(Options.Create(new WebhookOptions { AllowHttp = true })); await sender.SendAsync(job);
        Equal(job.Body, body); Equal(HttpWebhookSender.Sign(job.Secret!, stamp!, body!), signature); status = 302; Contains("302", (await ThrowsAsync<TmsException>(() => sender.SendAsync(job))).Message);
    }

    [Fact(DisplayName = "e-pošta: poruka sa našim slovima i prilogom stiže na server za poštu, a odbijen primalac je greška")]
    public async Task Eposta()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var refuse = false; var data = new StringBuilder(); var to = new List<string>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await listener.AcceptTcpClientAsync(); using var r = new StreamReader(c.GetStream(), Encoding.ASCII); await using var o = new StreamWriter(c.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
                await o.WriteLineAsync("220 proba");
                while (await r.ReadLineAsync() is { } line)
                {
                    if (line.StartsWith("RCPT")) { to.Add(line); await o.WriteLineAsync(refuse ? "550 nepoznat" : "250 ok"); }
                    else if (line == "DATA") { await o.WriteLineAsync("354 ok"); while (await r.ReadLineAsync() is { } d && d != ".") data.AppendLine(d); await o.WriteLineAsync("250 ok"); }
                    else if (line == "QUIT") { await o.WriteLineAsync("221 ok"); break; }
                    else await o.WriteLineAsync("250 ok");
                }
            }
        });
        var sender = new SmtpEmailSender(Options.Create(new EmailOptions { Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, StartTls = false, From = "tms@terminal.example" }));
        var job = new OutboundJob(1, OutboundChannel.Email, "a@x.example, b@x.example", "Otpremnica žćš", "Roba je otpremljena: čšž", null, NotificationKind.ErpFailed, 1, Array.Empty<OutboundFile>(), "TMS-N7");
        await sender.SendAsync(job, new[] { ("otpremnica.pdf", new byte[] { 1, 2, 3 }) });
        var mail = data.ToString(); Equal(2, to.Count); Contains("TMS-N7@terminal.example", mail); Contains("otpremnica.pdf", mail); Contains(Convert.ToBase64String(new byte[] { 1, 2, 3 }), mail);
        True(mail.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(job.Body))) || mail.Contains("=C4=8D=C5=A1=C5=BE"), mail);
        refuse = true; await ThrowsAnyAsync<Exception>(() => sender.SendAsync(job, Array.Empty<(string, byte[])>())); listener.Stop();
    }

    [Fact(DisplayName = "štampa: dokument postaje PDF sa našim slovima i stiže na štampač preko IPP-a i preko priključka")]
    public async Task Stampa()
    {
        var html = "<article class=\"doc\"><h1>Otpremnica šđčćž ŠĐČĆŽ</h1><table class=\"kv\"><tr><th>Vozač</th><td>Đorđe &amp; sin</td></tr></table><table class=\"grid\"><tr><th>Proizvod</th><th>Količina</th></tr>"
            + string.Concat(Enumerable.Range(1, 90).Select(i => $"<tr><td>Stavka {i} {new string('x', i == 3 ? 200 : 3)}</td><td>{i}</td></tr>")) + "</table><p class=\"foot\">Izrađeno</p></article>";
        var pdf = new PdfRenderer(new PrintingOptions()).Render("Otpremnica", html); var text = Encoding.Latin1.GetString(pdf);
        StartsWith("%PDF-1.5", text); EndsWith("%%EOF\n", text); True(pdf.Length < 200_000, $"PDF ima {pdf.Length} bajtova"); True(System.Text.RegularExpressions.Regex.Matches(text, "/Type /Page /").Count >= 2, "tabela ide na više strana");
        if (Environment.GetEnvironmentVariable("TMS_TEST_PDF") is { Length: > 0 } path) File.WriteAllBytes(path, pdf);

        var port = FreePort(); using var server = new HttpListener(); server.Prefixes.Add($"http://localhost:{port}/"); server.Start(); byte[] got = Array.Empty<byte>(); byte outcome = 0;
        _ = Task.Run(async () => { while (server.IsListening) { var c = await server.GetContextAsync(); using var m = new MemoryStream(); await c.Request.InputStream.CopyToAsync(m); got = m.ToArray(); await c.Response.OutputStream.WriteAsync(new byte[] { 1, 1, outcome, 0, 0, 0, 0, 1, 3 }); c.Response.Close(); } });
        var printer = new NetworkDocumentPrinter(); await printer.PrintAsync($"ipp://localhost:{port}/ipp/print", "Otpremnica", 2, pdf);
        Equal(new byte[] { 1, 1, 0, 2 }, got[..4]); True(got.AsSpan().EndsWith(pdf)); Contains("application/pdf", Encoding.Latin1.GetString(got, 0, 400)); outcome = 4;
        Contains("0x0400", (await ThrowsAsync<TmsException>(() => printer.PrintAsync($"ipp://localhost:{port}/ipp/print", "x", 1, pdf))).Message);

        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var received = Task.Run(async () => { using var c = await listener.AcceptTcpClientAsync(); using var m = new MemoryStream(); await c.GetStream().CopyToAsync(m); return m.Length; });
        await printer.PrintAsync($"tcp://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", "x", 2, pdf); Equal(pdf.Length * 2L, await received); listener.Stop();

        // U servisu: dokument dobija oznaku da je odštampan tek kada ga štampač primi.
        using var w = new TestWorld(); w.Get<OutboundService>().Save(new PrinterDevice { Name = "P", Address = "ipp://p.example/ipp/print" }); var d = w.Store.Add(new Document { Type = DocumentType.DeliveryNote, ShipmentId = 1, Title = "O", Html = html }); Equal(1, w.Get<DocumentService>().Print(new[] { d })); False(d.Printed);
        while (await w.Get<OutboundPump>().RunOnceAsync() > 0) { } True(d.Printed);
    }

    [Fact(DisplayName = "uvoz: greške se vide pre upisa, upis je sve ili ništa, a ponovljen uvoz ništa ne menja")]
    public void Uvoz()
    {
        using var w = new TestWorld(); var import = w.Get<ImportService>(); byte[] Csv(string s) => Encoding.UTF8.GetBytes(s); int Companies() => w.Store.Set<Company>().Count(); var before = Companies();
        var file = Csv("Naziv;Šifra;Tip;Prioritet;Boja\nŠećer doo;9001;kupac, prevoznik;2;plava\n\"Nafta; d.o.o.\";9002;dobavljač;;\n");
        var r = import.Run("companies", file, "k.csv", false); True(r is { New: 2, Errors: 0, Applied: false } && r.Ignored.Single() == "Boja"); Equal(before, Companies());
        Equal(2, import.Run("companies", file, "k.csv", true).New); Equal(before + 2, Companies()); var c = w.Company("9001"); True(c.Types == (CompanyType.Customer | CompanyType.Carrier) && c.Priority == 2); Equal("Nafta; d.o.o.", w.Company("9002").Name);
        Equal(2, import.Run("companies", file, "k.csv", true).Same); Equal(1, import.Run("companies", Csv("name,code,priority\nŠećer doo,9001,1\n"), "k.csv", true).Updated); Equal(CompanyType.Customer | CompanyType.Carrier, w.Company("9001").Types);

        // Excel koji je napravio sam servis; broj reda u grešci odgovara redu u Excel-u.
        var xlsx = Spreadsheet.Write("V", new[] { "Registration", "Kind", "Carrier", "Compartments L", "Tare kg", "Gross kg", "ADR valid until" }, new[] { new object?[] { "ŠĆ-001", "trailer", "9001", "7000/6000", 7000m, 24000m, new DateTime(2027, 5, 1) }, new object?[] { "ŠĆ-002", "avion", "nema ga", "", 1m, 2m, null } });
        r = import.Run("units", xlsx, "v.xlsx", false); True(r is { New: 1, Errors: 1 }, string.Join("; ", r.Rows.SelectMany(x => x.Errors))); var bad = r.Rows.Single(x => x.Action == ImportAction.Error); True(bad.Row == 3 && bad.Errors.Count == 2);
        var count = w.Store.Set<TransportUnit>().Count(); Throws(() => import.Run("units", xlsx, "v.xlsx", true), "nije izvršen"); Equal(count, w.Store.Set<TransportUnit>().Count());

        var product = w.Store.Set<Product>().First(p => p.State == MasterState.Valid).Name;
        r = import.Run("orders", Csv($"Broj porudžbine;Partner;Proizvod ili materijal;Količina L15;Važi do\nA-1;9001;{product};12.500,5;15.3.2027\nA-2;9001;{product};12,500;\nA-1;9001;{product};100;\n"), "p.csv", false);
        True(r.New == 1 && r.Rows[1].Errors.Single().Contains("nejasno") && r.Rows[2].Errors.Single().Contains("redu 2"), string.Join(" | ", r.Rows.SelectMany(x => x.Errors)));
        Throws(() => import.Run("orders", Csv("Partner\n9001\n"), "p.csv", false), "Nedostaju kolone"); Throws(() => import.Run("orders", new byte[] { 80, 75, 3, 4, 0 }, "p.xlsx", false), "ne može pročitati");
        // Stari csv u Windows-1250.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); Equal(1, import.Run("companies", Encoding.GetEncoding(1250).GetBytes("Naziv;Šifra\nČačak;9003\n"), "k.csv", true).New); Equal("Čačak", w.Company("9003").Name);
    }

    [Fact(DisplayName = "prijava: karticom samo uz PIN i kada je uključena, a previše pokušaja sa jedne adrese zatvara adresu")]
    public void Prijava()
    {
        using (var off = new TestWorld()) Throws(() => off.Get<UserService>().AuthenticateCard("KARTICA-1", "1234"), "nije uključena");
        using var w = new TestWorld(settings: new() { ["Security:SignIn:CardEnabled"] = "true", ["Security:SignIn:MaxFailuresPerAddress"] = "8" }); var users = w.Get<UserService>(); users.EnsureInitialSetup("Pocetna-Lozinka-77"); var op = w.Get<IOperatorContext>(); op.ClientAddress = "10.0.0.7";
        var role = w.Store.Set<Role>().First().Id; var serial = "K-" + Guid.NewGuid().ToString("N")[..8];
        users.Save(0, new("smena", "Ana", "A", role, true, "Duga-Lozinka-123", CardSerial: serial)); False(users.List().Single(u => u.Username == "smena").HasPin);
        Throws<TmsException>(() => users.AuthenticateCard(serial, "")); var u = w.Store.Set<User>().First(x => x.Username == "smena"); users.Save(u.Id, new("smena", "Ana", "A", role, true, null, u.Version, null, serial, "4711"));
        Equal("smena", users.AuthenticateCard(serial, "4711").Username); Throws(() => users.Save(0, new("druga", "B", "B", role, true, "Duga-Lozinka-123", CardSerial: serial)), "već dodeljena");
        Contains("nisu ispravni", Throws<TmsException>(() => users.AuthenticateCard("nepoznata", "4711")).Message); DoesNotContain(w.Store.Set<SignInEvent>(), e => (e.Username + e.Reason).Contains(serial));
        for (var i = 0; i < 6; i++) Equal(401, Throws<TmsException>(() => users.Authenticate("nema" + i + serial, "x")).StatusCode);
        Equal(429, Throws<TmsException>(() => users.AuthenticateCard(serial, "4711")).StatusCode); op.ClientAddress = "10.0.0.8"; Equal("smena", users.AuthenticateCard(serial, "4711").Username);
        op.ClientAddress = "10.0.0.7"; w.Clock.Now = w.Clock.Now.AddMinutes(11); Equal("smena", users.AuthenticateCard(serial, "4711").Username);
        u = w.Store.Set<User>().First(x => x.Username == "smena"); users.Save(u.Id, new("smena", "Ana", "A", role, true, null, u.Version)); False(u.HasPin);
    }
    private static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
}
