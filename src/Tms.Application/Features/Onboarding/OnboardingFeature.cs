using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Da li su posle pokretanja zatvorene vežbe čiji je probni terminal nestao.</summary>
public class TrainingClock { public bool Swept { get; set; } }

/// <summary>Funkcija: brzo postavljanje i obuka.</summary>
public sealed class OnboardingFeature : IFeature
{
    public const string Manage = "onboarding.manage", Train = "training.take";
    public static readonly (string Key, string Description)[] Permissions = { (Manage, "Postavljanje terminala, uporedni rad i zapisi o obuci"), (Train, "Vežbe na probnom terminalu") };

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, OnboardingFeature>().AddScoped<SetupService>().AddScoped<CutoverService>().AddScoped<TrainingService>().AddSingleton<TrainingClock>();

    private readonly SetupService _setup; private readonly CutoverService _cutover; private readonly TrainingService _training; private readonly TrainingClock _clock; private readonly ITmsStore _store; private readonly TerminalService _terminal;
    public OnboardingFeature(SetupService setup, CutoverService cutover, TrainingService training, TrainingClock clock, ITmsStore store, TerminalService terminal) { _setup = setup; _cutover = cutover; _training = training; _clock = clock; _store = store; _terminal = terminal; }

    public IEnumerable<AttentionItem> Attention()
    {
        foreach (var x in _cutover.Broken()) yield return new(AttentionLevel.Today, "cutover", $"Uslov za prelazak je potvrđen, a podaci ga više ne podržavaju: {x.Title}", "Otvorite uslove za prelazak, pa rešite razlog ili povucite potvrdu.", "/postavljanje/prelazak");
    }
    public Task TickAsync(CancellationToken ct = default)
    {
        if (!_clock.Swept) { _clock.Swept = true; _training.CloseLost(); }
        return _training.TickAsync(1m, ct);
    }

    public IEnumerable<FeatureTool> Tools()
    {
        yield return new("uputstvo", "Kako se nešto radi u programu: strane uputstva sa koracima. Koristi za svako pitanje „kako da“ i odgovaraj samo onim što u njima piše.", new[] { ("pitanje", "string", "Pitanje ili posao, rečima", false) }, Guides, new[] { " kako da ", " kako se ", "uputstv", " how do i ", " how to ", " how can i ", " guide" });
        yield return new("postavljanje", "Postavljanje terminala: šta je urađeno, šta nedostaje i gde se popunjava.", Array.Empty<(string, string, string, bool)>(), _ => Setup(), new[] { "postavljanj", "postavljen", " setup", "onboard" }, Manage);
        yield return new("vezbe", "Ishod vežbi na probnom terminalu, sa greškama i onim što treba ponoviti. Bez imena ljudi.", new[] { ("zapis", "integer", "Broj zapisa o vežbi; prazno za poslednjih dvadeset", false) }, Exercise, new[] { " vezb", " exercise", " training run" }, Train);
    }
    private static ToolAnswer Guides(JsonElement input)
    {
        var q = input.TryGetProperty("pitanje", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null; var english = LooksEnglish(q); var found = GuideBook.Find(q).Take(string.IsNullOrWhiteSpace(q) ? 50 : 3).ToList();
        string? language = english ? "en" : null;
        return new("Uputstva", found.Count > 0 && !string.IsNullOrWhiteSpace(q) ? $"/uputstva?strana={found[0].Id}" : "/uputstva", new() { "Strana", "Korak", "Šta se radi" },
            string.IsNullOrWhiteSpace(q) ? found.Select(g => new List<string> { g.In(language).Title, "", g.In(language).When }).ToList() : found.SelectMany(g => g.In(language).Steps.Select((s, i) => new List<string> { g.In(language).Title, (i + 1).ToString(CultureInfo.InvariantCulture), s }).Append(new() { g.In(language).Title, "!", g.In(language).Watch })).ToList());
    }
    private static bool LooksEnglish(string? q) => q is not null && (" " + q.ToLowerInvariant() + " ") is var t && (t.Contains(" how ") || t.Contains(" the ") || t.Contains(" do i "));
    private ToolAnswer Setup()
    {
        var o = _setup.Overview(); string State(SetupState s) => s switch { SetupState.Done => "urađeno", SetupState.Partial => "nepotpuno", _ => "nije počelo" };
        return new("Postavljanje terminala", "/postavljanje", new() { "Korak", "Stanje", "Šta nedostaje" }, o.Steps.SelectMany(s => s.Issues.Count == 0 ? new[] { new List<string> { s.Title, State(s.State), "" } } : s.Issues.Take(15).Select(i => new List<string> { s.Title, State(s.State), i.Text })).ToList());
    }
    private ToolAnswer Exercise(JsonElement input)
    {
        int? id = input.TryGetProperty("zapis", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : null; string Status(TrainingStatus s) => s switch { TrainingStatus.Passed => "položeno", TrainingStatus.Failed => "nije položeno", TrainingStatus.Abandoned => "prekinuto", _ => "u toku" };
        var runs = _store.Set<TrainingRun>().Where(r => id == null || r.Id == id).OrderByDescending(r => r.Id).Take(20).ToList().Select(_training.View).ToList();
        return new("Vežbe", "/obuka", new() { "Zapis", "Vežba", "Dan", "Ishod", "Ocena", "Greške", "Šta ponoviti" }, runs.Select(r => new List<string> { r.Id.ToString(CultureInfo.InvariantCulture), r.Title, _terminal.ToLocal(r.StartedUtc).ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture), Status(r.Status), r.Score.ToString(CultureInfo.InvariantCulture), string.Join("; ", r.Mistakes), string.Join("; ", r.Advice.Select(a => a.Text)) }).ToList());
    }
}
