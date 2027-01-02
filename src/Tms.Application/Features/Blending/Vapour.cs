using Tms.Domain;

namespace Tms.Application;

public record VapourRow(int MaterialId, string Material, decimal LoadedL, decimal ReceivedL, decimal EmittedKg, decimal RecoveredKg, decimal StandingKg, decimal RemainingKg, string Source);
public record VapourUnitRow(string Unit, decimal RunningHours, decimal FaultHours, decimal UnknownHours, decimal RecoveredL);
public record VapourReport(DateOnly From, DateOnly To, List<VapourRow> Rows, List<VapourUnitRow> Units, List<string> Missing, List<string> Notes);

/// <summary>Procena isparenja po koeficijentima koje unosi terminal i zapis rada jedinice za vraćanje para. Nije zvaničan obračun.</summary>
public class VapourService
{
    private readonly BlendKit _kit; private readonly OwnershipService _ownership; private readonly TerminalService _terminal;
    public VapourService(BlendKit kit, OwnershipService ownership, TerminalService terminal) { _kit = kit; _ownership = ownership; _terminal = terminal; }

    public List<VapourFactor> Factors() => _kit.Store.Set<VapourFactor>().OrderBy(f => f.MaterialId).ToList();
    public VapourFactor Save(VapourFactor f)
    {
        var material = _kit.Store.Get<Material>(f.MaterialId); Guard.Required(f.Source, "Odakle su koeficijenti"); f.Source = f.Source.Trim();
        if (f.LoadingGPerM3 < 0 || f.ReceiptGPerM3 < 0 || f.StandingGPerDay < 0) throw new TmsException("Koeficijent ne može biti negativan.");
        if (f.RecoveryPercent is < 0 or > 100) throw new TmsException("Vraćeni deo mora biti između 0 i 100 %.");
        if (Factors().Any(x => x.Id != f.Id && x.MaterialId == f.MaterialId)) throw TmsException.Conflict("Koeficijenti za tu robu su već upisani.");
        return _kit.Save(f, material.Name);
    }
    public List<VapourRun> Runs() => _kit.Store.Set<VapourRun>().OrderByDescending(r => r.FromUtc).Take(200).ToList();
    public VapourRun Save(VapourRun r)
    {
        Guard.Required(r.Unit, "Jedinica"); r.Unit = r.Unit.Trim(); if (r.ToUtc <= r.FromUtc) throw new TmsException("Kraj mora biti posle početka.");
        if (r.FromUtc > _kit.Journal.Now.AddMinutes(5) || r.ToUtc > _kit.Journal.Now.AddMinutes(5)) throw new TmsException("Vreme ne može biti u budućnosti."); if (r.RecoveredL is < 0) throw new TmsException("Vraćena količina ne može biti negativna.");
        var others = _kit.Store.Set<VapourRun>().Where(x => x.Unit == r.Unit && x.Id != r.Id).ToList();
        // Nov zapis bez kraja zatvara prethodni: jedinica je u jednom trenutku u jednom stanju.
        if (r.Id == 0 && others.FirstOrDefault(x => x.ToUtc is null && x.FromUtc < r.FromUtc) is { } open) open.ToUtc = r.FromUtc;
        if (others.Any(x => x.FromUtc < (r.ToUtc ?? DateTime.MaxValue) && (x.ToUtc ?? DateTime.MaxValue) > r.FromUtc)) throw TmsException.Conflict("Za tu jedinicu već postoji zapis u istom vremenu.");
        r.Operator = _kit.Journal.Operator; return _kit.Save(r, $"{r.Unit}");
    }

    public VapourReport Report(DateOnly from, DateOnly to)
    {
        if (to < from) throw new TmsException("Kraj mora biti posle početka."); DateTime a = _terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)); if (b > _kit.Journal.Now) b = _kit.Journal.Now; if (b < a) b = a;
        var runs = _kit.Store.Set<VapourRun>().Where(r => r.FromUtc < b && (r.ToUtc == null || r.ToUtc > a)).ToList(); var moves = _ownership.Movements(a, b).Where(m => m.Kind is StockMovementKind.Dispatch or StockMovementKind.Receipt or StockMovementKind.Return).ToList(); var factors = Factors().ToDictionary(f => f.MaterialId);
        bool Running(DateTime at) => runs.Any(r => r.State == VapourUnitState.Running && r.FromUtc <= at && (r.ToUtc is null || r.ToUtc > at));
        var tanks = _kit.Store.Set<Tank>().ToList().Where(t => _kit.Booked(t.Id) > 0).ToList(); var days = (decimal)(b - a).TotalDays;
        var rows = factors.Values.Select(f =>
        {
            decimal loaded = 0, received = 0, emitted = 0, recovered = 0;
            foreach (var m in moves.Where(m => m.MaterialId == f.MaterialId))
            {
                var q = Math.Abs(m.Quantity); var dispatch = m.Kind == StockMovementKind.Dispatch; if (dispatch) loaded += q; else received += q;
                var kg = q / 1000m * (dispatch ? f.LoadingGPerM3 : f.ReceiptGPerM3) / 1000m; emitted += kg; if (Running(m.AtUtc)) recovered += kg * f.RecoveryPercent / 100m;
            }
            var standing = tanks.Count(t => t.MaterialId == f.MaterialId) * days * f.StandingGPerDay / 1000m;
            return new VapourRow(f.MaterialId, _kit.Dir.Name<Material>(f.MaterialId), loaded, received, Math.Round(emitted, 2), Math.Round(recovered, 2), Math.Round(standing, 2), Math.Round(emitted - recovered + standing, 2), f.Source);
        }).ToList();
        decimal Hours(IEnumerable<VapourRun> list) => Math.Round((decimal)list.Sum(r => ((r.ToUtc ?? b) < b ? r.ToUtc!.Value : b).Subtract(r.FromUtc > a ? r.FromUtc : a).TotalHours), 1);
        var units = runs.GroupBy(r => r.Unit).OrderBy(g => g.Key).Select(g => new VapourUnitRow(g.Key, Hours(g.Where(r => r.State == VapourUnitState.Running)), Hours(g.Where(r => r.State == VapourUnitState.Fault)), Math.Max(0, Math.Round((decimal)(b - a).TotalHours, 1) - Hours(g)), g.Sum(r => r.RecoveredL ?? 0))).ToList();
        return new(from, to, rows, units, moves.Select(m => m.MaterialId).Distinct().Where(m => !factors.ContainsKey(m)).Select(m => _kit.Dir.Name<Material>(m)).ToList(),
            new() { "Ovo je procena za internu upotrebu, a ne zvaničan obračun emisija.", "Koeficijente je uneo terminal. Interno prepumpavanje i mešanje nisu u računu.", "Vraćanje para se računa samo za pretakanja u vreme kada je upisano da jedinica radi.", "Stajanje se računa po sadašnjem broju rezervoara sa robom." });
    }
}
