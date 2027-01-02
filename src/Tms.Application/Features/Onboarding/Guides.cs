using System.Reflection;
using System.Text.Json;
using Tms.Domain.Rules;

namespace Tms.Application;

public record GuideText(string Title, string When, List<string> Steps, string Watch);
public record Guide(string Id, string Route, string Words, GuideText Sr, GuideText En) { public string Role { get; init; } = ""; public GuideText In(string? language) => Localization.MessageCatalog.IsEnglish(language) ? En : Sr; }
public record GuideView(string Id, string Role, string Route, string Title, string When, List<string> Steps, string Watch);

/// <summary>Uputstva u programu: kratke strane po poslovima, kao podaci u folderu Guides, na srpskom i engleskom.</summary>
public static class GuideBook
{
    public static readonly string[] Roles = { "operater", "vozac", "administrator" };
    public static readonly IReadOnlyList<Guide> All = Load();
    private static List<Guide> Load()
    {
        var assembly = Assembly.GetExecutingAssembly(); var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); var all = new List<Guide>();
        foreach (var role in Roles)
        {
            using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.EndsWith($".Guides.{role}.json", StringComparison.Ordinal)))!;
            all.AddRange(JsonSerializer.Deserialize<List<Guide>>(stream, options)!.Select(g => g with { Role = role }));
        }
        return all;
    }
    public static GuideView View(Guide g, string? language) { var t = g.In(language); return new(g.Id, g.Role, g.Route, t.Title, t.When, t.Steps, t.Watch); }

    private static readonly HashSet<string> Skip = new() { "kako", "da", "se", "je", "za", "na", "iz", "od", "do", "sta", "gde", "kada", "mogu", "treba", "uraditi", "radim", "uputstvo", "uputstva", "how", "the", "to", "do", "what", "when", "where", "can", "you", "guide", "for", "and" };
    private static List<string> Stems(string text) => NameMatcher.Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !Skip.Contains(w)).Select(w => w.Length > 5 ? w[..5] : w).Distinct().ToList();

    /// <summary>Strane po tome koliko reči iz pitanja pominju; naslov i ključne reči vrede više od teksta. Traži se na oba jezika.</summary>
    public static List<Guide> Find(string? question)
    {
        var wanted = Stems(question ?? ""); if (wanted.Count == 0) return All.ToList();
        int Score(Guide g)
        {
            HashSet<string> title = Stems(g.Sr.Title + " " + g.En.Title).ToHashSet(), words = Stems(g.Words).ToHashSet(), body = Stems(string.Join(" ", g.Sr.Steps.Concat(g.En.Steps).Append(g.Sr.When).Append(g.En.When))).ToHashSet();
            bool In(HashSet<string> set, string w) => set.Contains(w) || w.Length >= 4 && set.Any(s => s.StartsWith(w, StringComparison.Ordinal) || w.StartsWith(s, StringComparison.Ordinal) && s.Length >= 4);
            return wanted.Sum(w => (In(title, w) ? 4 : 0) + (In(words, w) ? 3 : 0) + (In(body, w) ? 1 : 0));
        }
        var found = All.Select(g => (g, Score: Score(g))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).ToList();
        return found.Where(x => x.Score * 3 >= found[0].Score).Select(x => x.g).ToList();
    }
}
