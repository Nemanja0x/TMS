using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tms.Application.Localization;

/// <summary>
/// Prevod poruka servisa na granici API-ja. Poruke i dnevnik nastaju i čuvaju se na srpskom; ovde se gotov tekst prepoznaje po obrascu
/// i prevodi. Nepoznat tekst se vraća nepromenjen. Bezbedno za istovremene pozive.
/// </summary>
public static class MessageCatalog
{
    private const int CacheLimit = 4096, MaxCachedLength = 1024, MaxDepth = 4;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex Placeholder = new(@"\{(\d+)([#*;,]?)\}", RegexOptions.CultureInvariant);

    private static readonly FrozenDictionary<string, string> Exact;
    /// <summary>Obrasci po prvoj reči, od najodređenijeg; svaki spisak već sadrži i obrasce bez stalne prve reči.</summary>
    private static readonly FrozenDictionary<string, Pattern[]> ByFirstWord;
    private static readonly Pattern[] AnyFirstWord;
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    static MessageCatalog()
    {
        var exact = new Dictionary<string, string>(StringComparer.Ordinal); var patterns = new List<Pattern>();
        foreach (var (sr, en) in MessagesEn.Entries)
            if (Placeholder.IsMatch(sr)) patterns.Add(new Pattern(sr, en)); else exact.TryAdd(sr, en);
        Exact = exact.ToFrozenDictionary(StringComparer.Ordinal);
        var ordered = patterns.OrderByDescending(p => p.LiteralLength).ToList();       // stabilno: pri istoj dužini važi redosled iz spiska
        AnyFirstWord = ordered.Where(p => p.FirstWord is null).ToArray();
        ByFirstWord = ordered.Where(p => p.FirstWord is not null).Select(p => p.FirstWord!).Distinct()
            .ToFrozenDictionary(w => w, w => ordered.Where(p => p.FirstWord is null || p.FirstWord == w).ToArray(), StringComparer.Ordinal);
    }

    /// <summary>Prevodi poruku. <paramref name="language"/> je oznaka jezika ("en", "en-GB") ili vrednost zaglavlja Accept-Language; sve što nije engleski ostavlja srpski tekst.</summary>
    public static string Translate(string message, string? language)
    {
        if (string.IsNullOrWhiteSpace(message) || !IsEnglish(language)) return message;
        if (Cache.TryGetValue(message, out var cached)) return cached;
        var result = Text(message, 0);
        if (message.Length > MaxCachedLength) return result;
        if (Cache.Count >= CacheLimit) Cache.Clear();
        Cache[message] = result;
        return result;
    }

    /// <summary>Od srpskog i engleskog bira onaj koji klijent više želi; pri istoj težini prednost ima ranije naveden.</summary>
    private static bool IsEnglish(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return false;
        double best = 0; var english = false;
        foreach (var item in language.Split(','))
        {
            var parts = item.Split(';'); var primary = parts[0].Trim().Split('-', '_')[0];
            var en = primary.Equals("en", StringComparison.OrdinalIgnoreCase);
            if (!en && !primary.Equals("sr", StringComparison.OrdinalIgnoreCase)) continue;
            double weight = 1;
            foreach (var p in parts.Skip(1).Select(p => p.Trim()))
                if (p.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    && !double.TryParse(p.AsSpan(2), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out weight)) weight = 0;
            if (weight > best) { best = weight; english = en; }
        }
        return english;
    }

    private static string Text(string text, int depth)
    {
        if (Exact.TryGetValue(text, out var exact)) return exact;
        var core = text.Trim();
        if (core.Length == 0) return text;
        if (core.Length != text.Length)
        {
            var translated = Text(core, depth);
            return ReferenceEquals(translated, core) ? text : text[..text.IndexOf(core, StringComparison.Ordinal)] + translated + text[text.TrimEnd().Length..];
        }
        var space = text.IndexOf(' ');
        var candidates = ByFirstWord.GetValueOrDefault(space < 0 ? text : text[..space], AnyFirstWord);
        foreach (var pattern in candidates)
            if (pattern.Match(text) is { } match) return pattern.Render(match, depth);
        return text;
    }

    private static string Value(string value, char kind, int depth) => kind switch
    {
        '*' when depth < MaxDepth => Text(value, depth + 1),
        ';' when depth < MaxDepth => string.Join("; ", value.Split("; ").Select(x => Text(x, depth + 1))),
        ',' when depth < MaxDepth => string.Join(", ", value.Split(", ").Select(x => Text(x, depth + 1))),
        _ => Exact.GetValueOrDefault(value, value)
    };

    private sealed class Pattern
    {
        private readonly string _source, _longest;
        /// <summary>Izraz se pravi tek kada obrazac prvi put zatreba, da pokretanje servisa ne čeka prevođenje svih izraza.</summary>
        private readonly Lazy<Regex> _regex;
        private readonly List<(string Literal, string? Group, char Kind)> _target = new();
        public string? FirstWord { get; }
        public int LiteralLength { get; }

        public Pattern(string sr, string en)
        {
            var literals = Placeholder.Split(sr).Where((_, i) => i % 3 == 0).ToList();       // Split vraća i grupe: tekst, broj, oznaka, tekst...
            LiteralLength = literals.Sum(l => l.Length); _longest = literals.MaxBy(l => l.Length)!;
            var space = literals[0].IndexOf(' ');
            FirstWord = space < 0 ? null : literals[0][..space];
            var source = new StringBuilder(@"\A"); var last = 0;
            foreach (Match m in Placeholder.Matches(sr))
            {
                source.Append(Regex.Escape(sr[last..m.Index])).Append("(?<p").Append(m.Groups[1].Value).Append('>').Append(m.Groups[2].Value == "#" ? @"\S*?" : ".*?").Append(')');
                last = m.Index + m.Length;
            }
            _source = source.Append(Regex.Escape(sr[last..])).Append(@"\z").ToString();
            _regex = new(() => new Regex(_source, RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant, MatchTimeout));
            last = 0;
            foreach (Match m in Placeholder.Matches(en))
            {
                _target.Add((en[last..m.Index], "p" + m.Groups[1].Value, m.Groups[2].Length == 0 ? ' ' : m.Groups[2].Value[0]));
                last = m.Index + m.Length;
            }
            _target.Add((en[last..], null, ' '));
        }

        public Match? Match(string text)
        {
            if (text.Length < LiteralLength || !text.Contains(_longest, StringComparison.Ordinal)) return null;
            try { return _regex.Value.Match(text) is { Success: true } m ? m : null; }
            catch (RegexMatchTimeoutException) { return null; }      // predugačak ili neobičan tekst ostaje kakav jeste
        }

        public string Render(Match match, int depth)
        {
            var sb = new StringBuilder();
            foreach (var (literal, group, kind) in _target)
            {
                sb.Append(literal);
                if (group is not null) sb.Append(Value(match.Groups[group].Value, kind, depth));
            }
            return sb.ToString();
        }
    }
}
