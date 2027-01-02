using Tms.Application;
using Tms.Domain;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Mesta na kojima se sreću funkcije koje jedna za drugu ne znaju: nadzor rezervoara, održavanje i mešanje.</summary>
public class CrossFeatureTests
{
    [Theory(DisplayName = "promena robe i održavanje: rezervoar se vraća u rad tek kada završe i jedno i drugo, bilo kojim redom")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PromenaRobeIOdrzavanje(bool orderFirst, bool orderEndsFirst)
    {
        using var w = new TestWorld(); var closures = w.Get<ClosureService>(); var goods = w.Get<GoodsCompatibilityService>(); var t = w.Tank("T3"); var jet = w.Tank("T12").MaterialId; True(t.InService);
        void Close() => closures.Close(ClosureSource.WorkOrder, 1, "RN-1", new[] { new WorkPlace { Kind = PlaceKind.Tank, PlaceId = t.Id } });
        if (orderFirst) Close();
        var c = (await goods.StartAsync(new(t.Id, jet, "proba"))).Changeover;
        if (!orderFirst) Close();
        void Finish() { for (var i = 0; i < c.Steps.Count; i++) c = goods.Step(c.Id, new(i, true, c.Version)).Changeover; goods.Finish(c.Id, new("P-1", "Firma", null, c.Version)); }
        if (orderEndsFirst) await closures.ReleaseAsync(ClosureSource.WorkOrder, 1); else Finish();
        closures.Tick(); False(t.InService, "rezervoar je vraćen dok druga radnja traje");
        if (orderEndsFirst) Finish(); else await closures.ReleaseAsync(ClosureSource.WorkOrder, 1);
        closures.Tick(); True(t.InService, "rezervoar nije vraćen kada je sve završeno"); Equal(jet, t.MaterialId);
    }

    [Fact(DisplayName = "mešanje ne počinje u rezervoaru sa kritičnim alarmom kada je zabrana uključena")]
    public async Task MesanjeIAlarm()
    {
        using var w = new TestWorld(); var s = w.Get<BlendOrderService>(); var t1 = w.Tank("T1"); var t3 = w.Tank("T3"); var owner = w.Store.Set<Sublot>().First(x => x.TankId == t1.Id && x.Active && !x.Closed).OwnerId;
        var b = s.Save(0, new BlendInput(t3.Id, new() { new(t1.Id, owner, 10_000) }, 30));
        w.Store.Add(new TankAlarm { TankId = t3.Id, Kind = TankAlarmKind.Critical }); DoesNotContain(await s.CheckAsync(b), f => f.Text.Contains("kritičnom stanju"));
        var book = w.Get<TankWatchBook>(); var settings = book.Settings(); settings.BlockCritical = true; book.SaveSettings(settings);
        Contains(await s.CheckAsync(b), f => f.Level == FindingLevel.Stop && f.Text.Contains("kritičnom stanju"));
    }
}
