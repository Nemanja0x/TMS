using System.Text.RegularExpressions;

namespace Tms.Domain.Rules;

/// <param name="Kind">Vrsta kojoj zapis pripada, da „ruka 3“ ne nađe rezervoar 3.</param>
/// <param name="Within">Naziv mesta na kom stoji (ostrvo za ruku), da „ruka 3 na A2“ bude jedna ruka.</param>
public record FaultOption(AssetKind Kind, int Id, string Name, string? Within);
public record FaultRead(FaultOption? Option, List<FaultOption> Candidates, string Title, string? StopWord);

/// <summary>Iz rečenice kojom čovek prijavljuje kvar nalazi opremu, kratak naziv i reč zbog koje bi oprema trebalo da stane. Bez modela.</summary>
public static partial class FaultText
{
    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")] private static partial Regex Split();
    [GeneratedRegex(@"(\d+)\D*$")] private static partial Regex LastNumber();
    private static readonly (string Stem, AssetKind Kind)[] Kinds =
    {
        ("ruk", AssetKind.Arm), ("ruci", AssetKind.Arm), ("arm", AssetKind.Arm), ("rezervoar", AssetKind.Tank), ("tank", AssetKind.Tank), ("ostrv", AssetKind.Bay), ("bay", AssetKind.Bay), ("island", AssetKind.Bay), ("meril", AssetKind.Meter), ("meter", AssetKind.Meter),
        ("pump", AssetKind.Pump), ("filt", AssetKind.Filter), ("crev", AssetKind.Hose), ("hose", AssetKind.Hose), ("kompresor", AssetKind.Compressor), ("compressor", AssetKind.Compressor)
    };
    /// <summary>Reči zbog kojih se predlaže da oprema odmah izađe iz rada. Odlučuje čovek.</summary>
    private static readonly string[] Stops = { "curi", "cure", "curenj", "proc", "leak", "dim", "smoke", "varnic", "spark", "gori", "fire", "pukl", "pukao", "puklo", "burst", "broken", "ne radi", "not work", "stoji", "stopped", "neisprav", "pokvar", "kvar" };

    public static FaultRead Read(string text, IReadOnlyList<FaultOption> options)
    {
        var plain = NameMatcher.Plain(text); var words = Split().Split(plain).Where(w => w.Length > 0).ToArray();
        var title = Title(text); var padded = " " + string.Join(' ', words) + " "; var stop = Stops.FirstOrDefault(s => padded.Contains(" " + s, StringComparison.Ordinal));
        // Naziv koji u rečenici piše ceo, makar razdvojen razmakom ili crticom; duži pobeđuje kraći.
        var said = new HashSet<string>(); for (var i = 0; i < words.Length; i++) { var joined = ""; for (var n = 0; n < 6 && i + n < words.Length; n++) said.Add(joined += words[i + n]); }
        var named = options.Select(o => (Option: o, Key: NameMatcher.Compact(o.Name))).Where(x => x.Key.Length > 1 && said.Contains(x.Key)).ToList();
        var kinds = Mentioned(words); var found = kinds.Count == 0 ? new() : Numbered(words, options, kinds, named.Select(x => x.Option.Name).ToHashSet());
        if (named.Count > 0)
        {
            var longest = named.Max(x => x.Key.Length); var best = named.Where(x => x.Key.Length == longest).Select(x => x.Option).ToList();
            // „Ruka 3 na A2“: naziv ostrva samo sužava izbor ruke.
            if (found.Count > 0 && best.All(o => !kinds.Contains(o.Kind) || o.Kind == AssetKind.Bay)) return Pick(found, title, stop);
            if (best.Count > 1 && best.Where(o => kinds.Contains(o.Kind)).ToList() is { Count: > 0 } sameKind) best = sameKind;
            return Pick(best, title, stop);
        }
        return Pick(found, title, stop);
    }
    private static FaultRead Pick(List<FaultOption> found, string title, string? stop) => new(found.Count == 1 ? found[0] : null, found.Count > 1 ? found.Take(12).ToList() : new(), title, stop);
    private static List<AssetKind> Mentioned(string[] words) => words.SelectMany(w => Kinds.Where(k => w.StartsWith(k.Stem, StringComparison.Ordinal)).Select(k => k.Kind)).Distinct().ToList();

    private static List<FaultOption> Numbered(string[] words, IReadOnlyList<FaultOption> options, List<AssetKind> kinds, HashSet<string> places)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (Kinds.Where(k => words[i].StartsWith(k.Stem, StringComparison.Ordinal)).Select(k => (AssetKind?)k.Kind).FirstOrDefault() is not { } kind) continue;
            var number = words.Skip(i + 1).Take(2).FirstOrDefault(w => w.All(char.IsDigit)); if (number is null) continue;
            var same = options.Where(o => o.Kind == kind && LastNumber().Match(o.Name) is { Success: true } m && m.Groups[1].Value.TrimStart('0') == number.TrimStart('0')).ToList();
            var here = same.Where(o => o.Within is not null && places.Contains(o.Within)).ToList(); if (here.Count > 0) same = here;
            if (same.Count > 0) return same;
        }
        // Pomenuta je vrsta bez broja: ako je na terminalu samo jedna takva, na nju se misli.
        foreach (var kind in kinds) if (options.Where(o => o.Kind == kind).ToList() is { Count: 1 } only) return only;
        return new();
    }
    private static string Title(string text)
    {
        var s = text.Trim(); var end = s.IndexOfAny(new[] { '.', '!', '?', '\n', ';' }); if (end > 8) s = s[..end]; s = s.Trim();
        if (s.Length > 90) { var cut = s.LastIndexOf(' ', 90); s = s[..(cut > 40 ? cut : 90)]; }
        return s.Length == 0 ? s : char.ToUpper(s[0], System.Globalization.CultureInfo.InvariantCulture) + s[1..];
    }
}
