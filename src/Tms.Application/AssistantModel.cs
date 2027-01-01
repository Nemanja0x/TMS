using System.Text.Json;

namespace Tms.Application;

/// <summary>Podešavanja pomoćnika (odeljak Assistant). Bez ključa pomoćnik radi po pravilima i ništa ne šalje van terminala.</summary>
public class AssistantOptions
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "claude-opus-5-6";
    /// <summary>Druga adresa servisa (posrednik u mreži firme); prazno: adresa proizvođača.</summary>
    public string Url { get; set; } = "";
    /// <summary>Koliko tokena dnevno sme da se potroši; posle toga do ponoći odgovara samo po pravilima. 0 = bez granice.</summary>
    public int DailyTokenLimit { get; set; } = 2_000_000;
    public int MaxRounds { get; set; } = 8;
    public int TimeoutSeconds { get; set; } = 180;
    /// <summary>Vreme (po satu terminala) kada servis sam pripremi dnevni pregled, npr. 06:00; prazno: ne priprema ga.</summary>
    public string DailyAt { get; set; } = "06:00";
    /// <summary>Koliko dana se čuvaju pitanja, odgovori i pročitani papiri; 0 = trajno. Odluke o predlozima se ne brišu.</summary>
    public int KeepDays { get; set; } = 90;
    /// <summary>Imena ljudi se šalju modelu kako pišu; inače ih zamenjuje oznaka, a u odgovoru se vraćaju.</summary>
    public bool SendNames { get; set; } = false;
}

public record ModelFile(string ContentType, byte[] Data);
/// <param name="Properties">Polja upita kao JSON Schema (sadržaj odeljka properties).</param>
public record ModelTool(string Name, string Description, string Properties, string[] Required);
public record ModelCall(string Id, string Name, JsonElement Input);
public record ModelResult(string CallId, string Text, bool Error);
/// <param name="Schema">Oblik odgovora kao JSON Schema; prazno kada je odgovor običan tekst.</param>
public record ModelAsk(string Rules, string Text, ModelFile? File, IReadOnlyList<ModelTool> Tools, string? Schema);
public record ModelTurn(string Text, IReadOnlyList<ModelCall> Calls, string Model, int InputTokens, int OutputTokens);

/// <summary>Jedan razgovor sa modelom. Pamti ceo tok, jer model traži da mu se vrati nepromenjen.</summary>
public interface IAssistantTalk { Task<ModelTurn> NextAsync(IReadOnlyList<ModelResult> results, CancellationToken ct = default); }

/// <summary>AI model. Zove se van transakcije i van reda operacija terminala, pa njegovo kašnjenje ne zadržava rad.</summary>
public interface IAssistantModel
{
    /// <summary>Zašto modela nema; prazno kada je spreman. Tada pomoćnik radi po pravilima i to jasno piše.</summary>
    string? Unavailable { get; }
    IAssistantTalk Start(ModelAsk ask);
}

/// <summary>Javlja pozadinskom poslu da ima novog zadatka, da se na odgovor ne čeka sledeća provera.</summary>
public sealed class AssistantSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);
    public void Set() { try { _signal.Release(); } catch (SemaphoreFullException) { } }
    public Task<bool> WaitAsync(TimeSpan time, CancellationToken ct) => _signal.WaitAsync(time, ct);
}
