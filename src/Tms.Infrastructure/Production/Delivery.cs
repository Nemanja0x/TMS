using System.Buffers.Binary;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Tms.Application;

namespace Tms.Infrastructure.Production;

public class WebhookOptions
{
    /// <summary>Dozvoljava slanje bez šifrovanja (http://), npr. unutar iste mreže.</summary>
    public bool AllowHttp { get; set; }
}
public class EmailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>Šifrovana veza (STARTTLS). Isključuje se samo za server na istoj mreži koji je ne podržava.</summary>
    public bool StartTls { get; set; } = true;
    public string From { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>Šalje webhook i traži odgovor 2xx. Preusmerenja se ne prate, da poruka ne ode na drugu adresu.</summary>
public class HttpWebhookSender : IWebhookSender
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly WebhookOptions _options; public HttpWebhookSender(IOptions<WebhookOptions> options) => _options = options.Value;

    /// <summary>Potpis: HMAC-SHA256 nad „vreme.telo"; vreme u potpisu sprečava da neko kasnije ponovi uhvaćenu poruku.</summary>
    public static string Sign(string secret, string timestamp, string body) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + body))).ToLowerInvariant();

    public async Task SendAsync(OutboundJob job, CancellationToken ct = default)
    {
        var url = new Uri(job.Target);
        if (url.Scheme != "https" && !_options.AllowHttp) throw new TmsException("Slanje bez šifrovanja nije dozvoljeno; koristite https adresu ili uključite Webhooks:AllowHttp.");
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(job.Body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Tms-Event", job.Kind?.ToString() ?? "Test"); request.Headers.Add("X-Tms-Delivery", job.MessageId); request.Headers.Add("X-Tms-Timestamp", stamp);
        if (!string.IsNullOrEmpty(job.Secret)) request.Headers.Add("X-Tms-Signature", Sign(job.Secret, stamp, job.Body));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new TmsException($"Primalac je odgovorio {(int)response.StatusCode}.");
    }
}

/// <summary>E-pošta preko SMTP servera firme.</summary>
public class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _options; public SmtpEmailSender(IOptions<EmailOptions> options) => _options = options.Value;
    public async Task SendAsync(OutboundJob job, IReadOnlyList<(string Name, byte[] Pdf)> files, CancellationToken ct = default)
    {
        if (_options.Host.Length == 0 || _options.From.Length == 0) throw new TmsException("Server za e-poštu nije podešen (Email:Host, Email:From).");
        using var mail = new MailMessage { From = new MailAddress(_options.From), Subject = job.Subject.ReplaceLineEndings(" "), Body = job.Body, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        foreach (var a in OutboundService.Addresses(job.Target)) mail.To.Add(a);
        mail.Headers.Add("Message-ID", $"<{job.MessageId}@{mail.From.Host}>");      // ista oznaka pri ponavljanju: program za poštu prepoznaje istu poruku
        foreach (var (name, pdf) in files) mail.Attachments.Add(new Attachment(new MemoryStream(pdf), name, "application/pdf"));
        using var client = new SmtpClient(_options.Host, _options.Port) { EnableSsl = _options.StartTls };
        if (_options.Username.Length > 0) client.Credentials = new System.Net.NetworkCredential(_options.Username, _options.Password);
        await client.SendMailAsync(mail, ct);
    }
}

/// <summary>Štampa PDF-a: IPP (Print-Job) ili direktno na priključak štampača koji sam čita PDF.</summary>
public class NetworkDocumentPrinter : IDocumentPrinter
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public async Task PrintAsync(string address, string title, int copies, byte[] pdf, CancellationToken ct = default)
    {
        var uri = new Uri(address);
        if (uri.Scheme == "tcp")
        {
            using var client = new TcpClient(); await client.ConnectAsync(uri.Host, uri.Port > 0 ? uri.Port : 9100, ct);
            await using var stream = client.GetStream();
            for (var i = 0; i < copies; i++) await stream.WriteAsync(pdf, ct);
            await stream.FlushAsync(ct); client.Client.Shutdown(SocketShutdown.Send);
            return;
        }
        var target = new UriBuilder(uri) { Scheme = uri.Scheme == "ipps" ? "https" : "http", Port = uri.IsDefaultPort || uri.Port < 0 ? 631 : uri.Port }.Uri;
        using var content = new ByteArrayContent(Request(address, title, copies, pdf)); content.Headers.ContentType = new("application/ipp");
        using var response = await Http.PostAsync(target, content, ct);
        if (!response.IsSuccessStatusCode) throw new TmsException($"Štampač je odgovorio {(int)response.StatusCode}.");
        var answer = await response.Content.ReadAsByteArrayAsync(ct);
        // Prva dva bajta su verzija, sledeća dva ishod; sve ispod 0x0100 je uspeh.
        if (answer.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(2)) is var status && status >= 0x0100) throw new TmsException($"Štampač je odbio posao (IPP 0x{(answer.Length < 4 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(2))):X4}).");
    }

    private static byte[] Request(string address, string title, int copies, byte[] pdf)
    {
        using var s = new MemoryStream();
        void U16(int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        void Attribute(byte tag, string name, byte[] value) { s.WriteByte(tag); U16(name.Length); s.Write(Encoding.ASCII.GetBytes(name)); U16(value.Length); s.Write(value); }
        void Text(byte tag, string name, string value) => Attribute(tag, name, Encoding.UTF8.GetBytes(value));
        U16(0x0101); U16(0x0002); U16(0); U16(1);                                        // IPP 1.1, Print-Job, redni broj zahteva
        s.WriteByte(0x01);
        Text(0x47, "attributes-charset", "utf-8"); Text(0x48, "attributes-natural-language", "en"); Text(0x45, "printer-uri", address);
        Text(0x42, "requesting-user-name", "TMS"); Text(0x42, "job-name", title.Length > 80 ? title[..80] : title); Text(0x49, "document-format", "application/pdf");
        s.WriteByte(0x02); var n = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(n, copies); Attribute(0x21, "copies", n);
        s.WriteByte(0x03); s.Write(pdf);
        return s.ToArray();
    }
}

/// <summary>Jedan krug slanja: uzme poruke pod kapijom, pošalje ih bez nje, pa pod kapijom upiše ishod.</summary>
public class OutboundPump
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly IWebhookSender _webhook; private readonly IEmailSender _email; private readonly IDocumentPrinter _printer; private readonly PrintingOptions _printing;
    public OutboundPump(IServiceScopeFactory scopes, IOperationGate gate, IWebhookSender webhook, IEmailSender email, IDocumentPrinter printer, IOptions<PrintingOptions> printing)
    { _scopes = scopes; _gate = gate; _webhook = webhook; _email = email; _printer = printer; _printing = printing.Value; }

    private async Task<T> Do<T>(Func<OutboundService, T> work, CancellationToken ct)
    {
        using var _ = await _gate.EnterAsync(ct); using var scope = _scopes.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>();
        await store.BeginAsync(ct);
        try { var r = work(scope.ServiceProvider.GetRequiredService<OutboundService>()); await store.CommitAsync(CancellationToken.None); return r; }
        catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var jobs = await Do(o => o.TakeDue(), ct);
        if (jobs.Count == 0) return 0;
        var results = await Task.WhenAll(jobs.Select(async j => (j.Id, Error: await SendAsync(j, ct))));
        ct.ThrowIfCancellationRequested();
        await Do(o => { foreach (var (id, error) in results) o.Report(id, error); return 0; }, ct);
        return results.Count(r => r.Error is null);
    }
    private async Task<string?> SendAsync(OutboundJob job, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var files = job.Documents.Select(d => (Name: string.Concat(d.Name.Split(Path.GetInvalidFileNameChars())) + ".pdf", Pdf: new PdfRenderer(_printing).Render(d.Name, d.Html))).ToList();
            switch (job.Channel)
            {
                case Domain.OutboundChannel.Webhook: await _webhook.SendAsync(job, limit.Token); break;
                case Domain.OutboundChannel.Email: await _email.SendAsync(job, files, limit.Token); break;
                default:
                    if (files.Count == 0) throw new TmsException("Dokument više ne postoji.");
                    foreach (var f in files) await _printer.PrintAsync(job.Target, job.Subject, job.Copies, f.Pdf, limit.Token);
                    break;
            }
            return null;
        }
        catch (OperationCanceledException) { return "Primalac nije odgovorio na vreme."; }
        catch (Exception ex) { return ex.InnerException is null or TmsException ? ex.Message : $"{ex.Message} {ex.InnerException.Message}"; }
    }
}

public class OutboundLoop : BackgroundService
{
    private readonly OutboundPump _pump; private readonly ILogger<OutboundLoop> _log;
    public OutboundLoop(OutboundPump pump, ILogger<OutboundLoop> log) { _pump = pump; _log = log; }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try { await _pump.RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Greška pri slanju obaveštenja"); }
        }
        catch (OperationCanceledException) { }
    }
}
