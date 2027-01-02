namespace Tms.Domain.Rules;

/// <summary>Ocena vežbe: polazi se od 100, a greška i zatražena pomoć skidaju poene. Bez svih koraka vežba nije položena.</summary>
public static class TrainingScore
{
    public const int MistakePoints = 20, HintPoints = 5, PassPoints = 70;
    public static int Of(int steps, int done, int hints, int mistakes) => steps <= 0 ? 0 : Math.Max(0, 100 * done / steps - hints * HintPoints - mistakes * MistakePoints);
    public static bool Passed(int steps, int done, int score) => steps > 0 && done == steps && score >= PassPoints;
}

public enum UnitOf { None, Litre, Hectolitre, CubicMetre, Kilogram, Tonne, KgPerM3, KgPerLitre }

/// <summary>Jedinice iz tuđih tabela: prepoznaju se iz zaglavlja („Kapacitet (m³)“) ili uz sam broj („500 m3“) i svode na litre i kg/m³.</summary>
public static class ListUnits
{
    public static UnitOf Parse(string? text) => (text ?? "").Trim().Trim('(', ')', '[', ']', '.').Replace(" ", "").Replace('³', '3').ToLowerInvariant() switch
    {
        "l" or "l15" or "lit" or "litar" or "litara" or "litra" or "ltr" or "liter" or "liters" or "litre" or "litres" => UnitOf.Litre,
        "hl" => UnitOf.Hectolitre,
        "m3" or "m^3" or "cbm" or "kubika" => UnitOf.CubicMetre,
        "kg" => UnitOf.Kilogram,
        "t" or "to" or "mt" or "tona" or "tone" or "tonne" or "tonnes" => UnitOf.Tonne,
        "kg/m3" or "kg/m^3" => UnitOf.KgPerM3,
        "kg/l" or "g/cm3" or "g/ml" or "t/m3" => UnitOf.KgPerLitre,
        _ => UnitOf.None
    };

    /// <summary>Odvaja jedinicu sa kraja zaglavlja: „Kapacitet (m³)“, „Količina, L“ i „Capacity m3“.</summary>
    public static (string Name, UnitOf Unit) Header(string header)
    {
        var h = header.Trim(); var cut = h.LastIndexOfAny(new[] { '(', '[', ',', ' ' });
        if (cut <= 0) return (h, UnitOf.None);
        var unit = Parse(h[(cut + 1)..]);
        return unit == UnitOf.None ? (h, unit) : (h[..cut].Trim().TrimEnd(',', '(', '['), unit);
    }

    /// <summary>Odvaja jedinicu iza broja: „500 m3“ je 500 i m³.</summary>
    public static (string Number, UnitOf Unit) Cell(string text)
    {
        var s = text.Trim(); var end = s.Length;
        for (var i = 0; i < s.Length; i++) if (char.IsLetter(s[i])) { end = i; break; }
        return end == s.Length ? (s, UnitOf.None) : (s[..end].Trim(), Parse(s[end..]));
    }

    /// <summary>Litri, ili null kada je zadata masa a gustina nije poznata.</summary>
    public static decimal? Litres(decimal value, UnitOf unit, decimal density) => unit switch
    {
        UnitOf.Hectolitre => value * 100m, UnitOf.CubicMetre => value * 1000m,
        UnitOf.Kilogram => density > 0 ? Math.Round(value * 1000m / density, 0) : null,
        UnitOf.Tonne => density > 0 ? Math.Round(value * 1_000_000m / density, 0) : null,
        UnitOf.None or UnitOf.Litre => value, _ => null
    };

    /// <summary>Gustina u kg/m³. Broj manji od 2 bez jedinice je gustina u kg/L, kako piše u mnogim tabelama.</summary>
    public static decimal Density(decimal value, UnitOf unit) => unit == UnitOf.KgPerLitre || unit == UnitOf.None && value < 2 ? value * 1000m : value;
}

public enum CompareState { Match, Explained, Open }
public enum CompareCause { None, OtherDay, GrossInsteadOfNet, InvalidMeasurement, EnteredByHand, Reversed, NotLoaded, OnlyLegacy, OnlyTms, Unknown }

/// <summary>Jedan nalog i jedna roba, sa obe strane.</summary>
public record CompareInput(DateOnly? LegacyDay, decimal LegacyL, DateOnly? TmsDay, decimal TmsL15, decimal TmsGrossL, bool Invalid, bool Manual, bool Reversed, bool Exists);

/// <summary>
/// Poređenje starog sistema i TMS-a. Razlika se objašnjava samo onim što piše u podacima; kada objašnjenja nema, ostaje otvorena za čoveka.
/// Dozvoljenu razliku zadaje korisnik.
/// </summary>
public static class ParallelRun
{
    public static (CompareState State, CompareCause Cause) Explain(CompareInput x, decimal tolerancePercent)
    {
        if (x.LegacyDay is null) return (CompareState.Open, x.Manual ? CompareCause.EnteredByHand : CompareCause.OnlyTms);
        if (x.TmsDay is null) return x.Reversed ? (CompareState.Explained, CompareCause.Reversed) : (CompareState.Open, x.Exists ? CompareCause.NotLoaded : CompareCause.OnlyLegacy);
        bool Near(decimal a, decimal b) => Math.Abs(a - b) <= Math.Max(1m, Math.Abs(b) * tolerancePercent / 100m);
        if (Near(x.LegacyL, x.TmsL15)) return x.LegacyDay == x.TmsDay ? (CompareState.Match, CompareCause.None) : (CompareState.Explained, CompareCause.OtherDay);
        if (x.TmsGrossL > 0 && Near(x.LegacyL, x.TmsGrossL)) return (CompareState.Explained, CompareCause.GrossInsteadOfNet);
        if (x.Invalid) return (CompareState.Open, CompareCause.InvalidMeasurement);
        if (x.Manual) return (CompareState.Open, CompareCause.EnteredByHand);
        return (CompareState.Open, CompareCause.Unknown);
    }
}
