namespace Tms.Domain.Rules;

public record CargoLot(int OrderId, int ProductId, decimal QuantityL15);
public record CargoProduct(int Id, string Name, decimal Density15, MaterialGroup? Group);
public record CargoUnit(int Id, string Name, decimal TareKg, decimal GrossKg, TankerLoadLimit? Limit);
/// <param name="PreviousProductId">Poslednja roba u komori, ako je poznata.</param>
public record CargoCompartment(int Number, int UnitId, decimal CapacityL, decimal MinQuantityL, int? PreviousProductId = null, bool Cleaned = false);
public record CargoProblem(IReadOnlyList<CargoLot> Lots, IReadOnlyList<CargoProduct> Products, IReadOnlyList<CargoUnit> Units, IReadOnlyList<CargoCompartment> Compartments, IReadOnlyList<CargoMixBan> Bans);

public record CompartmentFill(int CompartmentNo, int OrderId, int ProductId, decimal QuantityL15);
/// <summary>Blocks: raspored ne sme da se prihvati. NotChecked: nema podataka za proveru. Note: nešto što treba znati.</summary>
public enum CargoFindingKind { Blocks, NotChecked, Note }
public record CargoFinding(CargoFindingKind Kind, string Text);
public record AxleLoad(string Unit, decimal FrontKg, decimal RearKg, decimal? FrontMaxKg, decimal? RearMaxKg);
public record CargoPlan(List<CompartmentFill> Fills, List<CargoFinding> Findings, List<AxleLoad> Axles, decimal? CargoKg)
{
    public bool Acceptable => Fills.Count > 0 && Findings.All(f => f.Kind != CargoFindingKind.Blocks);
}

/// <summary>
/// Raspored robe po komorama. Proverava se samo ono za šta postoje podaci, a za ostalo piše da nije provereno.
/// Ista pravila ocenjuju predlog i raspored koji je čovek sam uneo.
/// </summary>
public static class CompartmentPlanner
{
    private const int MaxLeaves = 3000, MaxSteps = 20_000, MaxChoices = 40, MaxCompartments = 12;

    /// <summary>Koliko litara na temperaturi utovara zauzima jedan L15; 1 kada temperatura nije uneta.</summary>
    private static decimal Swell(CargoProduct p, TankerLoadLimit? limit)
    {
        if (limit?.LoadTemperatureC is not { } temperature || p.Group is not { } group || p.Density15 <= 0) return 1m;
        var factor = Expansion.Factor(Expansion.Alpha(group, p.Density15), temperature); return factor > 0 ? 1m / factor : 1m;
    }
    private static bool Banned(CargoProblem x, CargoCompartment c, int product) => c.PreviousProductId is { } before && Ban(x, before, product) is { } ban && !(c.Cleaned && ban.AllowedAfterCleaning);
    private static CargoMixBan? Ban(CargoProblem x, int before, int next) => x.Bans.FirstOrDefault(b => b.Kind == CargoBanKind.AfterInCompartment && b.FirstProductId == before && b.SecondProductId == next);

    public static CargoPlan Evaluate(CargoProblem x, IReadOnlyList<CompartmentFill> fills)
    {
        var findings = new List<CargoFinding>(); var axles = new List<AxleLoad>();
        void Block(string text) => findings.Add(new(CargoFindingKind.Blocks, text));
        void Unchecked(string text) => findings.Add(new(CargoFindingKind.NotChecked, text));
        string Name(int id) => x.Products.FirstOrDefault(p => p.Id == id)?.Name ?? $"#{id}";
        var used = fills.Where(f => f.QuantityL15 != 0).ToList();
        foreach (var lot in x.Lots)
        {
            var placed = used.Where(f => f.OrderId == lot.OrderId && f.ProductId == lot.ProductId).Sum(f => f.QuantityL15);
            if (placed != lot.QuantityL15) Block($"{Name(lot.ProductId)}: raspoređeno je {placed:0} od {lot.QuantityL15:0} L15.");
        }
        if (used.Any(f => f.QuantityL15 < 0 || x.Lots.All(l => l.OrderId != f.OrderId || l.ProductId != f.ProductId))) Block("Raspored sadrži stavku koja nije na nalogu.");
        foreach (var group in used.GroupBy(f => f.CompartmentNo).OrderBy(g => g.Key))
        {
            if (x.Compartments.FirstOrDefault(c => c.Number == group.Key) is not { } c) { Block($"Komora {group.Key} ne postoji na vozilu."); continue; }
            var products = group.Select(f => f.ProductId).Distinct().ToList();
            if (products.Count > 1) { Block($"Komora {c.Number}: dve vrste robe ne mogu u istu komoru."); continue; }
            var limit = x.Units.First(u => u.Id == c.UnitId).Limit; var quantity = group.Sum(f => f.QuantityL15);
            var volume = x.Products.FirstOrDefault(p => p.Id == products[0]) is { } product ? quantity * Swell(product, limit) : quantity; var percent = c.CapacityL > 0 ? volume / c.CapacityL * 100m : 0;
            if (volume > c.CapacityL) Block($"Komora {c.Number}: {volume:0} L je više od kapaciteta {c.CapacityL:0} L.");
            else if (limit?.MaxFillPercent is { } max && percent > max) Block($"Komora {c.Number}: punjenje {percent:0.0} % je iznad dozvoljenih {max:0.0} %.");
            if (c.MinQuantityL > 0 && quantity < c.MinQuantityL) Block($"Komora {c.Number}: {quantity:0} L je manje od najmanje količine {c.MinQuantityL:0} L.");
            if (limit is { NoFillFromPercent: { } from, NoFillToPercent: { } to } && percent > from && percent < to) Block($"Komora {c.Number}: punjenje {percent:0.0} % je u zabranjenom opsegu od {from:0.#} do {to:0.#} %.");
            if (Banned(x, c, products[0])) Block($"Komora {c.Number}: {Name(products[0])} ne sme posle robe {Name(c.PreviousProductId!.Value)}.");
            if (c.PreviousProductId is null && x.Bans.Any(b => b.Kind == CargoBanKind.AfterInCompartment && b.SecondProductId == products[0])) Unchecked($"Komora {c.Number}: nije poznato šta je prethodno prevoženo.");
        }
        var all = used.Select(f => f.ProductId).ToHashSet();
        foreach (var b in x.Bans.Where(b => b.Kind == CargoBanKind.SameVehicle && b.FirstProductId != b.SecondProductId && all.Contains(b.FirstProductId) && all.Contains(b.SecondProductId)))
            Block($"{Name(b.FirstProductId)} i {Name(b.SecondProductId)} ne smeju zajedno na isto vozilo.");
        if (x.Bans.Count == 0) Unchecked("Zabrane mešanja robe nisu unete, pa mešanje nije provereno.");

        var carrying = x.Units.Where(u => x.Compartments.Any(c => c.UnitId == u.Id)).ToList();
        foreach (var u in carrying.Where(u => u.Limit?.MaxFillPercent is null)) Unchecked($"{u.Name}: dozvoljeno punjenje nije uneto, pa je gledan samo kapacitet komora.");
        foreach (var u in carrying.Where(u => u.Limit is { MaxFillPercent: not null, LoadTemperatureC: null })) Unchecked($"{u.Name}: temperatura robe nije uneta, pa je punjenje računato na 15 °C.");
        // Masa i osovine: samo kada je poznata gustina svake robe.
        decimal? cargo = null;
        if (used.Any(f => x.Products.FirstOrDefault(p => p.Id == f.ProductId) is not { Density15: > 0 })) Unchecked("Gustina robe nije uneta, pa masa nije proverena.");
        else
        {
            decimal Mass(CompartmentFill f) => f.QuantityL15 * x.Products.First(p => p.Id == f.ProductId).Density15 / 1000m;
            cargo = used.Sum(Mass);
            foreach (var u in carrying)
            {
                var mine = used.Where(f => x.Compartments.FirstOrDefault(c => c.Number == f.CompartmentNo)?.UnitId == u.Id).ToList(); var load = mine.Sum(Mass);
                if (u.TareKg <= 0 || u.GrossKg <= 0) Unchecked($"{u.Name}: masa praznog vozila ili najveća masa nije uneta, pa masa nije proverena.");
                else if (u.TareKg + load > u.GrossKg) Block($"{u.Name}: ukupno {u.TareKg + load:0} kg, a najveća masa je {u.GrossKg:0} kg.");
                if (u.Limit is { FrontPositionM: { } front, RearPositionM: { } rear, FrontEmptyKg: { } frontEmpty, RearEmptyKg: { } rearEmpty } && front != rear && (u.Limit.FrontMaxKg ?? u.Limit.RearMaxKg) is not null
                    && mine.All(f => u.Limit.Positions.Any(p => p.CompartmentNo == f.CompartmentNo)))
                {
                    // Vozilo na dva oslonca: svaka komora opterećuje zadnji oslonac srazmerno svojoj udaljenosti od prednjeg.
                    var onRear = mine.Sum(f => Mass(f) * (u.Limit.Positions.First(p => p.CompartmentNo == f.CompartmentNo).CenterM - front) / (rear - front));
                    var a = new AxleLoad(u.Name, Math.Round(frontEmpty + load - onRear), Math.Round(rearEmpty + onRear), u.Limit.FrontMaxKg, u.Limit.RearMaxKg); axles.Add(a);
                    if (a.FrontMaxKg is { } f1 && a.FrontKg > f1) Block($"{u.Name}: prednji oslonac nosi {a.FrontKg:0} kg, a dozvoljeno je {f1:0} kg.");
                    if (a.RearMaxKg is { } r1 && a.RearKg > r1) Block($"{u.Name}: zadnji oslonac nosi {a.RearKg:0} kg, a dozvoljeno je {r1:0} kg.");
                }
                else Unchecked($"{u.Name}: osovinsko opterećenje nije provereno, jer podaci nisu uneti.");
            }
        }
        return new(used.OrderBy(f => f.CompartmentNo).ToList(), findings, axles, cargo);
    }

    /// <summary>Predlog: najmanje blokada, pa najmanje komora, pa što manje pomeranja u odnosu na sadašnji raspored.</summary>
    public static CargoPlan Propose(CargoProblem x, IReadOnlyList<CompartmentFill> current)
    {
        var compartments = x.Compartments.Where(c => c.CapacityL > 0).OrderByDescending(c => c.CapacityL).Take(MaxCompartments).OrderBy(c => c.Number).ToList();
        var goods = x.Lots.GroupBy(l => l.ProductId).Select(g => (Product: x.Products.First(p => p.Id == g.Key), Lots: g.OrderByDescending(l => l.QuantityL15).ToList(), Volume: g.Sum(l => l.QuantityL15))).OrderByDescending(g => g.Volume).ToList();
        CargoPlan? best = null; var bestScore = decimal.MaxValue; int leaves = 0, steps = 0;
        decimal Room(CargoCompartment c, CargoProduct p)
        {
            var limit = x.Units.First(u => u.Id == c.UnitId).Limit;
            return Math.Floor(c.CapacityL * Math.Min(100m, limit?.MaxFillPercent ?? 100m) / 100m / Swell(p, limit));
        }

        void Step(int index, int taken, List<CompartmentFill> so)
        {
            if (++steps > MaxSteps || leaves > MaxLeaves) return;
            if (index == goods.Count)
            {
                leaves++; var plan = Evaluate(x, so);
                var score = plan.Findings.Count(f => f.Kind == CargoFindingKind.Blocks) * 1000m + so.Select(f => f.CompartmentNo).Distinct().Count() * 10m + so.Count
                    + so.Count(f => !current.Any(c => c.CompartmentNo == f.CompartmentNo && c.ProductId == f.ProductId)) * 0.5m;
                if (score < bestScore) { best = plan; bestScore = score; }
                return;
            }
            var (product, lots, volume) = goods[index]; var room = compartments.Select(c => Room(c, product)).ToArray(); var choices = new List<(int Mask, int Count, decimal Slack)>();
            for (var mask = 1; mask < 1 << compartments.Count; mask++)
            {
                if ((mask & taken) != 0) continue;
                decimal sum = 0; var count = 0; var allowed = true;
                for (var i = 0; i < compartments.Count && allowed; i++) if ((mask >> i & 1) == 1) { sum += room[i]; count++; allowed = room[i] > 0 && !Banned(x, compartments[i], product.Id); }
                if (allowed && sum >= volume && count <= volume) choices.Add((mask, count, sum - volume));
            }
            foreach (var choice in choices.OrderBy(c => c.Count).ThenBy(c => c.Slack).Take(MaxChoices))
            {
                var chosen = Enumerable.Range(0, compartments.Count).Where(i => (choice.Mask >> i & 1) == 1).Select(i => (compartments[i].Number, Room: room[i])).ToList();
                foreach (var split in Splits(chosen, volume)) Step(index + 1, taken | choice.Mask, so.Concat(Assign(lots, split)).ToList());
            }
        }
        Step(0, 0, new());
        if (best is not null) return best;
        var findings = new List<CargoFinding> { new(CargoFindingKind.Blocks, goods.Count == 0 ? "Na nalogu nema robe za raspored." : compartments.Count == 0 ? "Komore vozila nisu unete." : "Roba ne može da se rasporedi: nema dovoljno komora ili mesta u njima.") };
        return new(new(), findings, new(), null);
    }

    /// <summary>Načini da se količina podeli na izabrane komore: sve pune osim jedne, ili ravnomerno.</summary>
    private static IEnumerable<List<(int Number, decimal Quantity)>> Splits(List<(int Number, decimal Room)> chosen, decimal volume)
    {
        var total = chosen.Sum(c => c.Room);
        for (var rest = chosen.Count - 1; rest >= 0; rest--)
        {
            var last = volume - (total - chosen[rest].Room);
            if (last > 0 && last <= chosen[rest].Room) yield return chosen.Select((c, i) => (c.Number, i == rest ? last : c.Room)).ToList();
            if (total == volume) yield break;
        }
        if (chosen.Count < 2) yield break;
        var even = chosen.Select(c => (c.Number, Quantity: Math.Floor(volume * c.Room / total), c.Room)).ToList(); var left = volume - even.Sum(e => e.Quantity);
        for (var i = 0; i < even.Count && left > 0; i++) { var add = Math.Min(left, even[i].Room - even[i].Quantity); even[i] = (even[i].Number, even[i].Quantity + add, even[i].Room); left -= add; }
        if (left == 0 && even.All(e => e.Quantity > 0)) yield return even.Select(e => (e.Number, e.Quantity)).ToList();
    }

    /// <summary>Porudžbine istog proizvoda u već određene količine po komorama; cela porudžbina po mogućnosti ostaje u jednoj komori.</summary>
    private static List<CompartmentFill> Assign(List<CargoLot> lots, List<(int Number, decimal Quantity)> split)
    {
        var free = split.ToDictionary(s => s.Number, s => s.Quantity); var result = new List<CompartmentFill>();
        foreach (var lot in lots)
        {
            var left = lot.QuantityL15;
            while (left > 0)
            {
                var room = free.Where(f => f.Value > 0).ToList(); if (room.Count == 0) break;
                // Najmanja komora u koju staje ostatak; ako takve nema, najveća slobodna.
                var fits = room.Where(f => f.Value >= left).OrderBy(f => f.Value).ThenBy(f => f.Key).ToList(); var target = fits.Count > 0 ? fits[0] : room.OrderByDescending(f => f.Value).ThenBy(f => f.Key).First();
                var quantity = Math.Min(left, target.Value); result.Add(new(target.Key, lot.OrderId, lot.ProductId, quantity)); free[target.Key] -= quantity; left -= quantity;
            }
        }
        return result;
    }
}
