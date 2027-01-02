namespace Tms.Domain.Rules;

/// <summary>Jedan sastojak u računu: koliko ga je, gustina i vrednost osobine (prazno kada nije izmerena).</summary>
public readonly record struct BlendPart(decimal VolumeL, decimal Density15, decimal? Value);

/// <summary>
/// Račun osobina mešavine. Po zapremini ili masi se računa samo ono što se tako i meša; ostalo ide kroz indeks koji unosi korisnik
/// ili ostaje približno. Zapremine na 15 °C se sabiraju; skupljanje pri mešanju se zanemaruje.
/// </summary>
public static class BlendMath
{
    private static readonly string[] MassWords = { "sumpor", "sulphur", "sulfur" };
    private static readonly string[] VolumeWords = { "gustina", "density", "sadržaj fame", "fame content", "sadržaj etanola", "ethanol content", "sadržaj benzena", "benzene content" };

    /// <summary>Pravilo kada ga korisnik nije upisao: samo za osobine čije je ponašanje poznato, sve ostalo je približno.</summary>
    public static BlendRuleKind Suggest(string property)
    {
        var p = property.ToLowerInvariant();
        return MassWords.Any(p.Contains) ? BlendRuleKind.Mass : VolumeWords.Any(p.Contains) ? BlendRuleKind.Volume : BlendRuleKind.Approximate;
    }
    public static bool IsDensity(string property) { var p = property.ToLowerInvariant(); return p.Contains("gustina") || p.Contains("density"); }

    /// <summary>Tabela je ispravna ako su vrednosti različite, a indeks stalno raste ili stalno opada; inače povratak na vrednost nije jednoznačan.</summary>
    public static bool Monotone(IEnumerable<BlendIndexPoint> points)
    {
        var p = points.OrderBy(x => x.Value).ToList(); if (p.Count < 2) return false;
        var steps = p.Zip(p.Skip(1), (a, b) => (Value: b.Value - a.Value, Index: b.Index - a.Index)).ToList();
        return steps.All(s => s.Value > 0) && (steps.All(s => s.Index > 0) || steps.All(s => s.Index < 0));
    }
    /// <summary>Indeks raste sa vrednošću; inače se pri poređenju sa granicom smer obrće.</summary>
    public static bool Rising(IEnumerable<BlendIndexPoint> points) { var p = points.OrderBy(x => x.Value).ToList(); return p[^1].Index > p[0].Index; }

    private static decimal? Interpolate(IEnumerable<(decimal X, decimal Y)> points, decimal x)
    {
        var p = points.OrderBy(a => a.X).ToList();
        for (var i = 1; i < p.Count; i++)
            if (x >= p[i - 1].X && x <= p[i].X) return p[i - 1].Y + (p[i].Y - p[i - 1].Y) * (x - p[i - 1].X) / (p[i].X - p[i - 1].X);
        return null;      // van tabele se ne nagađa
    }
    public static decimal? ToIndex(IEnumerable<BlendIndexPoint> points, decimal value) => Interpolate(points.Select(p => (p.Value, p.Index)), value);
    public static decimal? FromIndex(IEnumerable<BlendIndexPoint> points, decimal index) => Interpolate(points.Select(p => (p.Index, p.Value)), index);

    /// <summary>Težina sastojka u proseku: masa za osobine po masi, inače zapremina.</summary>
    public static decimal Weight(BlendRuleKind kind, decimal density) => kind == BlendRuleKind.Mass ? density / 1000m : 1m;

    /// <summary>Vrednost osobine u mešavini; prazno ako bilo kom sastojku vrednost nedostaje ili izlazi iz tabele indeksa.</summary>
    public static decimal? Mix(BlendRuleKind kind, IReadOnlyCollection<BlendIndexPoint> points, IReadOnlyCollection<BlendPart> parts)
    {
        decimal sum = 0, weight = 0;
        foreach (var p in parts.Where(p => p.VolumeL > 0))
        {
            var v = p.Value is { } value ? kind == BlendRuleKind.Index ? ToIndex(points, value) : value : null;
            if (v is null) return null;
            var w = p.VolumeL * Weight(kind, p.Density15); sum += v.Value * w; weight += w;
        }
        if (weight <= 0) return null;
        return kind == BlendRuleKind.Index ? FromIndex(points, sum / weight) : sum / weight;
    }

    /// <summary>Udeo prvog od dva sastojka u %, procenjen iz gustine mešavine; prazno kada su gustine preblizu da bi se razlikovale.</summary>
    public static decimal? ShareFromDensity(decimal mixed, decimal first, decimal second)
        => Math.Abs(first - second) < 5m || mixed <= 0 ? null : Math.Round((mixed - second) / (first - second) * 100m, 1);
}
