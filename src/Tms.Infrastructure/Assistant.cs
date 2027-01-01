using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Tms.Application;

namespace Tms.Infrastructure;

/// <summary>U simulaciji modela nema: odgovori su po pravilima i tako su i označeni, da probni rad ne liči na pravi AI.</summary>
public sealed class SimulatedAssistantModel : IAssistantModel
{
    public string? Unavailable => "AI model nije uključen (simulacija).";
    public IAssistantTalk Start(ModelAsk ask) => throw new InvalidOperationException(Unavailable);
}

/// <summary>Model preko servisa Anthropic. Radi tek kada onaj ko postavlja terminal upiše ključ; do tada ništa ne izlazi iz mreže.</summary>
public sealed class AnthropicAssistantModel : IAssistantModel
{
    private readonly AssistantOptions _options; private readonly Lazy<AnthropicClient> _client;
    public AnthropicAssistantModel(IOptions<AssistantOptions> options)
    {
        _options = options.Value;
        _client = new(() => _options.Url is { Length: > 0 } url ? new() { ApiKey = _options.ApiKey, BaseUrl = url, Timeout = TimeSpan.FromSeconds(Math.Max(10, _options.TimeoutSeconds)) } : new() { ApiKey = _options.ApiKey, Timeout = TimeSpan.FromSeconds(Math.Max(10, _options.TimeoutSeconds)) });
    }
    public string? Unavailable => string.IsNullOrWhiteSpace(_options.ApiKey) ? "AI model nije podešen." : null;
    public IAssistantTalk Start(ModelAsk ask) => new Talk(_client.Value, _options.Model, ask);

    private sealed class Talk : IAssistantTalk
    {
        private readonly AnthropicClient _client; private readonly string _model; private readonly ModelAsk _ask; private readonly List<BetaMessageParam> _messages = new(); private readonly List<BetaToolUnion> _tools; private readonly BetaOutputConfig _output;
        public Talk(AnthropicClient client, string model, ModelAsk ask)
        {
            _client = client; _model = model; _ask = ask; var content = new List<BetaContentBlockParam>();
            if (ask.File is { } f)
            {
                var data = Convert.ToBase64String(f.Data);
                content.Add(f.ContentType == "application/pdf" ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = data } } : new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = data, MediaType = f.ContentType == "image/png" ? MediaType.ImagePng : MediaType.ImageJpeg } });
            }
            content.Add(new BetaTextBlockParam { Text = ask.Text }); _messages.Add(new BetaUserMessageParam { Content = content });
            _tools = ask.Tools.Select(t => (BetaToolUnion)new BetaTool { Name = t.Name, Description = t.Description, InputSchema = new() { Properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(t.Properties)!, Required = t.Required.ToList() } }).ToList();
            _output = ask.Schema is null ? new() { Effort = Effort.Medium } : new() { Effort = Effort.Medium, Format = new BetaJsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ask.Schema)! } };
        }
        public async Task<ModelTurn> NextAsync(IReadOnlyList<ModelResult> results, CancellationToken ct = default)
        {
            if (results.Count > 0) _messages.Add(new BetaUserMessageParam { Content = results.Select(r => (BetaContentBlockParam)new BetaToolResultBlockParam { ToolUseID = r.CallId, Content = r.Text, IsError = r.Error }).ToList() });
            BetaMessage reply;
            try
            {
                reply = await _client.Beta.Messages.Create(new MessageCreateParams
                {
                    Model = _model, MaxTokens = 16000, System = _ask.Rules, Messages = _messages.ToList(), Tools = _tools, CacheControl = new(), OutputConfig = _output,
                    Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default()
                }, ct);
            }
            catch (Exception ex) when (ex is AnthropicException or HttpRequestException or TimeoutException || ex is OperationCanceledException && !ct.IsCancellationRequested) { throw new TmsException(Words(ex), 502); }
            var usage = reply.Usage; var input = (int)(usage.InputTokens + (usage.CacheReadInputTokens ?? 0) + (usage.CacheCreationInputTokens ?? 0)); var output = (int)usage.OutputTokens;
            var calls = reply.Content.Select(b => b.Value).OfType<BetaToolUseBlock>().Select(u => new ModelCall(u.ID, u.Name, JsonSerializer.SerializeToElement(u.Input))).ToList(); var texts = reply.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text).ToList();
            var stop = reply.StopReason?.Raw();
            if (stop is not ("end_turn" or "tool_use" or "stop_sequence")) throw new AssistantStopException(stop switch { "refusal" => "AI model je odbio ovaj zahtev.", "max_tokens" or "model_context_window_exceeded" => "Odgovor AI modela je predugačak; suzite zahtev.", _ => "AI model nije završio odgovor." }, input, output);
            // Ceo odgovor se vraća kakav je stigao: model ne prihvata svoj tok ako je išta u njemu menjano.
            _messages.Add(new BetaAssistantMessageParam { Content = reply.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
            return new ModelTurn(_ask.Schema is null ? string.Join("\n", texts) : texts.LastOrDefault() ?? "", stop == "tool_use" ? calls : new(), reply.Model.Raw(), input, output);
        }
    }
    private static string Words(Exception ex) => ex switch
    {
        AnthropicUnauthorizedException or AnthropicForbiddenException => "AI servis nije prihvatio ključ.", AnthropicRateLimitException => "AI servis trenutno prima previše zahteva.",
        AnthropicBadRequestException => "AI servis nije prihvatio zahtev.", Anthropic5xxException => "AI servis trenutno ne radi.", _ => "Nema veze sa AI servisom."
    };
}
/// <summary>Model je stao pre kraja; potrošeno se ipak računa.</summary>
public sealed class AssistantStopException : Exception { public int Input { get; } public int Output { get; } public AssistantStopException(string message, int input, int output) : base(message) { Input = input; Output = output; } }

/// <summary>
/// Radi zadatke pomoćnika. Podaci se spremaju i odgovor upisuje u redu operacija terminala, a model se zove van njega:
/// dok model razmišlja, utovar i red čekanja rade kao da ga nema.
/// </summary>
public sealed class AssistantPump
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly IAssistantModel _model; private readonly AssistantOptions _options; private readonly ILogger<AssistantPump> _log;
    public AssistantPump(IServiceScopeFactory scopes, IOperationGate gate, IAssistantModel model, IOptions<AssistantOptions> options, ILogger<AssistantPump> log) { _scopes = scopes; _gate = gate; _model = model; _options = options.Value; _log = log; }
    private async Task<T> Do<T>(Func<AssistantService, T> work, CancellationToken ct)
    {
        using var _ = await _gate.EnterAsync(ct); using var scope = _scopes.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); scope.ServiceProvider.GetRequiredService<IOperatorContext>().Name = "pomoćnik"; await store.BeginAsync(ct);
        try { var r = work(scope.ServiceProvider.GetRequiredService<AssistantService>()); await store.CommitAsync(CancellationToken.None); return r; } catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }
    public Task TickAsync(CancellationToken ct = default) => Do(a => { a.Tick(); return 0; }, ct);

    /// <summary>Jedan zadatak od početka do kraja; false kada nijedan ne čeka.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct = default)
    {
        var (any, work) = await Do(a => a.Take(), ct); if (work is not null) await AskAsync(work, ct); return any;
    }
    private async Task AskAsync(AiWork work, CancellationToken ct)
    {
        int input = 0, output = 0;
        try
        {
            var talk = _model.Start(work.Ask); IReadOnlyList<ModelResult> results = Array.Empty<ModelResult>();
            for (var round = 0; ; round++)
            {
                var turn = await talk.NextAsync(results, ct); input += turn.InputTokens; output += turn.OutputTokens;
                if (turn.Calls.Count == 0) { await Do(a => { a.Finish(work, turn, input, output); return 0; }, ct); return; }
                if (round + 1 >= Math.Max(1, _options.MaxRounds)) throw new TmsException("Za odgovor je trebalo previše upita; suzite pitanje.");
                results = await Do(a => turn.Calls.Select(c => a.Tool(work, c)).ToList(), ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (ex is AssistantStopException stop) { input += stop.Input; output += stop.Output; } else if (ex is not TmsException) _log.LogError(ex, "Greška pomoćnika u zadatku {Task}", work.TaskId);
            await Do(a => { a.Broken(work, ex is TmsException or AssistantStopException ? ex.Message : "Neočekivana greška na serveru.", input, output); return 0; }, ct);
        }
    }
}

public sealed class AssistantLoop : BackgroundService
{
    private const int Parallel = 3;
    private readonly AssistantPump _pump; private readonly AssistantSignal _signal; private readonly ILogger<AssistantLoop> _log;
    public AssistantLoop(AssistantPump pump, AssistantSignal signal, ILogger<AssistantLoop> log) { _pump = pump; _signal = signal; _log = log; }
    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(Enumerable.Range(0, Parallel).Select(i => RunAsync(i, ct)));
    private async Task RunAsync(int worker, CancellationToken ct)
    {
        var next = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Povremeni posao radi samo prvi radnik; ostali samo uzimaju zadatke.
                if (worker == 0 && DateTime.UtcNow >= next) { next = DateTime.UtcNow.AddMinutes(1); await _pump.TickAsync(ct); }
                if (await _pump.RunOnceAsync(ct)) { _signal.Set(); continue; }
                await _signal.WaitAsync(TimeSpan.FromSeconds(20), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { _log.LogError(ex, "Greška u poslu pomoćnika"); try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { return; } }
        }
    }
}
