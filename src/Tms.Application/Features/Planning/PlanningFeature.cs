using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain.Planning;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Funkcija: planiranje unapred.</summary>
public sealed class PlanningFeature : IFeature
{
    public const string Manage = "planning.manage", Screen = "/plan";
    public static readonly (string Key, string Description)[] Permissions = { (Manage, "Planiranje: podešavanja, proračun i prihvatanje plana dana") };

    public static void Register(IServiceCollection services) => services.AddSingleton<PlanningClock>().AddScoped<PlanBuilder>().AddScoped<DayPlanner>().AddScoped<PlanningService>().AddScoped<IFeature, PlanningFeature>();

    private readonly PlanningService _plans; private readonly TerminalService _terminal; private readonly Journal _journal;
    public PlanningFeature(PlanningService plans, TerminalService terminal, Journal journal) { _plans = plans; _terminal = terminal; _journal = journal; }

    public Task TickAsync(CancellationToken ct = default) { _plans.Tick(); return Task.CompletedTask; }

    /// <summary>Plan stariji od dana se ne koristi: bolje bez upozorenja nego sa jučerašnjim.</summary>
    private PlanResult? Fresh() => _plans.Current() is { } p && p.NowUtc > _journal.Now.AddDays(-1) ? p : null;

    public IEnumerable<AttentionItem> Attention()
    {
        if (Fresh() is not { } plan) yield break; var now = _journal.Now; var today = plan.Days[0];
        foreach (var i in plan.Issues)
        {
            if (i.Kind is PlanIssueKind.StockOut or PlanIssueKind.StockLow)
            {
                var order = plan.Goods.First(g => g.MaterialId == i.MaterialId).Order; var soon = i.Kind == PlanIssueKind.StockOut && i.AtUtc < now.AddDays(2); var due = order?.LatestDay <= today.AddDays(1);
                if (soon || due || i.AtUtc < now.AddDays(7)) yield return new(soon ? AttentionLevel.Now : due ? AttentionLevel.Today : AttentionLevel.Soon, "planning-stock", i.Text, i.Advice, Screen);
            }
            else if (i.Kind == PlanIssueKind.NoRoom && i.AtUtc < now.AddDays(14)) yield return new(i.AtUtc < now.AddDays(3) ? AttentionLevel.Today : AttentionLevel.Soon, "planning-room", i.Text, i.Advice, "/plan?strana=linija");
        }
    }

    public IEnumerable<FeatureTool> Tools()
    {
        yield return new("prognoza", "Prognoza otpreme po robi za naredne dane, sa rasponom, objašnjenjem i danom kada robe nestaje.", new[] { ("roba", "string", "Naziv robe ili deo naziva; prazno: sve robe.", false) }, Forecast, new[] { "prognoz", "ponesta", "ponestane", "nestaje", "forecast", "run out", "running out" });
        yield return new("plan", "Predlog plana dana: šta uraditi, zašto i šta se time štedi.", Array.Empty<(string, string, string, bool)>(), _ => DayPlan(), new[] { "plan dana", "plan za danas", "plan za sutra", "dnevni plan", " je plan ", "pokazi plan", "day plan", "plan for today", "plan of the day" });
    }

    private static string N(decimal v) => Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture);
    private string T(DateTime? utc) => utc is { } at ? _terminal.ToLocal(at).ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture) : "-";
    private static string D(DateOnly? d) => d?.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture) ?? "-";
    private ToolAnswer Forecast(JsonElement input)
    {
        var plan = Fresh(); var note = plan is null ? "Plan još nije izračunat." : "Račun je po pravilima iz istorije otpreme, bez AI modela."; var goods = plan?.Goods ?? new(); var wanted = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("roba", out var r) && r.ValueKind == JsonValueKind.String ? NameMatcher.Plain(r.GetString() ?? "").Trim() : "";
        if (wanted.Length > 0) goods = goods.Where(g => NameMatcher.Plain(g.Name).Contains(wanted, StringComparison.Ordinal)).ToList();
        if (goods.Count == 1 && wanted.Length > 0)
            return new($"Prognoza otpreme: {goods[0].Name}", Screen, new() { "Dan", "Očekivano L", "Najmanje L", "Najviše L", "Zakazano L", "Zaliha na kraju dana L" }, goods[0].Days.Take(14).Select(d => new List<string> { D(d.Day), N(d.Expected), N(d.Low), N(d.High), N(d.Known), N(d.CloseL) }).ToList()) { Note = string.Join("; ", goods[0].Explanation) };
        return new("Prognoza otpreme", Screen, new() { "Roba", "Zaliha L", "Danas L", "Sledećih 7 dana L", "Robe nestaje", "Naručiti najkasnije", "Predložena količina L" },
            goods.Select(g => new List<string> { g.Name, N(g.StockL), N(g.Days[0].Expected), N(g.Days.Take(7).Sum(d => d.Expected)), T(g.OutUtc), D(g.Order?.LatestDay), g.Order is null ? "-" : N(g.Order.QuantityL) }).ToList()) { Note = note };
    }
    private ToolAnswer DayPlan()
    {
        var plan = _plans.Today();
        return new("Plan dana", "/plan?strana=dan", new() { "Do kada", "Predlog", "Razlog", "Ušteda", "Odluka" }, (plan?.Tasks ?? new()).Select(t => new List<string> { T(t.DueUtc), t.Text, t.Reason, t.Saving, t.Status switch { Domain.PlanTaskStatus.Accepted => "Prihvaćeno", Domain.PlanTaskStatus.Rejected => "Odbijeno", _ => "Čeka odluku" } }).ToList())
        { Note = plan is null ? "Plan još nije izračunat." : "Predlog je napravljen po pravilima. Svaku stavku prihvata čovek." };
    }
}
