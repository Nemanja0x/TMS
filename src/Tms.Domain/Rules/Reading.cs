using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tms.Domain.Rules;

/// <param name="Exact">Naziv se poklapa ceo; inače je nađen najsličniji i čovek treba da ga potvrdi.</param>
public record NameMatch(int Id, string Name, bool Exact);

/// <summary>Nalaženje zapisa po nazivu kako piše na papiru. Zapis bira servis, a ne model: model samo prepisuje šta piše.</summary>
public static partial class NameMatcher
{
    private static readonly HashSet<string> Legal = new() { "doo", "ad", "dd", "gmbh", "ag", "ltd", "llc", "inc", "srl", "sa", "spa", "bv", "nv", "plc", "kft", "zrt", "ood", "eood", "sp", "co", "company" };
    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")] private static partial Regex Other();

    public static string Plain(string? text)
    {
        var s = (text ?? "").Replace("đ", "dj").Replace("Đ", "Dj").Normalize(NormalizationForm.FormD);
        return new string(s.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
    public static string Compact(string? text) => Other().Replace(Plain(text), "");
    /// <summary>Naziv bez pravnog oblika, kako ga ljudi pišu u poruci.</summary>
    public static string Bare(string? text) => string.Concat(Words(text));
    private static string[] Words(string? text) => Other().Split(Regex.Replace(Plain(text), @"(?<=\b\w)\.(?=\s?\w\b)", "")).Where(w => w.Length > 0 && !Legal.Contains(w)).ToArray();

    /// <summary>Jedan jasan pogodak ili ništa: kada dva zapisa podjednako liče, bira čovek.</summary>
    public static NameMatch? Find(string? text, IEnumerable<(int Id, string Name, string? Code)> options)
    {
        var wanted = Compact(text); if (wanted.Length < 2) return null;
        var all = options.Select(o => (o.Id, o.Name, Keys: new[] { Compact(o.Name), Compact(o.Code), string.Concat(Words(o.Name)) }.Where(k => k.Length > 0).ToArray(), Words: Words(o.Name))).ToList();
        var exact = all.Where(o => o.Keys.Contains(wanted) || string.Concat(Words(text)) is { Length: > 0 } bare && o.Keys.Contains(bare)).ToList();
        if (exact.Count == 1) return new(exact[0].Id, exact[0].Name, true);
        if (exact.Count > 1) return null;
        var words = Words(text); if (words.Length == 0) return null;
        var scored = all.Select(o => (o.Id, o.Name, Score: o.Words.Length == 0 ? 0 : 2d * words.Intersect(o.Words).Count() / (words.Length + o.Words.Length))).Where(o => o.Score >= 0.6).OrderByDescending(o => o.Score).ToList();
        return scored.Count == 0 || scored.Count > 1 && scored[0].Score - scored[1].Score < 0.15 ? null : new(scored[0].Id, scored[0].Name, false);
    }
}

/// <summary>Brojevi u odgovoru kojih nema u podacima: model ume da sabere pogrešno ili izmisli, a čovek to na prvi pogled ne vidi.</summary>
public static partial class NumberCheck
{
    [GeneratedRegex(@"(?<![\p{L}\d_/#]|[\p{L}\d_/#]-)\d{1,3}(?:[ \u00A0\u202F.,]\d{3})+(?:[.,]\d+)?(?![\d\p{L}])|(?<![\p{L}\d_/#]|[\p{L}\d_/#]-)\d+(?:[.,]\d+)?(?![\d\p{L}])")] private static partial Regex Number();
    [GeneratedRegex(@"\d{1,2}[.:/]\d{1,2}(?:[./:]\d{2,4})?|\d{4}-\d{2}-\d{2}|\p{L}+[-/]?\d[\w\-/]*|#\d+")] private static partial Regex NotQuantity();

    /// <summary>Sve vrednosti koje zapis može da znači: „1.234“ je i hiljadu dvesta trideset četiri i 1,234.</summary>
    public static IEnumerable<decimal> Values(string number)
    {
        var s = number.Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "");
        var bare = s.Replace(".", "").Replace(",", "");
        var last = s.LastIndexOfAny(new[] { '.', ',' });
        if (last < 0 || s.Length - last - 1 == 3) if (decimal.TryParse(bare, NumberStyles.None, CultureInfo.InvariantCulture, out var whole)) yield return whole;
        if (last > 0 && decimal.TryParse(s[..last].Replace(".", "").Replace(",", "") + "." + s[(last + 1)..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dec)) yield return dec;
    }

    public static List<string> Missing(string answer, IEnumerable<string> data)
    {
        var known = data.SelectMany(d => Number().Matches(d).SelectMany(m => Values(m.Value))).ToHashSet();
        var text = NotQuantity().Replace(answer, m => char.IsDigit(m.Value[0]) && decimal.TryParse(m.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ? m.Value : " ");
        return Number().Matches(text).Select(m => m.Value).Distinct().Where(n =>
        {
            var values = Values(n).ToList();
            if (values.Count == 0 || values.Any(v => v < 10)) return false;      // mali brojevi su redni brojevi i nabrajanja
            // Zaokružen broj iz podataka je u redu: 12.345,6 sme da se napiše kao 12.346.
            return !values.Any(v => known.Contains(v) || known.Any(k => Math.Abs(k - v) < (v == decimal.Truncate(v) ? 1m : 0.1m)) || known.Any(k => k >= 1000 && Math.Abs(k / 1000m - v) < 0.1m));
        }).ToList();
    }
}
