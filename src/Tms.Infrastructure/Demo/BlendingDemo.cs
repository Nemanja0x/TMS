using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkciju: mešanje i druge vrste robe. Svi brojevi su primeri, a ne granice iz propisa.</summary>
internal static class BlendingDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        string X(string sr, string en) => language == "sr" ? sr : en;
        var store = sp.GetRequiredService<ITmsStore>(); var example = X("Primer za prikaz; upišite svoje vrednosti.", "Example for the demo; enter your own values.");
        Tank T(string name) => store.Set<Tank>().First(t => t.Name == name);
        int diesel = T("T1").MaterialId, petrol = T("T6").MaterialId, heating = T("T10").MaterialId, jet = T("T12").MaterialId, fame = T("T13").MaterialId, ethanol = T("T14").MaterialId;

        sp.GetRequiredService<BlendKit>().Save(new BlendSettings { LineShareTolerance = 1, AdditiveTolerancePercent = 15 });
        var quality = sp.GetRequiredService<BlendQualityService>();
        quality.Save(new BlendFormula { MaterialId = diesel, Parts = new() { new() { MaterialId = fame, MaxPercent = 7 } }, Note = example });
        quality.Save(new BlendFormula { MaterialId = petrol, Parts = new() { new() { MaterialId = ethanol, MaxPercent = 5 } }, Note = example });

        var goods = sp.GetRequiredService<GoodsConditionService>();
        goods.Save(new GoodsProfile { MaterialId = diesel, UnNumber = "1202", HazardClass = "3", PackingGroup = "III", PricePer1000 = 720, DowngradeToMaterialId = heating, Note = example });
        goods.Save(new GoodsProfile { MaterialId = petrol, UnNumber = "1203", HazardClass = "3", PackingGroup = "II", PricePer1000 = 760, Note = example });
        goods.Save(new GoodsProfile { MaterialId = heating, PricePer1000 = 610, Note = example });
        goods.Save(new GoodsProfile { MaterialId = fame, MinTemperatureC = 5, PricePer1000 = 1050, Note = example });

        var fit = sp.GetRequiredService<GoodsCompatibilityService>();
        fit.Save(new CompatibilityRule { PreviousMaterialId = petrol, NextMaterialId = diesel, Verdict = CompatibilityVerdict.AfterCleaning, Steps = new() { X("Isprazniti i izduvati", "Drain and vent"), X("Oprati", "Wash"), X("Pregledati i izdati potvrdu", "Inspect and issue a certificate") }, Note = example });
        fit.Save(new CompatibilityRule { PreviousMaterialId = diesel, NextMaterialId = heating, Verdict = CompatibilityVerdict.Allowed, Note = example });
        fit.Save(new CompatibilityRule { PreviousMaterialId = fame, NextMaterialId = jet, Verdict = CompatibilityVerdict.Forbidden, Note = example });

        var vapour = sp.GetRequiredService<VapourService>(); var now = sp.GetRequiredService<Journal>().Now;
        vapour.Save(new VapourFactor { MaterialId = petrol, LoadingGPerM3 = 100, ReceiptGPerM3 = 80, StandingGPerDay = 500, RecoveryPercent = 90, Source = example });
        vapour.Save(new VapourRun { Unit = X("Jedinica 1", "Unit 1"), State = VapourUnitState.Running, FromUtc = now.AddDays(-3) });

        // Jedan nacrt: roba iz T2 sa malo previše sumpora i dovoljno čiste robe iz T1, da se vidi provera i račun.
        var t2 = T("T2"); var clean = T("T1"); var owner = store.Set<Sublot>().Where(s => s.TankId == t2.Id && !s.Closed).OrderByDescending(s => s.RemainingQuantity).First().OwnerId; var good = store.Set<Sublot>().Where(s => s.TankId == clean.Id && !s.Closed).ToList().OrderByDescending(s => s.RemainingQuantity).First().OwnerId;
        sp.GetRequiredService<BlendOrderService>().Save(0, new BlendInput(T("T3").Id, new() { new(t2.Id, owner, 100_000), new(clean.Id, good, 200_000) }, 90, X("Dorada robe iz T2", "Reworking the product from T2")));
    }
}
