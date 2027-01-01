namespace Tms.Domain.Rules;

/// <param name="Percent">Koliki deo ovog odsečka je ušao u vreme stajanja.</param>
public record LaytimeStep(DateTime FromUtc, DateTime ToUtc, decimal Percent, string? Reason, decimal CountedHours);
public record LaytimeResult(DateTime StartUtc, DateTime EndUtc, bool Final, decimal AllowedHours, decimal UsedHours, DateTime? ExpiredUtc, decimal DemurrageHours, decimal SavedHours, decimal Demurrage, decimal Despatch, List<LaytimeStep> Steps);

/// <summary>
/// Vreme stajanja broda. Teče od isteka roka po obaveštenju o spremnosti ili od vezivanja, šta je pre, do skidanja creva.
/// Zastoji ulaze onoliko koliko je ugovoreno; kada ugovoreno vreme istekne, po pravilu se više ne odbijaju.
/// </summary>
public static class Laytime
{
    public static LaytimeResult? Compute(VesselCall c, DateTime nowUtc)
    {
        DateTime? notice = c.ReadyUtc?.AddHours((double)c.NoticeHours), start = notice is null ? c.BerthedUtc : c.BerthedUtc is { } b && b < notice ? b : notice;
        if (start is not { } from) return null;
        var to = c.HosesOffUtc ?? nowUtc; if (to < from) to = from;
        // Granice svih zastoja dele vreme na odsečke; gde se zastoji preklapaju, važi onaj koji najviše odbija.
        var stops = c.Stoppages.Select(s => (From: s.FromUtc < from ? from : s.FromUtc, To: s.ToUtc is { } e && e < to ? e : to, Stop: s)).Where(s => s.To > s.From).ToList();
        var marks = stops.SelectMany(s => new[] { s.From, s.To }).Append(from).Append(to).Distinct().Order().ToList();
        var steps = new List<LaytimeStep>(); decimal used = 0; DateTime? expired = null;
        for (var i = 0; i + 1 < marks.Count; i++)
        {
            DateTime a = marks[i], z = marks[i + 1];
            var stop = stops.Where(s => s.From <= a && s.To >= z).Select(s => s.Stop).MinBy(s => s.CountsPercent);
            var percent = stop?.CountsPercent ?? 100m; var after = stop is not null && c.OnceOnDemurrage && stop.Party != StoppageParty.Vessel ? 100m : percent;
            if (expired is null && percent > 0)
            {
                // Trenutak isteka može pasti usred odsečka; od njega važi drugo pravilo.
                var hit = a.AddHours((double)((c.AllowedHours - used) / (percent / 100m)));
                if (hit < z) { if (hit > a) Add(a, hit, percent, stop); expired = hit < a ? a : hit; a = expired.Value; }
            }
            Add(a, z, expired is null ? percent : after, stop);
        }
        void Add(DateTime a, DateTime z, decimal percent, Stoppage? stop) { var h = (decimal)(z - a).TotalHours * percent / 100m; used += h; steps.Add(new LaytimeStep(a, z, percent, stop?.Reason, Math.Round(h, 2))); }
        decimal over = Math.Max(0, used - c.AllowedHours), saved = c.HosesOffUtc is null ? 0 : Math.Max(0, c.AllowedHours - used);
        return new LaytimeResult(from, to, c.HosesOffUtc is not null, c.AllowedHours, Math.Round(used, 2), expired, Math.Round(over, 2), Math.Round(saved, 2), Math.Round(over / 24m * c.DemurragePerDay, 2), Math.Round(saved / 24m * c.DespatchPerDay, 2), steps);
    }
}

/// <summary>Kontrolna cifra IMO broja: poslednja cifra je zbir prvih šest pomnoženih sa 7 do 2.</summary>
public static class ImoNumber
{
    public static bool Valid(string value) => value.Length == 7 && value.All(char.IsAsciiDigit) && Enumerable.Range(0, 6).Sum(i => (value[i] - '0') * (7 - i)) % 10 == value[6] - '0';
}
