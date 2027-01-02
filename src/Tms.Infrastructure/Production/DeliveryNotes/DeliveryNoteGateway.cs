using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Production;

/// <summary>Veza sa portalom eOtpremnica. Ključ se zadaje samo kroz podešavanja servera (DeliveryNotes:ApiKey), nikad u bazi ni u kodu.</summary>
public class DeliveryNoteOptions
{
    /// <summary>Adresa API-ja, npr. demo okruženje portala. Prazno: veza je isključena.</summary>
    public string Url { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 20;
    /// <summary>Na koliko sekundi se čitaju promene sa portala.</summary>
    public int ReadSeconds { get; set; } = 60;
}

/// <summary>
/// Portal eOtpremnica po javnom „Tehničkom uputstvu“ 1.6.0 (REST, zaglavlje Api-key, slanje u pozadini po RequestId).
/// Napisano po dokumentaciji; sa stvarnim portalom nije isprobano.
/// </summary>
public class EOtpremnicaGateway : IDeliveryNoteGateway
{
    private readonly DeliveryNoteOptions _options; private readonly HttpClient _http;
    public EOtpremnicaGateway(IOptions<DeliveryNoteOptions> options)
    {
        _options = options.Value; _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 120)), MaxResponseContentBufferSize = 25_000_000 };
    }
    public bool Simulated => false;
    public string? Problem => string.IsNullOrWhiteSpace(_options.ApiKey) || Base() is null ? "Veza sa portalom eOtpremnica nije podešena." : null;
    public void EnsureReady() { if (Problem is not null) throw new IntegrationNotImplementedException("eOtpremnica", "adresa i ključ u podešavanjima (DeliveryNotes:Url i DeliveryNotes:ApiKey). Do tada radnju uradite na portalu, pa je ovde upišite ručno."); }
    /// <summary>Ključ ide samo preko šifrovane veze; izuzetak je isti računar, za probu.</summary>
    private Uri? Base() => Uri.TryCreate(_options.Url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) ? u : null;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        EnsureReady(); using var request = new HttpRequestMessage(method, new Uri(Base()!, path)) { Content = content }; request.Headers.TryAddWithoutValidation("Api-key", _options.ApiKey.Trim());
        try { return await _http.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new TmsException($"Portal eOtpremnica nije dostupan: {ex.InnerException?.Message ?? ex.Message}", 502); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new TmsException("Portal eOtpremnica nije odgovorio na vreme.", 504); }
    }
    private static TmsException Failure(HttpStatusCode code) => code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? new("Portal eOtpremnica nije prihvatio ključ.", 502) : new($"Portal eOtpremnica je odgovorio {(int)code}.", 502);
    private async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, path, null, ct); if (!r.IsSuccessStatusCode) throw Failure(r.StatusCode);
        try { return JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct)); } catch (JsonException) { throw new TmsException("Portal eOtpremnica je poslao neočekivan odgovor.", 502); }
    }
    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task SubmitAsync(string requestId, string xml, CancellationToken ct = default)
    {
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes(xml)); file.Headers.ContentType = new("text/xml"); using var form = new MultipartFormDataContent { { new StringContent(requestId), "RequestId" }, { file, "File", requestId + ".xml" } };
        using var r = await SendAsync(HttpMethod.Post, "public/documents/requests", form, ct); if (r.IsSuccessStatusCode) return;
        if (r.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType or HttpStatusCode.UnprocessableEntity)) throw Failure(r.StatusCode);
        var body = await r.Content.ReadAsStringAsync(ct); string? code = null, text = null; try { using var doc = JsonDocument.Parse(body); code = Find(doc.RootElement, "code"); text = Find(doc.RootElement, "details") ?? Find(doc.RootElement, "detail") ?? Find(doc.RootElement, "message") ?? Find(doc.RootElement, "title"); } catch (JsonException) { }
        throw new DeliveryRefusedException(code ?? ((int)r.StatusCode).ToString(CultureInfo.InvariantCulture), text ?? (body.Length > 500 ? body[..500] : body));
    }

    public async Task<DeliveryRequestResult?> ResultAsync(string requestId, DateOnly day, CancellationToken ct = default)
    {
        using var doc = await GetAsync($"public/documents/requests/changes?date={Day(day)}&page=0&requestId={Uri.EscapeDataString(requestId)}", ct);
        // Ista poruka može imati više promena; konačan ishod je jači od čekanja.
        var states = Items(doc).Where(i => Text(i, "requestId") is not { } id || id.Equals(requestId, StringComparison.OrdinalIgnoreCase)).Select(i => (Item: i, State: $"{Text(i, "type")} {Find(i, "status")}")).ToList(); if (states.Count == 0) return null;
        if (states.FirstOrDefault(s => s.State.Contains("Succeeded", StringComparison.OrdinalIgnoreCase)) is { State: not null } ok) return new(DeliveryRequestState.Done, Find(ok.Item, "documentId"), null, null);
        if (states.FirstOrDefault(s => s.State.Contains("Failed", StringComparison.OrdinalIgnoreCase)) is { State: not null } bad)
        {
            var codes = new List<string>(); var texts = new List<string>();
            foreach (var m in Messages(bad.Item)) { foreach (var c in new[] { Text(m, "code"), Text(m, "xmlValidationCode") }) if (c is not null && !codes.Contains(c)) codes.Add(c); texts.Add(string.Join(" ", new[] { Text(m, "details") ?? Text(m, "description"), Text(m, "path") }.Where(x => !string.IsNullOrWhiteSpace(x)))); }
            return new(DeliveryRequestState.Failed, null, codes.Count == 0 ? null : string.Join(" ", codes), string.Join("; ", texts.Where(x => x.Length > 0)));
        }
        return new(DeliveryRequestState.Pending, null, null, null);
    }

    public async Task<List<DeliveryEvent>> EventsAsync(bool outgoing, DateOnly day, CancellationToken ct = default)
    {
        var list = new List<DeliveryEvent>(); var seen = 0;
        for (var page = 0; page < 200; page++)
        {
            using var doc = await GetAsync($"public/documents/{(outgoing ? "suppliers" : "customers")}/changes?date={Day(day)}&page={page}", ct); var items = Items(doc).ToList(); if (items.Count == 0) break; seen += items.Count;
            foreach (var i in items)
            {
                if (Text(i, "id") is not { } id) continue; var data = i.TryGetProperty("data", out var d) ? d : default; var note = Child(data, "despatchAdvice"); var receipt = Child(data, "receiptAdvice"); var type = (Text(i, "type") ?? "").Split('.')[^1];
                var kind = type switch { "DespatchAdviceCreated" => DeliveryEventKind.Created, "DespatchAdviceCancelled" => DeliveryEventKind.Cancelled, "TransportationStarted" => DeliveryEventKind.Started, "DeliveryConfirmed" => DeliveryEventKind.Confirmed, "ReceiptAdviceCreated" => DeliveryEventKind.ReceiptCreated, "ReceiptAdviceAccepted" => DeliveryEventKind.ReceiptAccepted, "ReceiptAdviceRejected" => DeliveryEventKind.ReceiptRejected, "ReceiptAdviceCancelled" => DeliveryEventKind.ReceiptCancelled, _ => DeliveryEventKind.Other };
                var at = DateTimeOffset.TryParse(Text(i, "date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
                list.Add(new(id, kind, at, Text(note, "id"), Text(note, "documentNumber"), Text(receipt, "id"), Text(receipt, "documentNumber"), (Child(receipt, "isAutogenerated").ValueKind == JsonValueKind.True)));
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("totalCount", out var total) || !total.TryGetInt32(out var count) || seen >= count) break;
        }
        return list.OrderBy(e => e.AtUtc).ToList();
    }
    public async Task<string> XmlAsync(bool outgoing, bool receipt, string documentId, CancellationToken ct = default)
    {
        using var r = await SendAsync(HttpMethod.Get, $"public/documents/{(outgoing ? "suppliers" : "customers")}/{(receipt ? "receipt-advices" : "despatch-advices")}/{Uri.EscapeDataString(documentId)}/xml/download", null, ct); if (!r.IsSuccessStatusCode) throw Failure(r.StatusCode); return Encoding.UTF8.GetString(await r.Content.ReadAsByteArrayAsync(ct)).TrimStart('\uFEFF');
    }
    public async Task<byte[]?> ViewAsync(string documentId, CancellationToken ct = default)
    {
        using var r = await SendAsync(HttpMethod.Get, $"public/documents/suppliers/despatch-advices/{Uri.EscapeDataString(documentId)}/pdf/download", null, ct); if (r.StatusCode == HttpStatusCode.NotFound) return null; if (!r.IsSuccessStatusCode) throw Failure(r.StatusCode); return await r.Content.ReadAsByteArrayAsync(ct);
    }

    private static JsonElement Child(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static string? Text(JsonElement e, string name) => Child(e, name) is var v && v.ValueKind == JsonValueKind.String ? v.GetString() is { Length: > 0 } s ? s : null : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;
    private static IEnumerable<JsonElement> Items(JsonDocument doc) => doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray() : Child(doc.RootElement, "items") is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : Enumerable.Empty<JsonElement>();
    /// <summary>Uputstvo ne pokazuje na kom nivou odgovora stoje oznaka dokumenta i poruke o grešci, pa se traže po imenu.</summary>
    private static string? Find(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object) { if (Text(e, name) is { } own) return own; foreach (var p in e.EnumerateObject()) if (Find(p.Value, name) is { } inner) return inner; }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) if (Find(x, name) is { } inner) return inner; return null;
    }
    private static IEnumerable<JsonElement> Messages(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) yield break; foreach (var p in e.EnumerateObject()) if (p.NameEquals("businessMessages") && p.Value.ValueKind == JsonValueKind.Array) foreach (var m in p.Value.EnumerateArray()) yield return m; else foreach (var m in Messages(p.Value)) yield return m;
    }
}

/// <summary>EMCS: priprema poruke radi, slanje nije napisano, ni u simulaciji, da se proba ne pomeša sa predajom.</summary>
public class NationalEmcsGateway : IEmcsGateway
{
    public void EnsureReady() => throw new IntegrationNotImplementedException("EMCS", "pristup nacionalnom EMCS sistemu (adresa, sertifikat, zaglavlje poruke). Do tada preuzmite XML i unesite podatke u nacionalni portal.");
    public Task SendAsync(EmcsDraft draft, string xml, CancellationToken ct = default) { EnsureReady(); return Task.CompletedTask; }
}

/// <summary>Jedan krug: pošalje poruke na koje je došao red, proveri ishod poslatih i pročita promene. Mreža se zove van zaključavanja terminala.</summary>
public class DeliveryNotePump
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly IDeliveryNoteGateway _gateway; private readonly TimeProvider _clock; private readonly DeliveryNoteOptions _options; private DateTimeOffset? _nextRead;
    public DeliveryNotePump(IServiceScopeFactory scopes, IOperationGate gate, IDeliveryNoteGateway gateway, TimeProvider clock, IOptions<DeliveryNoteOptions> options) { _scopes = scopes; _gate = gate; _gateway = gateway; _clock = clock; _options = options.Value; }

    private async Task<T> Do<T>(Func<DeliveryNoteService, T> work, CancellationToken ct)
    {
        using var _ = await _gate.EnterAsync(ct); using var scope = _scopes.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); await store.BeginAsync(ct);
        try { var r = work(scope.ServiceProvider.GetRequiredService<DeliveryNoteService>()); await store.CommitAsync(CancellationToken.None); return r; } catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        if (_gateway.Problem is not null) return;
        foreach (var job in await Do(s => s.TakeDue(), ct)) { var result = await WorkAsync(job, ct); ct.ThrowIfCancellationRequested(); await Do(s => { s.Report(result); return 0; }, ct); }
        if (_nextRead is { } next && _clock.GetUtcNow() < next) return; _nextRead = _clock.GetUtcNow().AddSeconds(_gateway.Simulated ? 0 : Math.Max(10, _options.ReadSeconds)); await ReadAsync(ct);
    }
    private async Task<DeliveryJobResult> WorkAsync(DeliveryJob job, CancellationToken ct)
    {
        try
        {
            // Posle nejasnog pokušaja prvo se pita šta je sa porukom; tek ako je portal nema, ide ponovo, sa istom oznakom.
            if (job.Submitted || job.Retry) { var known = await AskAsync(); if (known is not null || job.Submitted) return new(job.Id, true, known, null, null); }
            await _gateway.SubmitAsync(job.RequestId, job.Xml, ct); return new(job.Id, true, null, null, null);
        }
        catch (DeliveryRefusedException ex) when (job.Retry && ex.Message.Contains("RequestId", StringComparison.OrdinalIgnoreCase)) { return new(job.Id, true, null, null, null); }
        catch (DeliveryRefusedException ex) { return new(job.Id, false, null, ex.Code, ex.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new(job.Id, job.Submitted, null, null, ex.Message); }

        async Task<DeliveryRequestResult?> AskAsync() { var r = await _gateway.ResultAsync(job.RequestId, job.FirstDay, ct); return r is { State: not DeliveryRequestState.Pending } || job.FirstDay == job.Today ? r : await _gateway.ResultAsync(job.RequestId, job.Today, ct) ?? r; }
    }
    private async Task ReadAsync(CancellationToken ct)
    {
        string? error = null; DateOnly? done = null;
        try
        {
            foreach (var day in await Do(s => s.ReadDays(), ct))
            {
                foreach (var outgoing in new[] { true, false })
                {
                    var events = await _gateway.EventsAsync(outgoing, day, ct);
                    foreach (var e in await Do(s => s.Fresh(events, outgoing), ct))
                    {
                        var need = outgoing ? e.Kind == DeliveryEventKind.ReceiptCreated ? e.ReceiptId : null : e.Kind == DeliveryEventKind.Created ? e.NoteId : null;
                        try { var xml = need is null ? null : await _gateway.XmlAsync(outgoing, outgoing, need, ct); await Do(s => { s.Apply(e, outgoing, xml); return 0; }, ct); } catch (TmsException ex) { error = ex.Message; }
                    }
                }
                if (error is null) done = day;
            }
            foreach (var (id, official) in await Do(s => s.WithoutView(), ct)) if (await _gateway.ViewAsync(official, ct) is { } pdf) await Do(s => { s.StoreView(id, pdf); return 0; }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { error = ex.Message; }
        await Do(s => { s.Read(done, error); return 0; }, ct);
    }
}
public class DeliveryNoteLoop : BackgroundService
{
    private readonly DeliveryNotePump _pump; private readonly ILogger<DeliveryNoteLoop> _log; public DeliveryNoteLoop(DeliveryNotePump pump, ILogger<DeliveryNoteLoop> log) { _pump = pump; _log = log; }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) try { await _pump.RunOnceAsync(stoppingToken); } catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Greška u radu sa portalom otpremnica"); } }
        catch (OperationCanceledException) { }
    }
}
