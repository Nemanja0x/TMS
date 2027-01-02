using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Kada je mešanje poslednji put gledalo laboratorijske rezultate; jedan po servisu.</summary>
public sealed class BlendClock { public DateTime Last; }

/// <summary>Funkcija: mešanje i druge vrste robe.</summary>
public sealed class BlendingFeature : IFeature
{
    public const string Manage = "blending.manage", Approve = "blending.approve";
    public static readonly (string Key, string Description)[] Permissions =
    {
        (Manage, "Mešanje: nalozi, očitavanja, promena robe u rezervoaru i pravila"),
        (Approve, "Mešanje: odobravanje naloga i promene kvaliteta robe")
    };
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<BlendClock>();
        services.AddScoped<BlendKit>().AddScoped<GoodsBooking>().AddScoped<BlendQualityService>().AddScoped<BlendOrderService>().AddScoped<BlendAdvisor>().AddScoped<GoodsConversionService>()
            .AddScoped<GoodsCompatibilityService>().AddScoped<GoodsConditionService>().AddScoped<LineBlendService>().AddScoped<VapourService>().AddScoped<IFeature, BlendingFeature>();
    }

    private readonly BlendKit _kit; private readonly BlendOrderService _orders; private readonly BlendAdvisor _advisor; private readonly GoodsConditionService _conditions; private readonly LineBlendService _line; private readonly BlendClock _clock;
    public BlendingFeature(BlendKit kit, BlendOrderService orders, BlendAdvisor advisor, GoodsConditionService conditions, LineBlendService line, BlendClock clock) { _kit = kit; _orders = orders; _advisor = advisor; _conditions = conditions; _line = line; _clock = clock; }

    private const string Route = "/mesanje";
    public IEnumerable<AttentionItem> Attention()
    {
        var store = _kit.Store; var now = _kit.Journal.Now;
        foreach (var b in store.Set<BlendOrder>().Where(b => b.Status == BlendStatus.Mixing || b.Status == BlendStatus.AwaitingSample).ToList())
            if (b.Status == BlendStatus.AwaitingSample) yield return new(AttentionLevel.Today, "BLEND_SAMPLE", $"Mešavina {b.Number} u rezervoaru {_kit.Dir.Name<Tank>(b.TankId)} čeka uzorak.", "Uzmite uzorak i unesite rezultat; dotle se iz rezervoara ne toči.", $"{Route}?strana=nalozi");
            else if (b.PumpedUtc!.Value.AddMinutes(b.MixingMinutes) <= now) yield return new(AttentionLevel.Today, "BLEND_MIXED", $"Mešanje {b.Number} je trajalo koliko je zadato.", "Završite mešanje i uzmite uzorak.", $"{Route}?strana=nalozi");
        foreach (var c in store.Set<GoodsConversion>().Where(c => c.Status == ConversionStatus.Requested).ToList()) yield return new(AttentionLevel.Today, "GOODS_CONVERSION", $"Promena kvaliteta {c.Number} čeka odobrenje.", "Proverite razlog i ispitivanje, pa odobrite ili odbijte.", $"{Route}?strana=kvalitet");
        foreach (var c in store.Set<TankChangeover>().Where(c => c.Status == ChangeoverStatus.Open).ToList()) yield return new(AttentionLevel.Soon, "TANK_CHANGEOVER", $"U rezervoaru {_kit.Dir.Name<Tank>(c.TankId)} je u toku promena robe {c.Number}.", "Potvrdite korake čišćenja i unesite potvrdu.", $"{Route}?strana=promena");
        foreach (var r in _conditions.Overview()) foreach (var w in r.Warnings) yield return new(AttentionLevel.Now, "GOODS_CONDITION", $"Stanje robe u rezervoaru {r.Tank}: {w}", "Proverite rezervoar i robu na licu mesta. TMS ne upravlja opremom.", $"{Route}?strana=osobine");
        foreach (var g in _advisor.Ideas().GroupBy(i => i.TankId).Select(g => g.First())) yield return new(AttentionLevel.Today, "OFF_SPEC", $"Roba u rezervoaru {g.Tank} nije u granicama: {g.Problem}.", g.Text, $"{Route}?strana=predlozi");
        if (_line.Loadings(now.AddDays(-1), now).Count(l => l.Outside == true) is > 0 and var n) yield return new(AttentionLevel.Today, "LINE_BLEND", $"Mešanje na liniji je u poslednja 24 sata odstupilo na {n} točenja.", "Uporedite recepturu i očitavanje, pa proverite merila i dozator.", $"{Route}?strana=linija");
        foreach (var r in store.Set<VapourRun>().Where(r => r.State == VapourUnitState.Fault && r.ToUtc == null).ToList()) yield return new(AttentionLevel.Today, "VAPOUR_UNIT", $"Jedinica za vraćanje para {r.Unit} je u kvaru.", "Upišite kada ponovo radi; dotle se vraćanje para ne računa.", $"{Route}?strana=isparenja");
    }

    public IEnumerable<FeatureTool> Tools()
    {
        yield return new("mesanje", "Nalozi za mešanje u rezervoaru koji su u toku i predlozi šta uraditi sa robom van granica kvaliteta.", Array.Empty<(string, string, string, bool)>(), _ =>
        {
            var rows = new List<List<string>>();
            foreach (var b in _orders.List().Where(b => b.Status is not (BlendStatus.Released or BlendStatus.Cancelled))) rows.Add(new() { _kit.Dir.Name<Tank>(b.TankId), b.Number, BlendOrderService.StatusText(b.Status), $"{BlendKit.N(b.Components.Sum(c => c.ActualL15 ?? c.PlannedL15))} L" });
            foreach (var i in _advisor.Ideas()) rows.Add(new() { i.Tank, i.Problem, i.Text, i.Saving is { } s ? $"{s:0.00} {i.Currency}" : "-" });
            return new ToolAnswer("Mešanje i roba van granica", Route, new() { "Rezervoar", "Nalog ili problem", "Stanje ili predlog", "Količina ili ušteda" }, rows) { Note = "Predlozi su račun po pravilima, bez AI modela, i nisu rezultat laboratorije." };
        }, new[] { "mesan", "mesavin", "blend", "van granic", "off-spec", "degradac" });
    }

    public Task TickAsync(CancellationToken ct = default)
    {
        var now = _kit.Journal.Now; if (now >= _clock.Last && now - _clock.Last < TimeSpan.FromSeconds(5)) return Task.CompletedTask;
        _clock.Last = now; _orders.ReleasePassed();
        return Task.CompletedTask;
    }
}
