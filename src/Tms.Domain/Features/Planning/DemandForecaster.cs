namespace Tms.Domain.Planning;

public enum DemandBasis { None, Average, Weekly }
/// <param name="Statistical">Koliko kaže istorija.</param>
/// <param name="Known">Koliko je za taj dan već zakazano, otvoreno po nalozima i naručeno.</param>
/// <param name="Expected">Veće od to dvoje.</param>
public sealed record DemandPoint(DateOnly Day, decimal Expected, decimal Low, decimal High, decimal Statistical, decimal Known);
/// <param name="Weekdays">Udeo svakog dana u odnosu na prosek, od ponedeljka; 1 = prosečan dan.</param>
/// <param name="Checks">Na koliko ranijih provera počiva raspon; 0: raspon je najmanji i najveći dan.</param>
public sealed record DemandForecast(DemandBasis Basis, int HistoryDays, decimal DailyL, decimal? TrendPercent, decimal[] Weekdays, int Checks, List<DemandPoint> Points);

/// <summary>
/// Prognoza otpreme po danima iz proste statistike: prosek poslednje četiri nedelje, puta uobičajen udeo tog dana u nedelji,
/// uz polovinu kretanja u odnosu na četiri nedelje pre toga. Raspon nije pretpostavka, nego greška istog računa na ranijim danima.
/// Ništa se ne trenira i svaki broj može da se proveri na papiru.
/// </summary>
public static class DemandForecaster
{
    public const int MinDays = 7, WeeklyDays = 28, TrendDays = 56, ProfileDays = 84;
    private const int BacktestWeeks = 8, MinChecks = 14; private const decimal MaxTrend = 0.3m, WeakDay = 0.2m;
    private static int Index(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    /// <param name="history">Otprema po danima, bez rupa; poslednji član je dan pre <paramref name="first"/>.</param>
    /// <param name="known">Zakazane i naručene količine od prvog dana; može biti kraće od horizonta.</param>
    public static DemandForecast Run(IReadOnlyList<decimal> history, DateOnly first, int days, IReadOnlyList<decimal>? known = null)
    {
        // Istorija počinje prvim danom kada je robe bilo: dani pre uvođenja robe ne smeju da spuste prosek.
        var skip = 0; while (skip < history.Count && history[skip] <= 0) skip++;
        var h = history.Skip(skip).ToArray(); var m = Model.Of(h, first);
        var errors = m.Basis == DemandBasis.Weekly ? Errors(h, first) : new List<decimal>(); var tested = errors.Count >= MinChecks; errors.Sort();
        decimal low = tested ? Quantile(errors, 0.1m) : 0, high = tested ? Quantile(errors, 0.9m) : 0;
        decimal Min(int w) => m.Basis == DemandBasis.Weekly ? Same(h, first, w).Min() : h.Length == 0 ? 0 : h.Min();
        decimal Max(int w) => m.Basis == DemandBasis.Weekly ? Same(h, first, w).Max() : h.Length == 0 ? 0 : h.Max();
        var points = new List<DemandPoint>(days);
        for (var i = 0; i < days; i++)
        {
            var day = first.AddDays(i); var w = Index(day); var booked = known is not null && i < known.Count ? Math.Max(0, known[i]) : 0; var s = m.At(i, w); decimal lo, hi;
            if (m.Basis == DemandBasis.None) lo = hi = booked;
            else if (tested && m.Weekdays[w] >= WeakDay) { lo = s * (1 + low); hi = s * (1 + high); }
            else { lo = Min(w); hi = Max(w); }
            var expected = Math.Max(s, booked);
            points.Add(new(day, R(expected), R(Math.Clamp(lo, 0, expected)), R(Math.Max(hi, expected)), R(s), R(booked)));
        }
        return new(m.Basis, h.Length, R(m.Level), m.Trend is { } g ? Math.Round(g * 100, 1) : null, m.Weekdays.Select(x => Math.Round(x, 3)).ToArray(), tested ? errors.Count : 0, points);
    }
    private static decimal R(decimal v) => Math.Round(v, 0);

    /// <summary>Prosek, kretanje i udeo dana, izračunati samo iz zadatog niza.</summary>
    private sealed record Model(DemandBasis Basis, decimal Level, decimal? Trend, decimal[] Weekdays)
    {
        public static Model Of(ReadOnlySpan<decimal> h, DateOnly first)
        {
            var flat = Enumerable.Repeat(1m, 7).ToArray(); var n = h.Length;
            if (n < MinDays) return new(DemandBasis.None, n == 0 ? 0 : Avg(h), null, flat);
            if (n < WeeklyDays) return new(DemandBasis.Average, Avg(h), null, flat);
            var level = Avg(h[^WeeklyDays..]); var window = h[^(Math.Min(n, ProfileDays) / 7 * 7)..]; var mean = Avg(window); var factors = new decimal[7];
            for (var i = 0; i < window.Length; i++) factors[Index(first.AddDays(i - window.Length))] += window[i];
            for (var i = 0; i < 7; i++) factors[i] = mean <= 0 ? 1 : factors[i] / (window.Length / 7) / mean;
            decimal? trend = null;
            if (n >= TrendDays) { var before = Avg(h[^TrendDays..^WeeklyDays]); trend = before <= 0 ? 0 : Math.Clamp((level - before) / before, -MaxTrend, MaxTrend); }
            return new(DemandBasis.Weekly, level, trend, factors);
        }
        /// <summary>Kretanje se meri od sredine poslednje četiri nedelje i posle toga se ne nastavlja unedogled.</summary>
        public decimal At(int ahead, int weekday) => Basis == DemandBasis.None ? 0 : Math.Max(0, Level * (1 + (Trend ?? 0) / 2 * Math.Min(14 + ahead, 28) / 28m)) * Weekdays[weekday];
        private static decimal Avg(ReadOnlySpan<decimal> x) { decimal sum = 0; foreach (var v in x) sum += v; return sum / x.Length; }
    }

    /// <summary>Isti račun puštan nedelju po nedelju unazad: odnos greške i prognoze za sledećih četrnaest dana.</summary>
    private static List<decimal> Errors(decimal[] h, DateOnly first)
    {
        var errors = new List<decimal>();
        for (var week = 1; week <= BacktestWeeks; week++)
        {
            var cut = h.Length - 7 * week; if (cut < WeeklyDays) break;
            var start = first.AddDays(-7 * week); var m = Model.Of(h.AsSpan(0, cut), start);
            for (var i = 0; i < 14 && cut + i < h.Length; i++) { var w = Index(start.AddDays(i)); var e = m.At(i, w); if (e > 0 && m.Weekdays[w] >= WeakDay) errors.Add((h[cut + i] - e) / e); }
        }
        return errors;
    }
    private static IEnumerable<decimal> Same(decimal[] h, DateOnly first, int weekday) => h.Select((v, i) => (v, Day: first.AddDays(i - h.Length))).Skip(Math.Max(0, h.Length - ProfileDays)).Where(x => Index(x.Day) == weekday).Select(x => x.v).DefaultIfEmpty(0);
    private static decimal Quantile(List<decimal> sorted, decimal q) { var at = q * (sorted.Count - 1); var i = (int)at; return i + 1 >= sorted.Count ? sorted[^1] : sorted[i] + (sorted[i + 1] - sorted[i]) * (at - i); }
}
