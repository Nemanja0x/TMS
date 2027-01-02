using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Mešanje i druge vrste robe: pre svega da zbir robe ostane isti po robi, vlasniku i sublotu, i posle poništavanja.</summary>
public class BlendingTests
{
    private const string Density = "Gustina na 15 °C", Sulphur = "Sumpor", Flash = "Tačka paljenja";
    private static BlendStep V(Entity e, string? reason = null, int? line = null, decimal? quantity = null) => new(e.Version, reason, line, quantity);
    private static decimal Booked(TestWorld w, string tank) => w.Store.Set<Sublot>().Where(s => s.TankId == w.Tank(tank).Id && !s.Closed).Sum(s => s.RemainingQuantity);
    private static Dictionary<(int Owner, int Material), decimal> Totals(TestWorld w) => w.Store.Set<Sublot>().Where(s => !s.Closed).ToList().GroupBy(s => (s.OwnerId, s.MaterialId)).ToDictionary(g => g.Key, g => g.Sum(s => s.RemainingQuantity));
    private static Dictionary<string, decimal> Lots(TestWorld w) => w.Store.Set<Sublot>().Where(s => !s.Closed).ToDictionary(s => s.Number, s => s.RemainingQuantity);
    private static void Same<TK>(Dictionary<TK, decimal> a, Dictionary<TK, decimal> b, string what) where TK : notnull => True(a.Where(x => x.Value != 0).ToHashSet().SetEquals(b.Where(x => x.Value != 0)), what);

    private static QualityTest Lab(TestWorld w, string tank, bool? release, params (string Property, decimal Value)[] results)
    {
        var q = w.Get<QualityService>(); var t = q.SaveTest(0, new QualityTestInput(w.Tank(tank).Id, null, w.Now, "Lab", "C-1", null, null, results.Select(r => new QualityResult { Property = r.Property, Value = r.Value }).ToList()));
        return release is { } r2 ? q.Decide(t.Id, r2, "proba", true) : t;
    }
    private static void Spec(TestWorld w, int material, params QualityLimit[] limits) => w.Get<QualityService>().Save(new QualitySpec { Name = "Granice", MaterialId = material, Limits = limits.ToList() });
    private static int Owner(TestWorld w, string tank) => w.Store.Set<Sublot>().First(s => s.TankId == w.Tank(tank).Id && s.RemainingQuantity > 0).OwnerId;

    // ---------- Račun ----------
    [Fact(DisplayName = "račun: gustina po zapremini, sumpor po masi, indeks iz tabele, a van tabele nema broja")]
    public void Racun()
    {
        var parts = new[] { new BlendPart(1000, 800, 800), new BlendPart(3000, 840, 840) };
        Eq(830m, BlendMath.Mix(BlendRuleKind.Volume, Array.Empty<BlendIndexPoint>(), parts));
        var s = BlendMath.Mix(BlendRuleKind.Mass, Array.Empty<BlendIndexPoint>(), new[] { new BlendPart(1000, 800, 10), new BlendPart(1000, 850, 20) })!.Value;
        Eq(Math.Round((800m * 10 + 850m * 20) / 1650m, 6), Math.Round(s, 6));
        var table = new List<BlendIndexPoint> { new() { Value = 50, Index = 100 }, new() { Value = 60, Index = 60 }, new() { Value = 80, Index = 20 } };
        True(BlendMath.Monotone(table) && !BlendMath.Rising(table), "tabela");
        Eq(60m, BlendMath.Mix(BlendRuleKind.Index, table, new[] { new BlendPart(1000, 800, 50), new BlendPart(1000, 800, 80) }));
        True(BlendMath.Mix(BlendRuleKind.Index, table, new[] { new BlendPart(1, 800, 90) }) is null, "van tabele je nagađano");
        True(BlendMath.Mix(BlendRuleKind.Volume, table, new[] { new BlendPart(1, 800, null) }) is null, "bez rezultata je vraćen broj");
        foreach (var p in new[] { "Tačka paljenja", "Flash point", "Viskoznost na 40 °C", "Research octane number", "Napon pare" }) Eq(BlendRuleKind.Approximate, BlendMath.Suggest(p), p);
        Eq(BlendRuleKind.Mass, BlendMath.Suggest("Sulphur")); Eq(BlendRuleKind.Volume, BlendMath.Suggest(Density));
        True(!BlendMath.Monotone(new[] { new BlendIndexPoint { Value = 1, Index = 1 }, new BlendIndexPoint { Value = 2, Index = 3 }, new BlendIndexPoint { Value = 3, Index = 2 } }), "nejednoznačna tabela je prošla");
    }

    [Fact(DisplayName = "linearni program daje isto što i isprobavanje svih odnosa, a nemoguće prepoznaje")]
    public void Simpleks()
    {
        var random = new Random(7);
        for (var round = 0; round < 60; round++)
        {
            var cost = Enumerable.Range(0, 3).Select(_ => (double)random.Next(100, 1000)).ToArray(); var a = Enumerable.Range(0, 3).Select(_ => (double)random.Next(1, 30)).ToArray(); var b = Enumerable.Range(0, 3).Select(_ => (double)random.Next(800, 870)).ToArray(); double max = random.Next(5, 20), low = 820, cap = 0.3 + random.NextDouble() * 0.7;
            var limits = new List<LinearLimit> { new(new[] { 1.0, 1, 1 }, LimitSense.Equal, 1), new(a, LimitSense.AtMost, max), new(b, LimitSense.AtLeast, low), new(new[] { 1.0, 0, 0 }, LimitSense.AtMost, cap) };
            var x = LinearProgram.Minimize(cost, limits); var best = double.MaxValue;
            for (var i = 0; i <= 200; i++) for (var j = 0; j <= 200 - i; j++)
                {
                    double p = i / 200.0, q = j / 200.0, r = 1 - p - q;
                    if (p <= cap + 1e-9 && a[0] * p + a[1] * q + a[2] * r <= max + 1e-9 && b[0] * p + b[1] * q + b[2] * r >= low - 1e-9) best = Math.Min(best, cost[0] * p + cost[1] * q + cost[2] * r);
                }
            if (x is null) { True(best == double.MaxValue, $"krug {round}: rešenje postoji, a nije nađeno"); continue; }
            True(Math.Abs(x.Sum() - 1) < 1e-6 && x.All(v => v >= 0) && x[0] <= cap + 1e-6 && a.Zip(x, (m, n) => m * n).Sum() <= max + 1e-6 && b.Zip(x, (m, n) => m * n).Sum() >= low - 1e-6, $"krug {round}: rešenje krši granicu");
            var value = cost.Zip(x, (m, n) => m * n).Sum(); True(value <= best + 1e-6, $"krug {round}: {value} je skuplje od {best}"); if (best < double.MaxValue) True(best - value < 15, $"krug {round}: {value} je sumnjivo jeftinije od {best}");
        }
        True(LinearProgram.Minimize(new[] { 1.0 }, new List<LinearLimit> { new(new[] { 1.0 }, LimitSense.AtMost, 1), new(new[] { 1.0 }, LimitSense.AtLeast, 2) }) is null, "nemoguće je rešeno");
    }

    // ---------- Mešanje u rezervoaru ----------
    [Fact(DisplayName = "mešanje: zbir po robi i vlasniku je isti, točenje čeka uzorak, a otkazivanje vraća svaki sublot na staro")]
    public async Task MesanjeZbir()
    {
        using var w = new TestWorld(); var s = w.Get<BlendOrderService>(); var q = w.Get<QualityService>(); var own = w.Get<OwnershipService>(); var t1 = w.Tank("T1"); var t3 = w.Tank("T3");
        var second = w.Company("2002").Id; t1.Commingled = true; t3.Commingled = true; w.Get<StockService>().CreateSublot(t1, 50_000, "proba", null, second);
        var lots = Lots(w); var totals = Totals(w); decimal before1 = Booked(w, "T1"), before3 = Booked(w, "T3"); var start = w.Now; w.Clock.Now = w.Clock.Now.AddHours(1);
        var input = new BlendInput(t3.Id, new() { new(t1.Id, Owner(w, "T1"), 100_000), new(w.Tank("T2").Id, Owner(w, "T2"), 40_000), new(t1.Id, second, 20_000) }, 30);
        var b = s.Save(0, input); b = await s.ApproveAsync(b.Id, V(b)); True(q.TankState(t3).CanLoad, "odobren nalog ne sme još da zaustavi točenje");
        b = await s.StartAsync(b.Id, V(b)); True(!q.TankState(t3).CanLoad, "točenje nije zaustavljeno"); Same(lots, Lots(w), "početak mešanja je nešto proknjižio");
        b = await s.PumpedAsync(b.Id, V(b, line: 1, quantity: 99_500)); b = await s.PumpedAsync(b.Id, V(b, line: 2)); b = await s.PumpedAsync(b.Id, V(b, line: 3));
        await ThrowsAsync(() => s.PumpedAsync(b.Id, V(b, line: 3)), "već upisana");
        Same(totals, Totals(w), "zbir po robi i vlasniku se promenio"); Eq(before3 + 159_500, Booked(w, "T3")); Eq(before1 - 119_500, Booked(w, "T1")); Eq(20_000m, w.Store.Set<Sublot>().Where(x => x.TankId == t3.Id && x.OwnerId == second).Sum(x => x.RemainingQuantity));
        w.Clock.Now = w.Clock.Now.AddMinutes(1);
        foreach (var r in own.Balance(start, w.Now)) Eq(r.Closing, r.Opening + r.Receipts + r.Returns - r.Dispatches + r.Ownership + r.Adjustments, $"promet vlasnika {r.Owner} {r.Material}");
        Eq(3, (await s.ViewAsync(b)).Trace.Count);
        b = s.FinishPumping(b.Id, V(b)); await ThrowsAsync(() => s.FinishMixingAsync(b.Id, V(b)), "još"); b = await s.FinishMixingAsync(b.Id, V(b, "ispitano ranije"));
        Eq(BlendStatus.AwaitingSample, b.Status); Throws<TmsException>(() => q.EnsureReleased(t3), "čeka uzorak");
        // Uzorak koji nije pušten ne otvara točenje.
        w.Clock.Now = w.Clock.Now.AddMinutes(5); Lab(w, "T3", null, (Density, 830)); Eq(0, s.ReleasePassed()); True(!q.TankState(t3).CanLoad, "neodlučen uzorak je otvorio točenje");
        w.Clock.Now = w.Clock.Now.AddMinutes(5); Lab(w, "T3", false, (Density, 860)); Eq(0, s.ReleasePassed());
        w.Clock.Now = w.Clock.Now.AddMinutes(5); Lab(w, "T3", true, (Density, 830)); True(q.TankState(t3).CanLoad, "pušten uzorak nije otvorio točenje"); Eq(1, s.ReleasePassed()); Eq(BlendStatus.Released, b.Status); Same(totals, Totals(w), "zbir posle puštanja");
        // Poništavanje pogrešnog unosa: svaki izvorni sublot ima tačno onoliko koliko je imao.
        Throws<TmsException>(() => s.Cancel(b.Id, V(b)), "obavezno"); b = s.Cancel(b.Id, V(b, "pogrešan unos"));
        Same(lots, Lots(w), "sublotovi nisu vraćeni na staro"); Same(totals, Totals(w), "zbir posle poništavanja"); True(w.Store.Set<Sublot>().Select(x => x.Number).ToList() is var n && n.Distinct().Count() == n.Count, "brojevi sublotova se ponavljaju");
        w.Clock.Now = w.Clock.Now.AddMinutes(1); foreach (var r in own.Balance(start, w.Now)) Eq(r.Closing, r.Opening + r.Receipts + r.Returns - r.Dispatches + r.Ownership + r.Adjustments, $"promet posle poništavanja, {r.Owner} {r.Material}");
        w.Get<BalanceService>().Recalculate(start);
    }

    [Fact(DisplayName = "mešanje: potrošena mešavina se više ne poništava, a pokušaj ne menja ništa")]
    public async Task PotrosenaMesavina()
    {
        using var w = new TestWorld(); var s = w.Get<BlendOrderService>(); var b = s.Save(0, new(w.Tank("T3").Id, new() { new(w.Tank("T1").Id, Owner(w, "T1"), 10_000) }));
        b = await s.ApproveAsync(b.Id, V(b)); b = await s.StartAsync(b.Id, V(b)); b = await s.PumpedAsync(b.Id, V(b) with { Line = 1 });
        w.Get<StockService>().DrawOldest(w.Tank("T3").Id, w.Tank("T3").MaterialId, Owner(w, "T3"), 1, null); var lots = Lots(w);
        Throws<TmsException>(() => s.Cancel(b.Id, V(b, "x")), "već korišćen"); Same(lots, Lots(w), "neuspelo poništavanje je promenilo zalihe");
    }

    [Fact(DisplayName = "mešanje: bez mesta, bez robe, nedozvoljen sastojak i udeo van granica zaustavljaju odobrenje; odbijena roba traži razlog")]
    public async Task Provere()
    {
        using var w = new TestWorld(); var s = w.Get<BlendOrderService>(); var ed = w.Tank("T1"); var bmb = w.Tank("T6"); var owner = Owner(w, "T1");
        async Task<List<BlendFinding>> F(BlendInput i) => (await s.PreviewAsync(i)).Findings; bool Stop(List<BlendFinding> f, string text) => f.Any(x => x.Level == FindingLevel.Stop && x.Text.Contains(text));
        True(Stop(await F(new(w.Tank("T3").Id, new() { new(ed.Id, owner, 6_000_000) })), "staje još"), "prostor"); True(Stop(await F(new(w.Tank("T3").Id, new() { new(ed.Id, owner, 4_900_000) })), "a nalog traži"), "izvor");
        True((await F(new(w.Tank("T3").Id, new() { new(bmb.Id, Owner(w, "T6"), 100) }))).Any(x => x.Level == FindingLevel.Reason && x.Text.Contains("šta sme da se meša")), "benzin u dizel");
        w.Get<BlendQualityService>().Save(new BlendFormula { MaterialId = ed.MaterialId, Parts = new() { new() { MaterialId = w.Tank("T13").MaterialId, MaxPercent = 7 } } });
        True(Stop(await F(new(w.Tank("T3").Id, new() { new(bmb.Id, Owner(w, "T6"), 100) })), "nije među dozvoljenim"), "formula");
        var bio = new BlendInput(w.Tank("T3").Id, new() { new(ed.Id, owner, 90_000), new(w.Tank("T13").Id, Owner(w, "T13"), 10_000) }); True(Stop(await F(bio), "a dozvoljeno je"), "udeo 10 % je prošao");
        var draft = s.Save(0, bio); await ThrowsAsync(() => s.ApproveAsync(draft.Id, V(draft, "ipak")), "nije moguće"); Eq(BlendStatus.Draft, draft.Status);
        Lab(w, "T2", false, (Sulphur, 30)); var bad = s.Save(0, new(w.Tank("T3").Id, new() { new(w.Tank("T2").Id, Owner(w, "T2"), 1_000) }));
        await ThrowsAsync(() => s.ApproveAsync(bad.Id, V(bad)), "obavezan razlog"); bad = await s.ApproveAsync(bad.Id, V(bad, "ide na doradu")); Eq("ide na doradu", bad.ApprovalReason);
        w.Get<BlendKit>().Save(new BlendSettings { SeparateApprover = true }); var own = s.Save(0, new(w.Tank("T4").Id, new() { new(ed.Id, owner, 1_000) })); await ThrowsAsync(() => s.ApproveAsync(own.Id, V(own)), "neko drugi");
    }

    [Fact(DisplayName = "račun mešavine ne proglašava približnu osobinu ni ispravnom ni neispravnom")]
    public async Task ProcenaMesavine()
    {
        using var w = new TestWorld(); var ed = w.Tank("T1").MaterialId; Spec(w, ed, new() { Property = Sulphur, Unit = "mg/kg", Max = 10 }, new() { Property = Flash, Unit = "°C", Min = 55 });
        Lab(w, "T1", true, (Density, 830), (Sulphur, 6), (Flash, 60)); Lab(w, "T2", false, (Density, 830), (Sulphur, 14), (Flash, 50));
        var v = await w.Get<BlendOrderService>().PreviewAsync(new(w.Tank("T3").Id, new() { new(w.Tank("T1").Id, Owner(w, "T1"), 10_000), new(w.Tank("T2").Id, Owner(w, "T2"), 30_000) }));
        var s = v.Estimates.Single(e => e.Property == Sulphur); Eq(12m, s.Value); Eq(EstimateState.Above, s.State); var f = v.Estimates.Single(e => e.Property == Flash); True(f.Approximate && f.State == EstimateState.Unknown && f.Note.Contains("laboratorija"), "približno nije označeno");
        True(v.Notes.Any(n => n.Contains("nije rezultat laboratorije")) && v.Notes.Any(n => n.Contains("kciza")), "nema napomene");
        w.Get<BlendQualityService>().Save(new BlendPropertyRule { Property = Flash, Kind = BlendRuleKind.Index, Source = "primer", Points = new() { new() { Value = 40, Index = 100 }, new() { Value = 70, Index = 10 } } });
        Eq(52.5m, w.Get<BlendQualityService>().Estimate(ed, new[] { new EstimateSource("a", 1, w.Get<BlendQualityService>().Values(w.Tank("T1"))), new EstimateSource("b", 3, w.Get<BlendQualityService>().Values(w.Tank("T2"))) }).Single(e => e.Property == Flash).Value);
    }

    // ---------- Najjeftinija mešavina ----------
    private static TestWorld Priced()
    {
        var w = new TestWorld(); var ed = w.Tank("T1").MaterialId; Spec(w, ed, new QualityLimit { Property = Sulphur, Unit = "mg/kg", Max = 10 }); Lab(w, "T1", true, (Density, 830), (Sulphur, 6)); Lab(w, "T2", false, (Density, 830), (Sulphur, 14));
        return w;
    }
    [Fact(DisplayName = "najjeftinija mešavina: staje na granici sumpora, kaže koja granica vezuje i koliko košta")]
    public async Task Najjeftinija()
    {
        using var w = Priced(); var a = w.Get<BlendAdvisor>(); var i = new OptimizeInput(w.Tank("T3").Id, 100_000, new() { new(w.Tank("T1").Id, Owner(w, "T1"), null, 800), new(w.Tank("T2").Id, Owner(w, "T2"), null, 700) });
        var r = a.Optimize(i); True(r.Feasible, r.Summary); Eq(100_000m, r.Items.Sum(x => x.QuantityL15)); True(Math.Abs(r.Items.Single(x => x.Tank == "T2").QuantityL15 - 50_000) < 10, "odnos nije pola-pola");
        True(r.Estimates.Single(e => e.Property == Sulphur).Value <= 10, "granica je probijena"); var limit = r.Binding.Single(); True(limit.Text.StartsWith(Sulphur) && Math.Abs(limit.Saving!.Value - 5_000) < 2, "vezujuća granica");
        // Predlog prolazi iste provere kao ručni nalog; odbijena roba i dalje traži razlog.
        var s = w.Get<BlendOrderService>(); var b = s.Save(0, r.Draft!); await ThrowsAsync(() => s.ApproveAsync(b.Id, V(b)), "obavezan razlog"); b = await s.ApproveAsync(b.Id, V(b, "dorada")); Eq(BlendStatus.Approved, b.Status);
        // Kada dobre robe nema dovoljno, kaže zašto i dokle se stiže.
        var no = a.Optimize(i with { Sources = new() { i.Sources![0] with { MaxL15 = 20_000 }, i.Sources[1] } }); True(!no.Feasible && no.Draft is null && no.Conflicts.Single().Contains("12.4"), string.Join("|", no.Conflicts));
        True(!a.Optimize(i with { Sources = new() { i.Sources[0] with { PricePer1000 = null } } }).Feasible, "izvor bez cene je ušao u račun");
    }

    [Fact(DisplayName = "predlog za robu van granica: količina dobre robe, ušteda samo kada ima cena, i nacrt koji prolazi račun")]
    public async Task Predlozi()
    {
        using var w = Priced(); var i = w.Get<BlendAdvisor>().Ideas().Single(); Eq(IdeaKind.Blend, i.Kind); True(i.Saving is null, "ušteda bez cena"); True(i.Estimates.Single(e => e.Property == Sulphur).State == EstimateState.Ok, "predlog nije u granicama");
        var v = await w.Get<BlendOrderService>().PreviewAsync(i.Draft!); True(v.Findings.All(f => f.Level != FindingLevel.Stop), string.Join("|", v.Findings.Select(f => f.Text)));
        var g = w.Get<GoodsConditionService>(); var eel = w.Tank("T10").MaterialId; g.Save(new GoodsProfile { MaterialId = eel, PricePer1000 = 500 }); g.Save(new GoodsProfile { MaterialId = w.Tank("T1").MaterialId, PricePer1000 = 800, DowngradeToMaterialId = eel });
        var ideas = w.Get<BlendAdvisor>().Ideas(); Eq(Booked(w, "T2") * 300 / 1000, ideas.Single(x => x.Kind == IdeaKind.Blend).Saving); True(ideas.Single(x => x.Kind == IdeaKind.Downgrade).Reason.StartsWith("Nije potvrđeno"), "potvrđeno bez granica");
        var f = w.Sp.GetServices<IFeature>().OfType<BlendingFeature>().Single(); True(f.Attention().Any(a => a.Code == "OFF_SPEC"), "nema u Traži pažnju");
        var tool = f.Tools().Single(); Eq("mesanje", tool.Name); var answer = tool.Run(default); True(answer.Rows.Count == 2 && answer.Rows.All(r => r.Count == answer.Head.Count), "tabela");
        foreach (var t in ideas.SelectMany(x => new[] { x.Text, x.Reason }).Concat(f.Attention().SelectMany(a => new[] { a.Text, a.Advice })).Concat(v.Findings.Select(x => x.Text)).Concat(v.Notes)) { var en = MessageCatalog.Translate(t, "en"); True(en != t, $"nema prevoda: {t}"); }
    }

    // ---------- Promena kvaliteta ----------
    [Fact(DisplayName = "promena kvaliteta u drugi rezervoar: količina prelazi u drugu robu kod istog vlasnika, a poništavanje vraća")]
    public void PromenaKvaliteta()
    {
        using var w = new TestWorld(); var s = w.Get<GoodsConversionService>(); var owner = Owner(w, "T2"); var t11 = w.Tank("T11"); t11.Commingled = true; var lots = Lots(w); var totals = Totals(w); int ed = w.Tank("T2").MaterialId, eel = t11.MaterialId;
        Throws<TmsException>(() => s.Request(new(ConversionKind.Downgrade, w.Tank("T2").Id, t11.Id, eel, owner, 1000, " ")), "Razlog");
        var c = s.Request(new(ConversionKind.Downgrade, w.Tank("T2").Id, t11.Id, eel, owner, 30_000, "sumpor")); Same(lots, Lots(w), "zahtev je proknjižen pre odobrenja");
        w.Clock.Now = w.Clock.Now.AddMinutes(1); c = s.Approve(c.Id, V(c)); var now = Totals(w); Eq(totals[(owner, ed)] - 30_000, now[(owner, ed)]); Eq(totals.GetValueOrDefault((owner, eel)) + 30_000, now[(owner, eel)]); Eq(totals.Values.Sum(), now.Values.Sum());
        True(!w.Get<QualityService>().TankState(t11).CanLoad, "točenje posle promene ne čeka uzorak"); w.Clock.Now = w.Clock.Now.AddMinutes(1); Lab(w, "T11", true, (Density, 830)); True(w.Get<QualityService>().TankState(t11).CanLoad, "uzorak nije otvorio točenje");
        foreach (var r in w.Get<OwnershipService>().Balance(w.Now.AddHours(-1), w.Now.AddMinutes(1))) Eq(r.Closing, r.Opening + r.Receipts + r.Returns - r.Dispatches + r.Ownership + r.Adjustments, $"promet {r.Owner} {r.Material}");
        c = s.Reverse(c.Id, V(c, "greška")); Same(lots, Lots(w), "poništavanje nije vratilo sublotove"); Throws<TmsException>(() => s.Approve(c.Id, V(c)), "već odlučeno");
    }

    [Fact(DisplayName = "promena kvaliteta na mestu: ceo rezervoar menja robu, ruka se odvezuje, a poništavanje vraća i robu i ruku")]
    public void PromenaNaMestu()
    {
        using var w = new TestWorld(); var s = w.Get<GoodsConversionService>(); var t = w.Tank("T1"); int ed = t.MaterialId, eel = w.Tank("T10").MaterialId; var lots = Lots(w); var totals = Totals(w); var q = Booked(w, "T1"); var arms = w.Store.Set<Arm>().ToList().Count(a => a.Tanks.Any(x => x.TankId == t.Id));
        Throws<TmsException>(() => s.Request(new(ConversionKind.Downgrade, t.Id, t.Id, eel, null, q - 1, "x")), "nije moguća");
        var c = s.Request(new(ConversionKind.Downgrade, t.Id, t.Id, eel, null, q, "x")); c = s.Approve(c.Id, V(c)); Eq(eel, t.MaterialId); Eq(q, Booked(w, "T1")); Eq(totals.Values.Sum(), Totals(w).Values.Sum());
        True(w.Store.Set<Sublot>().Where(x => x.TankId == t.Id && x.RemainingQuantity > 0).ToList().All(x => x.MaterialId == eel), "sublot je ostao stara roba"); Eq(0, w.Store.Set<Arm>().ToList().Count(a => a.Tanks.Any(x => x.TankId == t.Id)));
        c = s.Reverse(c.Id, V(c, "greška")); Eq(ed, t.MaterialId); Same(lots, Lots(w), "sublotovi"); Same(totals, Totals(w), "zbir"); Eq(arms, w.Store.Set<Arm>().ToList().Count(a => a.Tanks.Any(x => x.TankId == t.Id)));
    }

    // ---------- Promena robe i prethodni teret ----------
    [Fact(DisplayName = "promena robe: samo prazan rezervoar, svi koraci i potvrda; dotle je van rada")]
    public async Task PromenaRobe()
    {
        using var w = new TestWorld(); var s = w.Get<GoodsCompatibilityService>(); var t = w.Tank("T3"); var jet = w.Tank("T12").MaterialId; int ed = t.MaterialId;
        await ThrowsAsync(() => s.StartAsync(new(w.Tank("T1").Id, jet, null)), "još ima robe"); await ThrowsAsync(() => s.StartAsync(new(t.Id, jet, null)), "spojivost nije upisana");
        Throws<TmsException>(() => s.Save(new CompatibilityRule { PreviousMaterialId = ed, NextMaterialId = jet, Verdict = CompatibilityVerdict.AfterCleaning }), "korak");
        var rule = s.Save(new CompatibilityRule { PreviousMaterialId = ed, NextMaterialId = jet, Verdict = CompatibilityVerdict.AfterCleaning, Steps = new() { "Pranje", "Pregled" } });
        var c = (await s.StartAsync(new(t.Id, jet, null))).Changeover; True(!t.InService && !w.Get<QualityService>().TankState(t).CanLoad, "rezervoar je ostao u radu");
        c = s.Step(c.Id, new(0, true, c.Version)).Changeover; Throws<TmsException>(() => s.Finish(c.Id, new("P-1", "Firma", null, c.Version)), "svi koraci"); c = s.Step(c.Id, new(1, true, c.Version)).Changeover;
        Throws<TmsException>(() => s.Finish(c.Id, new(null, null, null, c.Version)), "Broj potvrde"); s.Finish(c.Id, new("P-1", "Firma", null, c.Version)); Eq(jet, t.MaterialId); True(t.InService, "nije vraćen u rad");
        rule.Verdict = CompatibilityVerdict.Forbidden; rule.PreviousMaterialId = ed; await ThrowsAsync(() => s.StartAsync(new(w.Tank("T4").Id, jet, "x")), "ne sme posle");
        Eq("M-ED", w.Store.Find<Material>(s.LastGoods(w.Tank("T1").Id)[0].MaterialId)!.Code);
    }

    [Fact(DisplayName = "prethodni teret: podrazumevano isključen; kada je uključen traži poznat teret, spojivost i potvrdu")]
    public void PrethodniTeret()
    {
        using var w = new TestWorld(); var s = w.Get<GoodsCompatibilityService>(); var unit = w.Store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1001"); var v = w.Store.Set<Vehicle>().First(x => x.TruckId == unit.Id || x.TrailerId == unit.Id || x.SemiTrailerId == unit.Id);
        var tank = new int?[] { v.TruckId, v.TrailerId, v.SemiTrailerId }.Where(x => x != null).Select(x => w.Store.Find<TransportUnit>(x!.Value)!).First(u => u.Compartments.Any(c => c.Number == 1));
        var p = w.Store.Set<Product>().First(x => x.Components.Any(c => !c.IsAdditive && c.MaterialId == w.Tank("T1").MaterialId)); int ed = CargoGate.MainMaterial(p)!.Value, bmb = w.Tank("T6").MaterialId; var ship = w.Store.Add(new Shipment { Number = "PROBA-1", VehicleId = v.Id, Segments = { new Segment { Number = 1, CompartmentNo = 1, ProductId = p.Id } } });
        foreach (var old in w.Store.Set<Transaction>().ToList()) old.Reversed = true;
        void Ensure() => CargoGate.Ensure(w.Store, ship, ship.Segments[0], p); Ensure();      // isključeno: ništa ne zaustavlja
        w.Get<BlendKit>().Save(new BlendSettings { PreviousCargoCheck = true }); Throws<TmsException>(Ensure, "nije poznat");
        s.Declare(new CargoDeclaration { UnitId = tank.Id, CompartmentNo = 1, MaterialId = bmb }); Throws<TmsException>(Ensure, "spojivost nije upisana");
        s.Save(new CompatibilityRule { PreviousMaterialId = bmb, NextMaterialId = ed, Scope = CompatibilityScope.Compartment, Verdict = CompatibilityVerdict.AfterCleaning, Steps = new() { "Pranje" } }); Throws<TmsException>(Ensure, "potvrda o čišćenju");
        w.Clock.Now = w.Clock.Now.AddMinutes(1); s.Declare(new CargoDeclaration { UnitId = tank.Id, CompartmentNo = 1, MaterialId = bmb, CleaningCertificate = "C-7", CleanedUtc = w.Now }); Ensure();
        w.Clock.Now = w.Clock.Now.AddMinutes(1); w.Store.Add(new Transaction { Reference = "X", ShipmentId = ship.Id, SegmentNumber = 1, Direction = TransactionDirection.Dispatch, ProductId = w.Store.Set<Product>().First(x => x.Components.Any(c => c.MaterialId == bmb)).Id, NetVolumeL15 = 100, StartedUtc = w.Now, EndedUtc = w.Now });
        Throws<TmsException>(Ensure, "potvrda o čišćenju"); Eq("PROBA-1", s.Shipment("PROBA-1").Single().Last!.Source);
    }

    // ---------- Osobine, linija, isparenja ----------
    [Fact(DisplayName = "osobine robe: temperatura i pritisak van unetih granica daju upozorenje, a prazan rezervoar ne")]
    public void Osobine()
    {
        using var w = new TestWorld(); var s = w.Get<GoodsConditionService>(); var t = w.Tank("T12"); Throws<TmsException>(() => s.Save(new GoodsProfile { MaterialId = t.MaterialId, UnNumber = "18" }), "četiri cifre");
        var p = s.Save(new GoodsProfile { MaterialId = t.MaterialId, UnNumber = "UN 1863", PackingGroup = "iii", MaxTemperatureC = 30, MaxPressureBar = 1.5m, NitrogenRequired = true }); Eq("1863", p.UnNumber); Eq("III", p.PackingGroup);
        w.Clock.Now = w.Clock.Now.AddMinutes(1); s.Record(new TankConditionReading { TankId = t.Id, TemperatureC = 35, PressureBar = 1.8m, NitrogenOn = false }); var row = s.Overview().Single(r => r.TankId == t.Id); Eq(3, row.Warnings.Count);
        foreach (var x in row.Warnings) True(MessageCatalog.Translate(x, "en") != x, $"nema prevoda: {x}");
        True(w.Sp.GetServices<IFeature>().OfType<BlendingFeature>().Single().Attention().Count(a => a.Code == "GOODS_CONDITION") == 3, "nema u Traži pažnju");
        foreach (var lot in w.Store.Set<Sublot>().Where(x => x.TankId == t.Id).ToList()) lot.RemainingQuantity = 0; Eq(0, s.Overview().Single(r => r.TankId == t.Id).Warnings.Count);
    }

    [Fact(DisplayName = "mešanje na liniji: očitani odnos se poredi sa recepturom, procena iz gustine ne proglašava grešku")]
    public void Linija()
    {
        using var w = new TestWorld(); var s = w.Get<LineBlendService>(); int ed = w.Tank("T1").MaterialId, fame = w.Tank("T13").MaterialId; Material d = w.Store.Find<Material>(ed)!, f = w.Store.Find<Material>(fame)!; d.Density15 = 830; f.Density15 = 880;
        var p = w.Store.Add(new Product { Name = "B7", Components = { new() { MaterialId = ed, Percent = 93 }, new() { MaterialId = fame, Percent = 6 } } }); True(s.Recipes().Single(r => r.ProductId == p.Id).Findings.Any(x => x.Text.Contains("99 %")), "zbir 99 %"); p.Components[1].Percent = 7;
        var t = w.Store.Add(new Transaction { Reference = "L1", ShipmentId = w.Store.Set<Shipment>().First().Id, Direction = TransactionDirection.Dispatch, ProductId = p.Id, NetVolumeL15 = 10_000, MassKg = 8_350, StartedUtc = w.Now, EndedUtc = w.Now }); var lots = Lots(w);
        w.Get<BlendKit>().Save(new BlendSettings { LineShareTolerance = 1 }); LineRow Row() => s.Loadings(w.Now.AddHours(-1), w.Now.AddHours(1)).Single(r => r.TransactionId == t.Id);
        Eq(10m, Row().Shares[1].Actual); True(!Row().Measured && Row().Outside is null && Row().Note.StartsWith("Procena"), "procena je ocenjena kao merenje");
        Throws<TmsException>(() => s.Record(t.Id, new(new() { new() { MaterialId = ed, MeasuredL = 1 } }, null)), "svaku komponentu"); var r = s.Record(t.Id, new(new() { new() { MaterialId = ed, MeasuredL = 9_100 }, new() { MaterialId = fame, MeasuredL = 900 } }, null)); Eq(2m, r.Shares[1].Deviation); Eq(true, r.Outside); Same(lots, Lots(w), "poređenje je nešto preknjižilo");
    }

    [Fact(DisplayName = "isparenja: procena po unetim koeficijentima, vraćanje samo dok jedinica radi, i napomena da nije zvanično")]
    public void Isparenja()
    {
        using var w = new TestWorld(); var s = w.Get<VapourService>(); var t = w.Tank("T6"); var day = DateOnly.FromDateTime(w.Now); var p = w.Store.Set<Product>().First(x => x.Components.Any(c => c.MaterialId == t.MaterialId));
        s.Save(new VapourFactor { MaterialId = t.MaterialId, LoadingGPerM3 = 100, RecoveryPercent = 90, Source = "primer" }); Throws<TmsException>(() => s.Save(new VapourFactor { MaterialId = w.Tank("T1").MaterialId }), "Odakle");
        foreach (var hour in new[] { 2, 6 }) w.Store.Add(new Transaction { Reference = $"V{hour}", ShipmentId = w.Store.Set<Shipment>().First().Id, Direction = TransactionDirection.Dispatch, ProductId = p.Id, NetVolumeL15 = 10_000, StartedUtc = w.Now.Date.AddHours(hour), EndedUtc = w.Now.Date.AddHours(hour), Draws = { new SublotDraw { SublotId = w.Store.Set<Sublot>().First(x => x.TankId == t.Id).Id, TankId = t.Id, MaterialId = t.MaterialId, Quantity = 10_000 } } });
        s.Save(new VapourRun { Unit = "VRU 1", State = VapourUnitState.Running, FromUtc = w.Now.Date.AddHours(1), RecoveredL = 12 }); s.Save(new VapourRun { Unit = "VRU 1", State = VapourUnitState.Fault, FromUtc = w.Now.Date.AddHours(4) });
        Throws<TmsException>(() => s.Save(new VapourRun { Unit = "VRU 1", State = VapourUnitState.Running, FromUtc = w.Now.Date.AddHours(2), ToUtc = w.Now.Date.AddHours(3) }), "već postoji");
        var r = s.Report(day, day); var row = r.Rows.Single(); Eq(20_000m, row.LoadedL); Eq(2m, row.EmittedKg); Eq(0.9m, row.RecoveredKg); Eq(1.1m, row.RemainingKg); Eq(3m, r.Units.Single().RunningHours); Eq(4m, r.Units.Single().FaultHours); Eq(12m, r.Units.Single().RecoveredL);
        True(r.Notes.Any(n => n.Contains("ne zvaničan obračun")), "nema napomene"); foreach (var n in r.Notes) True(MessageCatalog.Translate(n, "en") != n, $"nema prevoda: {n}");
    }

    [Fact(DisplayName = "rute mešanja: čitanje radi, tekst servisa stiže na engleskom, a izmena traži pravo i verziju")]
    public async Task Rute()
    {
        using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (k, v) in new Dictionary<string, string> { ["Persistence:Provider"] = "Memory", ["Persistence:SnapshotFile"] = "", ["Seed:Demo"] = "true", ["Integration:Mode"] = "Simulation", ["Security:InitialAdminPassword"] = "Probna-Lozinka-Testa-2026", ["Security:ApiKeys:0:Name"] = "citanje", ["Security:ApiKeys:0:Key"] = "kljuc-za-citanje-u-testu", ["Security:ApiKeys:0:Permissions:0"] = "queue.manage", ["Security:ApiKeys:1:Name"] = "mesanje", ["Security:ApiKeys:1:Key"] = "kljuc-za-mesanje-u-testu", ["Security:ApiKeys:1:Permissions:0"] = BlendingFeature.Manage }) b.UseSetting(k, v);
        });
        HttpClient Client(string key) { var c = service.CreateClient(); c.DefaultRequestHeaders.Add("X-Api-Key", key); c.DefaultRequestHeaders.Add("Accept-Language", "en"); return c; }
        var read = Client("kljuc-za-citanje-u-testu"); var write = Client("kljuc-za-mesanje-u-testu");
        foreach (var path in new[] { "settings", "orders", "ideas", "rules", "formulas", "conversions", "compatibility", "changeovers", "cargo", "profiles", "conditions", "line/recipes", "line/loadings?from=2026-01-01&to=2026-01-02", "vapour/factors", "vapour/runs", "vapour/report?from=2026-01-01&to=2026-01-02" })
            Eq(HttpStatusCode.OK, (await read.GetAsync($"/api/blending/{path}")).StatusCode, path);
        using (var scope = service.Services.CreateScope())
        {
            var tanks = scope.ServiceProvider.GetRequiredService<ITmsStore>().Set<Tank>().ToList(); var owner = scope.ServiceProvider.GetRequiredService<ITmsStore>().Set<Sublot>().First(s => s.TankId == tanks.First(t => t.Name == "T1").Id).OwnerId;
            var input = new { tankId = tanks.First(t => t.Name == "T3").Id, components = new[] { new { sourceTankId = tanks.First(t => t.Name == "T1").Id, ownerId = owner, plannedL15 = 1000 } } };
            Eq(HttpStatusCode.Forbidden, (await read.PostAsJsonAsync("/api/blending/orders", input)).StatusCode); var made = await write.PostAsJsonAsync("/api/blending/orders", input); Eq(HttpStatusCode.OK, made.StatusCode);
            var id = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32(); var view = JsonDocument.Parse(await (await read.GetAsync($"/api/blending/orders/{id}")).Content.ReadAsStringAsync()).RootElement;
            True(view.GetProperty("notes")[0].GetString()!.StartsWith("The calculation is not a laboratory result"), "napomena nije prevedena"); Eq(HttpStatusCode.Forbidden, (await write.PostAsJsonAsync($"/api/blending/orders/{id}/approve", new { version = 0 })).StatusCode);
            True((int)(await write.PutAsJsonAsync($"/api/blending/orders/{id}", input)).StatusCode >= 400, "izmena bez verzije je prošla");
        }
    }
}
