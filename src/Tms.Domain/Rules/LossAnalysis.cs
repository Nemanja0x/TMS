namespace Tms.Domain.Rules;

public record CalibrationResult(decimal Ratio, decimal ErrorPercent, decimal SpreadPercent, bool Passed);
public static class MeterCalibrationRules
{
    /// <summary>
    /// Iz probnih točenja: odnos stvarne i pokazane količine (po zbiru, pa veće točenje više i utiče), greška merila i rasipanje između točenja.
    /// </summary>
    public static CalibrationResult Evaluate(IReadOnlyCollection<CalibrationRun> runs, decimal allowedErrorPercent, decimal allowedSpreadPercent)
    {
        if (runs.Count == 0) throw new DomainException("Unesite bar jedno probno točenje.");
        if (runs.Any(r => r.IndicatedL <= 0 || r.ReferenceL <= 0)) throw new DomainException("Pokazana i stvarna količina probnog točenja moraju biti veće od nule.");
        var errors = runs.Select(r => (r.IndicatedL - r.ReferenceL) / r.ReferenceL * 100m).ToList();
        decimal indicated = runs.Sum(r => r.IndicatedL), reference = runs.Sum(r => r.ReferenceL);
        var error = Math.Round((indicated - reference) / reference * 100m, 4); var spread = Math.Round(errors.Max() - errors.Min(), 4);
        return new CalibrationResult(Math.Round(reference / indicated, 6), error, spread, Math.Abs(error) <= allowedErrorPercent && spread <= allowedSpreadPercent);
    }
}

/// <summary>Svođenje zapremine na 15 °C za potrebe analize. Nije merni podatak i ne koristi se za obračun robe.</summary>
public static class Expansion
{
    /// <summary>Koeficijent širenja na 15 °C iz gustine, po grupama naftnih derivata.</summary>
    public static decimal Alpha(MaterialGroup group, decimal density15)
    {
        if (density15 <= 0) return 0;
        var d = (double)density15;
        var alpha = group switch
        {
            MaterialGroup.Gasoline => 346.4228 / (d * d) + 0.4388 / d,
            MaterialGroup.JetFuel => 594.5418 / (d * d),
            _ => 186.9696 / (d * d) + 0.4862 / d
        };
        return (decimal)alpha;
    }
    public static decimal Factor(decimal alpha, decimal temperatureC)
    {
        var x = (double)alpha * (double)(temperatureC - 15m);
        return (decimal)Math.Exp(-x * (1 + 0.8 * x));
    }
}

/// <summary>Jedan dan za traženje uzroka: razlika i veličine sa kojima može da raste.</summary>
public record LossDay(decimal Difference, IReadOnlyDictionary<string, decimal> Drivers);
/// <param name="Driver">Oznaka veličine koju razlika prati.</param>
/// <param name="Slope">Litara razlike po jedinici te veličine.</param>
/// <param name="Explained">Koliki deo razlike ta veličina objašnjava, od 0 do 1.</param>
public record LossPattern(string Driver, decimal Slope, decimal Explained);
public static class LossAnalysis
{
    public const int MinDays = 7;
    /// <summary>
    /// Traži veličinu sa kojom razlika raste srazmerno (promet merila, prijem, prost protok vremena) i vraća ih po jačini veze.
    /// Zbir kvadrata se meri od nule: stalan gubitak je obrazac, a ne prosek koji se oduzima.
    /// </summary>
    public static List<LossPattern> Patterns(IReadOnlyList<LossDay> days, decimal minExplained = 0.5m)
    {
        if (days.Count < MinDays) return new();
        var total = days.Sum(d => d.Difference * d.Difference);
        if (total == 0) return new();
        return days.SelectMany(d => d.Drivers.Keys).Distinct().Select(key =>
        {
            decimal xy = 0, xx = 0; var used = 0;
            foreach (var d in days) { var x = d.Drivers.GetValueOrDefault(key); if (x != 0) used++; xy += x * d.Difference; xx += x * x; }
            if (xx == 0 || used < MinDays) return null;
            return new LossPattern(key, xy / xx, Math.Round(xy * xy / xx / total, 3));
        }).Where(p => p is not null && p.Explained >= minExplained).Select(p => p!).OrderByDescending(p => p.Explained).ToList();
    }
    /// <summary>Koliko poslednjih dana zaredom razlika ide na istu stranu (plus ili minus dana).</summary>
    public static int Streak(IEnumerable<decimal> differences)
    {
        var n = 0;
        foreach (var d in differences.Reverse())
        {
            if (d == 0 || n != 0 && Math.Sign(d) != Math.Sign(n)) break;
            n += Math.Sign(d);
        }
        return n;
    }
}
