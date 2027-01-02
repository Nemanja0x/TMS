using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record RecipeRow(int ProductId, string Product, string Recipe, List<string> Arms, List<BlendFinding> Findings);
/// <param name="Planned">Za osnovne komponente udeo u %, za aditive ml po m³.</param>
/// <param name="Deviation">Za osnovne komponente procentni poeni, za aditive % zadate količine.</param>
public record LineShare(int MaterialId, string Material, bool IsAdditive, decimal Planned, decimal? Actual, decimal? Deviation, bool? Outside);
public record LineRow(int TransactionId, string Reference, string Shipment, string Product, string? Arm, DateTime EndedUtc, decimal NetVolumeL15, List<LineShare> Shares, bool Measured, bool? Outside, string Note, LineReading? Reading);
public record LineReadingInput(List<LinePart> Parts, string? Note, int Version = 0);

/// <summary>Mešanje na liniji: da li su recepture izvodljive i koliko je stvarni odnos odstupio. Ništa se ne preknjižava.</summary>
public class LineBlendService
{
    private readonly BlendKit _kit;
    public LineBlendService(BlendKit kit) => _kit = kit;

    public List<RecipeRow> Recipes()
    {
        var arms = _kit.Store.Set<Arm>().ToList();
        return _kit.Store.Set<Product>().OrderBy(p => p.Name).ToList().Select(p =>
        {
            var f = new List<BlendFinding>(); var own = arms.Where(a => a.ProductId == p.Id).ToList(); var basis = p.Components.Where(c => !c.IsAdditive).ToList();
            if (basis.Count == 0) f.Add(new(FindingLevel.Stop, "Receptura nema osnovnu komponentu."));
            else if (basis.Sum(c => c.Percent) != 100m) f.Add(new(FindingLevel.Stop, $"Zbir udela osnovnih komponenti je {basis.Sum(c => c.Percent):0.###} %, a mora biti 100 %."));
            if (p.Components.Any(c => c.IsAdditive && c.DosageMlPerM3 <= 0)) f.Add(new(FindingLevel.Stop, "Aditiv u recepturi nema upisanu dozu."));
            if (own.Count == 0) f.Add(new(FindingLevel.Warning, "Nijedna ruka ne toči ovaj proizvod."));
            foreach (var arm in own.Where(a => a.Active))
                foreach (var c in p.Components)
                {
                    var material = _kit.Dir.Name<Material>(c.MaterialId); var tank = arm.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId) is { } a ? _kit.Store.Find<Tank>(a.TankId) : null;
                    if (tank is null) f.Add(new(FindingLevel.Stop, $"Ruka {arm.Name} nema rezervoar za {material}."));
                    else if (tank.MaterialId != c.MaterialId) f.Add(new(FindingLevel.Stop, $"Ruka {arm.Name}: u rezervoaru {tank.Name} nije {material}."));
                    else if (!tank.InService) f.Add(new(FindingLevel.Warning, $"Ruka {arm.Name}: rezervoar {tank.Name} nije u radu."));
                }
            // Gustina proizvoda koja ne odgovara recepturi pokvari i svaku kasniju procenu odnosa.
            if (basis.Count > 1 && basis.Sum(c => c.Percent) == 100m && basis.All(c => _kit.Store.Find<Material>(c.MaterialId) is { Density15: > 0 }) && p.Density15 > 0)
            {
                var d = basis.Sum(c => _kit.Store.Get<Material>(c.MaterialId).Density15 * c.Percent / 100m);
                if (Math.Abs(d - p.Density15) > 5) f.Add(new(FindingLevel.Warning, $"Gustina proizvoda je {p.Density15:0.#}, a iz recepture izlazi {d:0.#} kg/m3."));
            }
            return new RecipeRow(p.Id, p.Name, string.Join(" + ", p.Components.Select(c => c.IsAdditive ? $"{_kit.Dir.Name<Material>(c.MaterialId)} {c.DosageMlPerM3:0.#} ml/m3" : $"{_kit.Dir.Name<Material>(c.MaterialId)} {c.Percent:0.##} %")), own.Select(a => a.Name).ToList(), f);
        }).ToList();
    }

    public List<LineRow> Loadings(DateTime fromUtc, DateTime toUtc)
    {
        var products = _kit.Store.Set<Product>().ToList().Where(p => p.Components.Count > 1).ToDictionary(p => p.Id);
        return _kit.Store.Set<Transaction>().Where(t => t.Direction == TransactionDirection.Dispatch && !t.Reversed && t.EndedUtc >= fromUtc && t.EndedUtc < toUtc).OrderByDescending(t => t.EndedUtc).Take(1000).ToList()
            .Where(t => t.ProductId is { } p && products.ContainsKey(p) && t.NetVolumeL15 > 0).Take(300).Select(t => Row(t, products[t.ProductId!.Value])).ToList();
    }
    private LineRow Row(Transaction t, Product p)
    {
        var settings = _kit.Settings(); var reading = _kit.Store.Set<LineReading>().FirstOrDefault(r => r.TransactionId == t.Id); var basis = p.Components.Where(c => !c.IsAdditive).ToList(); string note; Dictionary<int, decimal>? actual = null;
        if (reading is not null)
        {
            var sum = reading.Parts.Where(x => basis.Any(c => c.MaterialId == x.MaterialId)).Sum(x => x.MeasuredL);
            actual = reading.Parts.ToDictionary(x => x.MaterialId, x => basis.Any(c => c.MaterialId == x.MaterialId) ? sum > 0 ? x.MeasuredL / sum * 100m : 0 : sum > 0 ? x.MeasuredL * 1_000_000m / sum : 0); note = "Upisano sa računara protoka.";
        }
        else if (basis.Count == 2 && t.MassKg > 0 && _kit.Store.Find<Material>(basis[0].MaterialId) is { Density15: > 0 } a && _kit.Store.Find<Material>(basis[1].MaterialId) is { Density15: > 0 } b && BlendMath.ShareFromDensity(t.MassKg / t.NetVolumeL15 * 1000m, a.Density15, b.Density15) is { } share and >= 0 and <= 100)
        { actual = new() { [a.Id] = share, [b.Id] = 100 - share }; note = "Procena iz gustine i mase; gustine komponenti su iz matičnih podataka."; }
        else note = "Merni listić nosi samo zbir; količine po sastojku upišite sa računara protoka.";
        var shares = p.Components.Select(c =>
        {
            var planned = c.IsAdditive ? c.DosageMlPerM3 : c.Percent; decimal? real = actual is not null && actual.TryGetValue(c.MaterialId, out var v) ? Math.Round(v, 2) : null;
            decimal? deviation = real is null ? null : c.IsAdditive ? planned > 0 ? Math.Round((real.Value - planned) / planned * 100m, 1) : null : Math.Round(real.Value - planned, 2); var tolerance = c.IsAdditive ? settings.AdditiveTolerancePercent : settings.LineShareTolerance;
            return new LineShare(c.MaterialId, _kit.Dir.Name<Material>(c.MaterialId), c.IsAdditive, planned, real, deviation, deviation is null || tolerance is null ? null : Math.Abs(deviation.Value) > tolerance);
        }).ToList();
        // Procena iz gustine nije merenje, pa se po njoj točenje ne proglašava neispravnim.
        var outside = reading is null || shares.All(s => s.Outside is null) ? (bool?)null : shares.Any(s => s.Outside == true);
        return new(t.Id, t.Reference, _kit.Dir.Name<Shipment>(t.ShipmentId), p.Name, t.ArmId is { } arm ? _kit.Dir.Name<Arm>(arm) : null, t.EndedUtc, t.NetVolumeL15, shares, reading is not null, outside, note, reading);
    }

    public LineRow Record(int transactionId, LineReadingInput r)
    {
        var t = _kit.Need<Transaction>(transactionId, "Transakcija"); var p = _kit.Store.Find<Product>(t.ProductId) ?? throw new TmsException("Točenje nema proizvod sa recepturom.");
        if (r.Parts is null || r.Parts.GroupBy(x => x.MaterialId).Any(g => g.Count() > 1) || !p.Components.Select(c => c.MaterialId).ToHashSet().SetEquals(r.Parts.Select(x => x.MaterialId))) throw new TmsException("Upišite količinu za svaku komponentu recepture, i samo za njih.");
        if (r.Parts.Any(x => x.MeasuredL < 0) || p.Components.Where(c => !c.IsAdditive).Sum(c => r.Parts.First(x => x.MaterialId == c.MaterialId).MeasuredL) <= 0) throw new TmsException("Količine po sastojku nisu ispravne.");
        var old = _kit.Store.Set<LineReading>().FirstOrDefault(x => x.TransactionId == t.Id);
        _kit.Save(new LineReading { Id = old?.Id ?? 0, Version = r.Version, TransactionId = t.Id, Parts = r.Parts, Note = r.Note?.Trim(), AtUtc = _kit.Journal.Now, EnteredBy = _kit.Journal.Operator }, $"očitavanje po sastojku, {t.Reference}");
        return Row(t, p);
    }
}
