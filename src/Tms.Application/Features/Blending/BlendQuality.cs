using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum EstimateState { Ok, Below, Above, Unknown, NoLimit }
/// <summary>Izračunata osobina mešavine. Nikada nije rezultat laboratorije; <paramref name="Approximate"/> znači da ne sme ni da se poredi sa granicom.</summary>
public record PropertyEstimate(string Property, string? Unit, decimal? Value, BlendRuleKind Kind, bool HasRule, bool Approximate, decimal? Min, decimal? Max, EstimateState State, string Note, decimal? LabValue = null);
/// <summary>Osobine robe u rezervoaru po poslednjem ispitivanju. <paramref name="Stale"/>: posle uzorka je stigla nova roba.</summary>
public record TankValues(int TankId, string Tank, string? TestNumber, QualityVerdict? Verdict, bool Stale, decimal Density15, Dictionary<string, decimal> Values);
public record EstimateSource(string Name, decimal VolumeL, TankValues Data);

/// <summary>Račun kvaliteta mešavine i pravila po kojima se računa.</summary>
public class BlendQualityService
{
    private readonly BlendKit _kit;
    public BlendQualityService(BlendKit kit) => _kit = kit;

    public List<BlendPropertyRule> Rules() => _kit.Store.Set<BlendPropertyRule>().OrderBy(r => r.Property).ToList();
    /// <summary>Provera bez čuvanja; vraća naziv pravila. Koristi je i predlog koji čeka odobrenje, da neispravna izmena ne bi čekala.</summary>
    public string Check(BlendPropertyRule r)
    {
        Guard.Required(r.Property, "Svojstvo"); r.Property = r.Property.Trim();
        if (Rules().Any(x => x.Id != r.Id && Same(x.Property, r.Property))) throw TmsException.Conflict("Za to svojstvo pravilo već postoji.");
        if (r.Kind != BlendRuleKind.Index) r.Points = new();
        else if (!BlendMath.Monotone(r.Points)) throw new TmsException("Tabela indeksa mora imati bar dva reda, sa različitim vrednostima i indeksom koji stalno raste ili stalno opada.");
        else Guard.Required(r.Source, "Odakle je tabela");
        r.Points = r.Points.OrderBy(p => p.Value).ToList();
        return r.Property;
    }
    public BlendPropertyRule Save(BlendPropertyRule r) => _kit.Save(r, Check(r));

    public List<BlendFormula> Formulas() => _kit.Store.Set<BlendFormula>().OrderBy(r => r.Id).ToList();
    public string Check(BlendFormula f)
    {
        var material = _kit.Store.Get<Material>(f.MaterialId); foreach (var p in f.Parts) _kit.Store.Get<Material>(p.MaterialId);
        if (f.Parts.Count == 0) throw new TmsException("Navedite bar jednu robu koja sme da uđe u mešavinu.");
        if (f.Parts.GroupBy(p => p.MaterialId).Any(g => g.Count() > 1)) throw new TmsException("Ista roba je navedena više puta.");
        if (f.Parts.Any(p => p.MinPercent is < 0 or > 100 || p.MaxPercent is < 0 or > 100 || p.MinPercent > p.MaxPercent)) throw new TmsException("Udeo mora biti između 0 i 100 %, a najmanji ne sme biti veći od najvećeg.");
        if (Formulas().Any(x => x.Id != f.Id && x.MaterialId == f.MaterialId)) throw TmsException.Conflict("Za tu robu je već upisano šta sme da se meša.");
        return material.Name;
    }
    public BlendFormula Save(BlendFormula f) => _kit.Save(f, Check(f));

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public (BlendRuleKind Kind, List<BlendIndexPoint> Points, bool Entered) RuleFor(string property)
        => Rules().FirstOrDefault(r => Same(r.Property, property)) is { } r ? (r.Kind, r.Points, true) : (BlendMath.Suggest(property), new(), false);
    public List<QualityLimit> Limits(int materialId) => _kit.Store.Set<QualitySpec>().Where(s => s.MaterialId == materialId && s.Active).ToList().SelectMany(s => s.Limits).ToList();

    public TankValues Values(Tank tank)
    {
        var test = _kit.Store.Set<QualityTest>().Where(t => t.TankId == tank.Id && t.MaterialId == tank.MaterialId).ToList().Where(t => t.Results.Any(r => r.Value is not null)).OrderByDescending(t => t.SampledUtc).ThenByDescending(t => t.Id).FirstOrDefault();
        var values = (test?.Results ?? new()).Where(r => r.Value is not null).GroupBy(r => r.Property, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value!.Value, StringComparer.OrdinalIgnoreCase);
        var filled = _kit.Store.Set<Sublot>().Where(s => s.TankId == tank.Id && s.Kind != SublotKind.Gain && s.ReceivedQuantity > 0).Select(s => (DateTime?)s.CreatedUtc).Max();
        var density = values.Where(v => BlendMath.IsDensity(v.Key)).Select(v => (decimal?)v.Value).FirstOrDefault() ?? _kit.Store.Get<Material>(tank.MaterialId).Density15;
        return new(tank.Id, tank.Name, test?.Number, test?.Verdict, test is not null && filled > test.SampledUtc, density, values);
    }

    /// <summary>Osobine mešavine prema granicama za ciljnu robu.</summary>
    public List<PropertyEstimate> Estimate(int materialId, IReadOnlyCollection<EstimateSource> sources)
    {
        var parts = sources.Where(s => s.VolumeL > 0).ToList(); if (parts.Count == 0) return new();
        var limits = Limits(materialId);
        var names = limits.Select(l => l.Property).Concat(parts.SelectMany(p => p.Data.Values.Keys)).Distinct(StringComparer.OrdinalIgnoreCase);
        return names.Select(name =>
        {
            var limit = limits.FirstOrDefault(l => Same(l.Property, name)); var (kind, points, entered) = RuleFor(name); var approximate = kind == BlendRuleKind.Approximate;
            decimal? Of(EstimateSource s) => s.Data.Values.TryGetValue(name, out var v) ? v : null;
            var missing = parts.Where(p => Of(p) is null).Select(p => p.Name).Distinct().ToList();
            var value = missing.Count > 0 ? null : BlendMath.Mix(kind, points, parts.Select(p => new BlendPart(p.VolumeL, p.Data.Density15, Of(p))).ToList());
            var note = missing.Count > 0 ? $"Nema rezultata za: {string.Join(", ", missing)}." : value is null ? "Vrednost je van unete tabele indeksa." : kind switch
            {
                BlendRuleKind.Volume => "Račun po zapremini na 15 °C.", BlendRuleKind.Mass => "Račun po masi.", BlendRuleKind.Index => "Račun po indeksu koji je uneo terminal.",
                _ => "Približno: ova osobina se ne meša linearno, pa pravu vrednost daje samo laboratorija."
            };
            return new PropertyEstimate(name, limit?.Unit, value is null ? null : Math.Round(value.Value, 4), kind, entered, approximate, limit?.Min, limit?.Max, State(value, limit, approximate), note);
        }).ToList();
    }
    /// <summary>Približna vrednost se ne proglašava ni ispravnom ni neispravnom.</summary>
    private static EstimateState State(decimal? value, QualityLimit? limit, bool approximate)
        => limit is null || limit.Min is null && limit.Max is null ? EstimateState.NoLimit : value is null || approximate ? EstimateState.Unknown
            : limit.Min is { } min && value < min ? EstimateState.Below : limit.Max is { } max && value > max ? EstimateState.Above : EstimateState.Ok;
}
