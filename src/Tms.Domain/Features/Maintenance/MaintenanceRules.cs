namespace Tms.Domain.Rules;

public enum PlanState { Ok, DueSoon, Overdue, Inactive }
/// <param name="Liters">Koliko je prošlo od poslednjeg pregleda.</param>
public record PlanDue(PlanState State, DateOnly? DueOn, int? DaysLeft, decimal Liters, decimal? LitersLeft, int Loads, int? LoadsLeft);

/// <summary>Rok redovnog pregleda: važi prvi uslov koji se ispuni.</summary>
public static class PlanRules
{
    public static PlanDue Due(MaintenancePlan p, DateOnly lastDone, DateOnly today, decimal liters, int loads)
    {
        DateOnly? on = p.EveryDays > 0 ? lastDone.AddDays(p.EveryDays) : null; int? days = on is { } d ? d.DayNumber - today.DayNumber : null;
        decimal? left = p.EveryVolumeL > 0 ? p.EveryVolumeL - liters : null; int? loadsLeft = p.EveryLoads > 0 ? p.EveryLoads - loads : null;
        var state = !p.Active ? PlanState.Inactive : days < 0 || left <= 0 || loadsLeft <= 0 ? PlanState.Overdue
            : days <= p.WarnDays || left <= p.EveryVolumeL * 0.1m || loadsLeft <= p.EveryLoads * 0.1m ? PlanState.DueSoon : PlanState.Ok;
        return new(state, on, days, liters, left, loads, loadsLeft);
    }
}

/// <summary>Jedno točenje, onako kako ga je izmerio računar protoka.</summary>
public record LoadSample(DateTime EndedUtc, decimal Liters, decimal Minutes, bool Normal, string? Fault);
public record FlowDrop(int RecentLoads, decimal RecentLpm, int EarlierLoads, decimal EarlierLpm, decimal DropPercent);
public record Interruptions(int Count, int Loads, string? Fault, int FaultCount);

/// <summary>Da li oprema slabi, samo po brojevima koji su već u programu. Poredi opremu sa njom samom, a ne sa nekom normom.</summary>
public static class WeaknessRules
{
    /// <summary>Kraća i manja točenja ne govore o protoku: u njima preovladava polazak i zaustavljanje.</summary>
    public const decimal MinLiters = 500m, MinMinutes = 0.5m;
    public const int MaxEarlier = 60;

    private static decimal Median(List<decimal> v) { v.Sort(); var n = v.Count; return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2; }

    /// <param name="since">Poslednja popravka: posle nje se ponovo skuplja pun niz novih točenja, pa se popravljena oprema ne prijavljuje zbog starih.</param>
    public static FlowDrop? Flow(IEnumerable<LoadSample> loads, int recent, decimal dropPercent, DateTime? since)
    {
        var good = loads.Where(l => l.Normal && l.Liters >= MinLiters && l.Minutes >= MinMinutes).OrderByDescending(l => l.EndedUtc).ToList();
        var last = good.Take(recent).ToList(); if (recent < 3 || last.Count < recent || since is { } s && last.Any(l => l.EndedUtc <= s)) return null;
        var earlier = good.Skip(recent).Take(MaxEarlier).ToList(); if (earlier.Count < recent) return null;
        decimal now = Median(last.Select(l => l.Liters / l.Minutes).ToList()), before = Median(earlier.Select(l => l.Liters / l.Minutes).ToList());
        var drop = before <= 0 ? 0 : (1 - now / before) * 100m;
        return drop >= dropPercent ? new(last.Count, Math.Round(now), earlier.Count, Math.Round(before), Math.Round(drop, 1)) : null;
    }

    public static Interruptions? Interrupted(IEnumerable<LoadSample> loads, int atLeast, DateTime from)
    {
        var all = loads.Where(l => l.EndedUtc > from).ToList(); var bad = all.Where(l => !l.Normal).ToList(); if (atLeast < 1 || bad.Count < atLeast) return null;
        var fault = bad.Where(l => !string.IsNullOrWhiteSpace(l.Fault)).GroupBy(l => l.Fault!.Trim()).OrderByDescending(g => g.Count()).FirstOrDefault();
        return new(bad.Count, all.Count, fault?.Key, fault?.Count() ?? 0);
    }

    /// <summary>Merilo odlazi na istu stranu i već je potrošilo pola dozvoljene greške, ili poslednje baždarenje nije uspelo.</summary>
    public static bool Drifts(decimal previousError, decimal lastError, decimal allowed, bool passed) =>
        !passed || Math.Sign(previousError) == Math.Sign(lastError) && Math.Abs(lastError) > Math.Abs(previousError) && Math.Abs(lastError) >= allowed / 2;
}

/// <summary>Pouzdanost opreme u periodu. Prazna vrednost znači da nema dovoljno kvarova za računanje, a ne nulu.</summary>
public record Reliability(decimal PeriodHours, decimal DownHours, decimal? AvailabilityPercent, int Faults, decimal? HoursBetweenFaults, decimal? HoursToRepair);

public static class ReliabilityRules
{
    /// <summary>Ukupno vreme van rada; periodi koji se preklapaju broje se jednom.</summary>
    public static decimal DownHours(IEnumerable<(DateTime From, DateTime To)> periods, DateTime from, DateTime to)
    {
        decimal hours = 0; DateTime? end = null;
        foreach (var (a, b) in periods.Select(p => (From: p.From < from ? from : p.From, To: p.To > to ? to : p.To)).Where(p => p.To > p.From).OrderBy(p => p.From))
        {
            var start = end is { } e && e > a ? e : a; if (b > start) hours += (decimal)(b - start).TotalHours;
            if (end is null || b > end) end = b;
        }
        return hours;
    }
    public static Reliability Of(DateTime from, DateTime to, decimal down, int faults, IReadOnlyCollection<decimal> repairs)
    {
        var period = Math.Max(0, (decimal)(to - from).TotalHours); down = Math.Min(down, period);
        return new(Math.Round(period, 1), Math.Round(down, 1), period <= 0 ? null : Math.Round((1 - down / period) * 100m, 2), faults,
            faults == 0 ? null : Math.Round((period - down) / faults, 1), repairs.Count == 0 ? null : Math.Round(repairs.Average(), 1));
    }
}

public static class PermitRules
{
    public static bool InLimits(GasLimit l, decimal value) => !(value < l.Min) && !(value > l.Max);

    /// <summary>Zašto merenje gasa ne dozvoljava rad; prazno kada je u redu.</summary>
    public static string? GasProblem(WorkPermitType type, IReadOnlyList<GasReading> readings, DateTime now)
    {
        if (!type.GasRequired) return null;
        if (type.GasLimits.Count == 0) return "Vrsta dozvole traži merenje gasa, a granice nisu unete.";
        foreach (var l in type.GasLimits)
        {
            var last = readings.Where(r => string.Equals(r.Gas, l.Gas, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.AtUtc).LastOrDefault();
            if (last is null) return $"Nema merenja: {l.Gas}.";
            // Ocenjuje se po granici koja važi sada, ne po onoj iz trenutka merenja.
            if (!InLimits(l, last.Value)) return $"Merenje van granica: {l.Gas}.";
            if (type.GasRepeatMinutes > 0 && now - last.AtUtc > TimeSpan.FromMinutes(type.GasRepeatMinutes)) return $"Merenje je zastarelo i mora da se ponovi: {l.Gas}.";
        }
        return null;
    }
    public static bool Overlap(DateTime fromA, DateTime toA, DateTime fromB, DateTime toB) => fromA < toB && fromB < toA;
}
