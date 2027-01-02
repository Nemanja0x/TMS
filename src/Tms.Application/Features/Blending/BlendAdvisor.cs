using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record OptimizeSource(int TankId, int OwnerId, decimal? MaxL15 = null, decimal? PricePer1000 = null);
/// <param name="Sources">Prazno: sva ispitana roba koja po pravilima sme u mešavinu.</param>
public record OptimizeInput(int TankId, decimal QuantityL15, List<OptimizeSource>? Sources = null);
public record OptimizeItem(int TankId, string Tank, int OwnerId, string Owner, int MaterialId, string Material, decimal QuantityL15, decimal SharePercent, decimal PricePer1000, decimal Cost);
/// <summary>Granica koja određuje cenu. <paramref name="Saving"/> je koliko bi mešavina bila jeftinija bez nje; prazno kada bez nje rešenja nema.</summary>
public record OptimizeBinding(string Text, decimal? Value, decimal? Limit, decimal? Saving);
public record OptimizeResult(bool Feasible, string Summary, List<OptimizeItem> Items, decimal? Cost, string Currency, List<PropertyEstimate> Estimates, List<OptimizeBinding> Binding, List<string> Conflicts, List<string> Warnings, BlendInput? Draft);

public enum IdeaKind { Blend, Downgrade, Laboratory }
/// <summary>Predlog šta sa robom koja nije u granicama. Nastaje po pravilima i računu, bez AI modela; čovek od njega pravi nacrt.</summary>
public record BlendIdea(int TankId, string Tank, string Material, string Problem, IdeaKind Kind, string Text, string Reason, decimal? Saving, string Currency, List<PropertyEstimate> Estimates, BlendInput? Draft, ConversionInput? Conversion);

/// <summary>
/// Najjeftinija mešavina u granicama zahteva kvaliteta i predlozi za robu van granica. Sve je račun iz unetih cena, količina i ispitivanja:
/// podatak koji nedostaje izbacuje izvor iz računa i to se kaže, a ne nagađa se.
/// </summary>
public class BlendAdvisor
{
    private readonly BlendKit _kit; private readonly BlendQualityService _quality; private readonly StockService _stock; private readonly TerminalService _terminal;
    public BlendAdvisor(BlendKit kit, BlendQualityService quality, StockService stock, TerminalService terminal) { _kit = kit; _quality = quality; _stock = stock; _terminal = terminal; }

    private sealed record Source(Tank Tank, int OwnerId, decimal Available, decimal Price, TankValues Values);
    /// <summary>Granica osobine svedena na linearni oblik: po zapremini, masi ili indeksu.</summary>
    private sealed record Rule(string Property, bool Upper, decimal Limit, BlendRuleKind Kind, List<BlendIndexPoint> Points)
    {
        /// <summary>Koliko litar te robe odvlači od granice; u zbiru mora biti najviše nula.</summary>
        public double? Factor(TankValues v, decimal limit)
        {
            if (!v.Values.TryGetValue(Property, out var value)) return null;
            decimal? a = value, b = limit; var sign = Upper ? 1 : -1;
            if (Kind == BlendRuleKind.Index) { a = BlendMath.ToIndex(Points, value); b = BlendMath.ToIndex(Points, limit); if (!BlendMath.Rising(Points)) sign = -sign; }
            return a is null || b is null ? null : (double)(sign * (a.Value - b.Value) * BlendMath.Weight(Kind, v.Density15));
        }
        /// <summary>Granica je za trunku stroža od upisane, da je zaokruživanje količina na 0,1 L ne probije.</summary>
        public decimal Tight => Upper ? Limit - Math.Abs(Limit) * 0.00001m : Limit + Math.Abs(Limit) * 0.00001m;
        public string Text => $"{Property}, {(Upper ? "najviše" : "najmanje")} {Limit:0.####}";
    }

    private List<Rule> Rules(int materialId, List<string> skipped)
    {
        var rules = new List<Rule>();
        foreach (var l in _quality.Limits(materialId))
        {
            var (kind, points, _) = _quality.RuleFor(l.Property);
            if (kind == BlendRuleKind.Approximate) { skipped.Add($"{l.Property} nije u računu jer se ne meša linearno, a indeks nije upisan; proverava je samo laboratorija."); continue; }
            if (l.Max is { } max) rules.Add(new(l.Property, true, max, kind, points)); if (l.Min is { } min) rules.Add(new(l.Property, false, min, kind, points));
        }
        return rules;
    }
    private static decimal Round(double v) => Math.Round((decimal)v, 1);
    private string Name<T>(int id) where T : Entity => _kit.Dir.Name<T>(id);

    // ---------- Najjeftinija mešavina ----------
    public OptimizeResult Optimize(OptimizeInput input)
    {
        var tank = _kit.Store.Find<Tank>(input.TankId) ?? throw new TmsException("Polje 'Odredišni rezervoar' je obavezno."); Guard.Positive(input.QuantityL15, "Količina");
        var currency = _terminal.Current().Currency; var warnings = new List<string>(); var rules = Rules(tank.MaterialId, warnings); var heel = _kit.Booked(tank.Id); var base_ = _quality.Values(tank);
        OptimizeResult No(string summary, List<string>? conflicts = null) => new(false, summary, new(), null, currency, new(), new(), conflicts ?? new(), warnings, null);
        var room = Math.Max(0, _kit.Capacity(tank) - heel);
        if (input.QuantityL15 > room) return No($"U rezervoar {tank.Name} staje još {BlendKit.N(room)} L, a traži se {BlendKit.N(input.QuantityL15)} L.");
        if (_quality.Limits(tank.MaterialId).Count == 0) return No("Za robu u odredišnom rezervoaru nisu upisane granice kvaliteta, pa nema po čemu da se računa.");

        var formula = _quality.Formulas().FirstOrDefault(f => f.MaterialId == tank.MaterialId); var sources = new List<Source>();
        foreach (var (s, owner, max, price) in Candidates(input, tank, formula))
        {
            var label = $"{s.Name} ({Name<Company>(owner)})"; var v = _quality.Values(s); var available = Math.Min(max ?? decimal.MaxValue, _kit.Available(s.Id, owner));
            if (s.MaterialId != tank.MaterialId && formula?.Parts.All(p => p.MaterialId != s.MaterialId) != false) { warnings.Add($"Izostavljeno {label}: roba nije među dozvoljenim sastojcima."); continue; }
            if (!s.InService) { warnings.Add($"Izostavljeno {label}: rezervoar nije u radu."); continue; }
            if (_stock.Refuses(tank, owner) is not null) { warnings.Add($"Izostavljeno {label}: odredišni rezervoar ne prima robu tog vlasnika."); continue; }
            if (BlendGate.Blocks(_kit.Store, s) is not null) { warnings.Add($"Izostavljeno {label}: roba čeka uzorak."); continue; }
            if (price is null) { warnings.Add($"Izostavljeno {label}: nije upisana cena."); continue; }
            if (rules.Where(r => r.Factor(v, r.Limit) is null).Select(r => r.Property).Distinct().ToList() is { Count: > 0 } missing) { warnings.Add($"Izostavljeno {label}: nema upotrebljiv rezultat za {string.Join(", ", missing)}."); continue; }
            if (v.Stale) warnings.Add($"Uzorak {v.TestNumber} iz rezervoara {s.Name} je uzet pre poslednjeg prijema; račun može da odstupa.");
            if (available > 0) sources.Add(new(s, owner, available, price.Value, v));
        }
        if (heel > 0 && rules.Where(r => r.Factor(base_, r.Limit) is null).Select(r => r.Property).Distinct().ToList() is { Count: > 0 } unknown) return No($"Za ostatak u rezervoaru {tank.Name} nema rezultata za {string.Join(", ", unknown)}; uzmite uzorak pa ponovite račun.");
        if (sources.Count == 0) return No("Nema nijednog izvora koji sme u ovu mešavinu i ima sve podatke.");
        if (sources.Sum(s => s.Available) < input.QuantityL15) return No($"Izvora ima ukupno {BlendKit.N(sources.Sum(s => s.Available))} L, a traži se {BlendKit.N(input.QuantityL15)} L.");

        // Promenljive su udeli u dodatoj količini, da veličine budu oko jedan.
        int n = sources.Count; var q = (double)input.QuantityL15; var h = (double)heel / q;
        double[] Row(Func<Source, double> f) => sources.Select(f).ToArray();
        LinearLimit Quality(Rule r) => new(Row(s => r.Factor(s.Values, r.Tight)!.Value), LimitSense.AtMost, heel > 0 ? -r.Factor(base_, r.Tight)!.Value * h : 0);
        var shares = new List<(string Text, LinearLimit Limit)>();
        foreach (var p in formula?.Parts ?? new())
        {
            if (p.MaxPercent is { } max) shares.Add(($"Udeo robe {Name<Material>(p.MaterialId)}, najviše {max:0.##} %", new(Row(s => s.Tank.MaterialId == p.MaterialId ? 1 : 0), LimitSense.AtMost, (double)max / 100)));
            if (p.MinPercent is { } min and > 0) shares.Add(($"Udeo robe {Name<Material>(p.MaterialId)}, najmanje {min:0.##} %", new(Row(s => s.Tank.MaterialId == p.MaterialId ? 1 : 0), LimitSense.AtLeast, (double)min / 100)));
        }
        var fixedLimits = new List<LinearLimit> { new(Row(_ => 1), LimitSense.Equal, 1) };
        for (var i = 0; i < n; i++) { var unit = new double[n]; unit[i] = 1; fixedLimits.Add(new(unit, LimitSense.AtMost, (double)sources[i].Available / q)); }
        var named = rules.Select(r => (r.Text, Limit: Quality(r), Rule: (Rule?)r)).Concat(shares.Select(s => (s.Text, s.Limit, Rule: (Rule?)null))).ToList();
        var cost = Row(s => (double)s.Price); double Cost(double[] x) => x.Zip(cost, (a, b) => a * b).Sum() * q / 1000;
        double[]? Solve(int without = -1) => LinearProgram.Minimize(cost, fixedLimits.Concat(named.Where((_, i) => i != without).Select(x => x.Limit)).ToList());
        List<PropertyEstimate> Estimates(decimal[] x) => _quality.Estimate(tank.MaterialId, sources.Select((s, i) => new EstimateSource(s.Tank.Name, x[i], s.Values)).Append(new EstimateSource(tank.Name, heel, base_)).ToList());
        decimal[] Quantities(double[] x)
        {
            var r = x.Select(v => Round(v * q)).ToArray(); var rest = input.QuantityL15 - r.Sum();
            // Ostatak zaokruživanja ide najvećem sastojku koji ga može primiti.
            var k = Enumerable.Range(0, n).Where(i => r[i] + rest <= sources[i].Available && r[i] > 0).OrderByDescending(i => r[i]).FirstOrDefault(-1); if (k >= 0) r[k] += rest;
            return r;
        }

        if (Solve() is not { } best)
        {
            // Zašto ne može: granice bez kojih bi moglo, i dokle se sa njima stiže.
            var conflicts = new List<string>();
            for (var i = 0; i < named.Count; i++)
            {
                if (Solve(i) is null) continue;
                if (named[i].Rule is not { } rule) { conflicts.Add($"{named[i].Text}: bez te granice mešavina postoji."); continue; }
                var closest = LinearProgram.Minimize(named[i].Limit.Factors, fixedLimits.Concat(named.Where((_, k) => k != i).Select(x => x.Limit)).ToList());
                var reached = closest is null ? null : Estimates(Quantities(closest)).FirstOrDefault(e => BlendQualityService.Same(e.Property, rule.Property))?.Value;
                conflicts.Add(reached is { } value ? $"{rule.Text}: od ove robe se dobija najbliže {value:0.####}." : $"{rule.Text}: bez te granice mešavina postoji.");
            }
            return No(conflicts.Count > 0 ? "Od raspoložive robe ne može da se napravi mešavina u granicama." : "Od raspoložive robe ne može da se napravi mešavina u granicama; više granica je istovremeno neispunjivo.", conflicts);
        }
        var amount = Quantities(best); var estimates = Estimates(amount);
        // Predlog prolazi istu proveru kao i ručni unos; ako bi zaokruživanje probilo granicu, ne nudi se.
        if (estimates.Any(e => e.State is EstimateState.Above or EstimateState.Below) || amount.Sum() != input.QuantityL15) return No("Rešenje je na samoj granici i posle zaokruživanja je ne ispunjava; promenite količinu.");
        var binding = new List<OptimizeBinding>();
        for (var i = 0; i < named.Count; i++)
        {
            var used = named[i].Limit.Factors.Zip(best, (a, b) => a * b).Sum(); var size = Math.Max(1e-9, named[i].Limit.Factors.Select(Math.Abs).Max());
            if (Math.Abs(used - named[i].Limit.Bound) / size > 1e-6) continue;
            var free = Solve(i); var saving = free is null ? (decimal?)null : Math.Round((decimal)(Cost(best) - Cost(free)), 2);
            if (saving is <= 0) continue;      // granica je dodirnuta, ali ne određuje cenu
            binding.Add(new(named[i].Text, named[i].Rule is { } r ? estimates.FirstOrDefault(e => BlendQualityService.Same(e.Property, r.Property))?.Value : null, named[i].Rule?.Limit, saving));
        }
        var items = sources.Select((s, i) => (s, i)).Where(x => amount[x.i] > 0).Select(x => new OptimizeItem(x.s.Tank.Id, x.s.Tank.Name, x.s.OwnerId, Name<Company>(x.s.OwnerId), x.s.Tank.MaterialId, Name<Material>(x.s.Tank.MaterialId), amount[x.i], Math.Round(amount[x.i] / input.QuantityL15 * 100m, 2), x.s.Price, Math.Round(amount[x.i] * x.s.Price / 1000m, 2))).ToList();
        foreach (var x in sources.Where((s, i) => amount[i] > 0 && amount[i] >= s.Available - 0.1m)) warnings.Add($"Iz rezervoara {x.Tank.Name} se troši sve što je vlasniku raspoloživo.");
        return new(true, $"Najjeftinija mešavina u granicama košta {items.Sum(i => i.Cost):0.00} {currency} za {BlendKit.N(input.QuantityL15)} L.", items, items.Sum(i => i.Cost), currency, estimates, binding, new(), warnings,
            new BlendInput(tank.Id, items.Select(i => new BlendLineInput(i.TankId, i.OwnerId, i.QuantityL15)).ToList()));
    }

    private IEnumerable<(Tank Tank, int Owner, decimal? Max, decimal? Price)> Candidates(OptimizeInput input, Tank target, BlendFormula? formula)
    {
        decimal? Price(Tank t, decimal? entered) => entered ?? _kit.Profile(t.MaterialId)?.PricePer1000;
        if (input.Sources is { Count: > 0 } chosen)
        {
            if (chosen.GroupBy(s => (s.TankId, s.OwnerId)).Any(g => g.Count() > 1)) throw new TmsException("Isti rezervoar i vlasnik su navedeni više puta.");
            if (chosen.Any(s => s.PricePer1000 is < 0 || s.MaxL15 is < 0)) throw new TmsException("Cena i količina ne mogu biti negativne.");
            if (chosen.Any(s => s.TankId == target.Id)) throw new TmsException("Roba koja je već u odredišnom rezervoaru ne navodi se kao sastojak; računa se sama.");
            foreach (var s in chosen) { var t = _kit.Store.Get<Tank>(s.TankId); yield return (t, s.OwnerId, s.MaxL15, Price(t, s.PricePer1000)); }
            yield break;
        }
        var allowed = (formula?.Parts.Select(p => p.MaterialId) ?? Enumerable.Empty<int>()).Append(target.MaterialId).ToHashSet();
        foreach (var t in _kit.Store.Set<Tank>().Where(t => t.Id != target.Id && t.InService).OrderBy(t => t.Id).ToList().Where(t => allowed.Contains(t.MaterialId)))
        {
            if (_quality.Values(t).Verdict == QualityVerdict.Rejected) continue;      // odbijena roba ulazi samo kada je čovek izričito navede
            foreach (var owner in _kit.Store.Set<Sublot>().Where(s => s.TankId == t.Id && s.Active && !s.Closed && s.RemainingQuantity > 0).Select(s => s.OwnerId).Distinct().OrderBy(o => o).ToList()) yield return (t, owner, null, Price(t, null));
        }
    }

    // ---------- Roba van granica ----------
    /// <summary>Rezervoari čije poslednje ispitivanje nije u granicama: koliko dobre robe treba da se poprave, ili u šta da se spuste.</summary>
    public List<BlendIdea> Ideas()
    {
        var result = new List<BlendIdea>(); var currency = _terminal.Current().Currency; var tanks = _kit.Store.Set<Tank>().OrderBy(t => t.Id).ToList();
        foreach (var tank in tanks)
        {
            var quantity = _kit.Booked(tank.Id); if (quantity <= 0) continue;
            var values = _quality.Values(tank); if (values.TestNumber is null || values.Verdict == QualityVerdict.Released) continue;
            var outside = _quality.Limits(tank.MaterialId).Where(l => values.Values.TryGetValue(l.Property, out var v) && (v < l.Min || v > l.Max)).ToList(); if (outside.Count == 0) continue;
            var material = Name<Material>(tank.MaterialId); var problem = string.Join("; ", outside.Select(l => $"{l.Property}: {values.Values[l.Property]:0.####} ({(values.Values[l.Property] > l.Max ? $"najviše {l.Max:0.####}" : $"najmanje {l.Min:0.####}")})"));
            var profile = _kit.Profile(tank.MaterialId); var lower = _kit.Store.Find<Material>(profile?.DowngradeToMaterialId); var lowerPrice = lower is null ? null : _kit.Profile(lower.Id)?.PricePer1000;
            decimal? saving = profile?.PricePer1000 is { } p1 && lowerPrice is { } p2 && p1 > p2 ? Math.Round(quantity * (p1 - p2) / 1000m, 2) : null;
            var skipped = new List<string>(); var rules = Rules(tank.MaterialId, skipped);
            if (outside.Any(l => rules.All(r => !BlendQualityService.Same(r.Property, l.Property))))
                result.Add(new(tank.Id, tank.Name, material, problem, IdeaKind.Laboratory, "Osobina se ne meša linearno, pa račun nije pouzdan. Napravite probnu mešavinu u laboratoriji ili upišite indeks.", string.Join(" ", skipped), null, currency, new(), null, null));
            else if (Fix(tank, tanks, values, rules, quantity) is { } fix)
            {
                var into = _kit.Store.Get<Tank>(fix.TankId); var good = fix.Components.Where(c => c.SourceTankId != tank.Id).ToList(); var target = _quality.Values(into);
                var sources = fix.Components.Select(c => { var t = _kit.Store.Get<Tank>(c.SourceTankId); return new EstimateSource(t.Name, c.PlannedL15, _quality.Values(t)); }).Append(new EstimateSource(into.Name, _kit.Booked(into.Id), target)).ToList();
                result.Add(new(tank.Id, tank.Name, material, problem, IdeaKind.Blend, $"Pomešajte robu iz rezervoara {tank.Name} sa {BlendKit.N(good.Sum(c => c.PlannedL15))} L iz: {string.Join(", ", good.Select(c => Name<Tank>(c.SourceTankId)).Distinct())}; meša se u rezervoaru {into.Name}.",
                    saving is { } s ? $"Po računu mešavina je u granicama. Prema spuštanju u {lower!.Name} čuva se {s:0.00} {currency}." : "Po računu mešavina je u granicama. Ušteda nije izračunata jer nisu upisane cene i roba u koju bi se ova spustila.", saving, currency, _quality.Estimate(tank.MaterialId, sources), fix, null));
            }
            if (lower is null) continue;
            var lowerLimits = _quality.Limits(lower.Id); var fits = lowerLimits.Count > 0 && lowerLimits.All(l => values.Values.TryGetValue(l.Property, out var v) && !(v < l.Min) && !(v > l.Max));
            result.Add(new(tank.Id, tank.Name, material, problem, IdeaKind.Downgrade, $"Spustite robu u {lower.Name}.", fits ? $"Poslednje ispitivanje ispunjava granice za {lower.Name}." : $"Nije potvrđeno da ispunjava granice za {lower.Name}; uporedite ispitivanje sa zahtevom pre odluke.",
                null, currency, new(), null, new ConversionInput(ConversionKind.Downgrade, tank.Id, tank.Id, lower.Id, null, quantity, $"{problem}", values.TestNumber is null ? null : _kit.Store.Set<QualityTest>().First(t => t.Number == values.TestNumber).Id)));
        }
        return result;
    }

    /// <summary>Najmanje dobre robe koja vraća celu količinu u granice; prazno ako je nema dovoljno ili nema gde da stane.</summary>
    private BlendInput? Fix(Tank off, List<Tank> tanks, TankValues values, List<Rule> rules, decimal quantity)
    {
        var formula = _quality.Formulas().FirstOrDefault(f => f.MaterialId == off.MaterialId);
        var allowed = (formula is not null ? formula.Parts.Select(p => p.MaterialId) : Enumerable.Empty<int>()).Append(off.MaterialId).ToHashSet();
        if (formula is not null && formula.Parts.Any(p => p.MinPercent > 0 || p.MaxPercent < 100)) allowed.IntersectWith(new[] { off.MaterialId });      // udeli se proveravaju u punom računu, ne ovde
        var sources = tanks.Where(t => t.Id != off.Id && t.InService && allowed.Contains(t.MaterialId)).Select(t => (Tank: t, Values: _quality.Values(t))).Where(x => x.Values.Verdict == QualityVerdict.Released && !x.Values.Stale && BlendGate.Blocks(_kit.Store, x.Tank) is null && rules.All(r => r.Factor(x.Values, r.Limit) is not null))
            .SelectMany(x => _kit.Store.Set<Sublot>().Where(s => s.TankId == x.Tank.Id && s.Active && !s.Closed && s.RemainingQuantity > 0).Select(s => s.OwnerId).Distinct().ToList().Select(o => (x.Tank, x.Values, Owner: o, Available: _kit.Available(x.Tank.Id, o)))).ToList();
        if (sources.Count == 0 || rules.Any(r => r.Factor(values, r.Limit) is null)) return null;
        var n = sources.Count; var q = (double)quantity; var limits = rules.Select(r => new LinearLimit(sources.Select(s => r.Factor(s.Values, r.Tight)!.Value).ToArray(), LimitSense.AtMost, -r.Factor(values, r.Tight)!.Value)).ToList();
        for (var i = 0; i < n; i++) { var unit = new double[n]; unit[i] = 1; limits.Add(new(unit, LimitSense.AtMost, (double)sources[i].Available / q)); }
        if (LinearProgram.Minimize(Enumerable.Repeat(1.0, n).ToArray(), limits) is not { } x) return null;
        // Dobra roba se zaokružuje naviše: malo više dobre robe ne kvari mešavinu.
        var amounts = x.Select((v, i) => Math.Min(sources[i].Available, Math.Ceiling((decimal)(v * q)))).ToArray(); var added = amounts.Sum(); if (added <= 0) return null;
        bool Accepts(Tank t) => sources.Where((_, i) => amounts[i] > 0).All(s => _stock.Refuses(t, s.Owner) is null);
        var lines = sources.Select((s, i) => (s, i)).Where(a => amounts[a.i] > 0).Select(a => new BlendLineInput(a.s.Tank.Id, a.s.Owner, amounts[a.i])).ToList();
        if (off.InService && _kit.Capacity(off) - quantity >= added && Accepts(off)) return new(off.Id, lines);
        var owners = _kit.Store.Set<Sublot>().Where(s => s.TankId == off.Id && s.Active && !s.Closed && s.RemainingQuantity > 0).Select(s => s.OwnerId).Distinct().ToList();
        if (tanks.FirstOrDefault(t => t.Id != off.Id && t.InService && t.MaterialId == off.MaterialId && _kit.Booked(t.Id) == 0 && _kit.Capacity(t) >= added + quantity && Accepts(t) && owners.All(o => _stock.Refuses(t, o) is null)) is not { } empty) return null;
        return new(empty.Id, lines.Concat(owners.Select(o => new BlendLineInput(off.Id, o, _kit.Available(off.Id, o)))).ToList());
    }
}
