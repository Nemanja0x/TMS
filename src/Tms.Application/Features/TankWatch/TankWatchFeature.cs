using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Funkcija: nadzor rezervoara i alarmi.</summary>
public sealed class TankWatchFeature : IFeature
{
    public const string Operate = "tankwatch.operate", Manage = "tankwatch.manage", Route = "/nadzor";
    public static readonly (string Key, string Description)[] Permissions =
    {
        (Operate, "Potvrda i utišavanje alarma rezervoara"),
        (Manage, "Granice, podešavanja i probe zaštite rezervoara")
    };

    public static void Register(IServiceCollection services) =>
        services.AddScoped<IFeature, TankWatchFeature>().AddScoped<TankWatchService>().AddScoped<TankWatchBook>().AddSingleton<TankWatchState>();

    private readonly TankWatchService _watch; private readonly TankWatchBook _book;
    public TankWatchFeature(TankWatchService watch, TankWatchBook book) { _watch = watch; _book = book; }

    public Task TickAsync(CancellationToken ct = default) => _watch.TickAsync(ct);

    public IEnumerable<AttentionItem> Attention()
    {
        foreach (var e in _watch.Events().Where(e => e.Waiting))
            yield return new(e.Priority <= AlarmPriority.High ? AttentionLevel.Now : e.Priority == AlarmPriority.Medium ? AttentionLevel.Today : AttentionLevel.Soon, "tank-alarm", e.Title, e.Checks.FirstOrDefault() ?? "Potvrdite alarm i upišite šta je preduzeto.", Route);
        foreach (var f in _watch.Fits().Where(f => f.OverL > 0))
            yield return new(f.Running ? AttentionLevel.Now : AttentionLevel.Today, "tank-fit", TankWatchText.Fit(f), "Izaberite drugi rezervoar, podelite količinu ili pre prijema oslobodite prostor.", Route);
        foreach (var t in _book.TestStates().Where(t => t.State is OverfillTestState.Failed or OverfillTestState.Overdue or OverfillTestState.DueSoon))
            yield return new(t.State == OverfillTestState.Failed ? AttentionLevel.Now : t.State == OverfillTestState.Overdue ? AttentionLevel.Today : AttentionLevel.Soon, "overfill-test", TankWatchText.Test(t), "Dogovorite probu sa održavanjem i upišite rezultat.", Route + "?strana=probe");
    }

    public IEnumerable<FeatureTool> Tools()
    {
        yield return new("alarmi", "Alarmi rezervoara koji traju ili nisu potvrđeni, spojeni u događaje, sa verovatnim uzrokom i prvom proverom. Računa se po pravilima iz merenja.",
            new[] { ("rezervoar", "string", "Naziv rezervoara", false) }, Alarms, new[] { "alarm" });
    }

    private ToolAnswer Alarms(JsonElement input)
    {
        var tank = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("rezervoar", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var rows = _watch.Events().Where(e => tank.Length == 0 || e.Alarms.Any(a => a.Tank.Equals(tank, StringComparison.OrdinalIgnoreCase))).Take(ToolAnswer.MaxRows)
            .Select(e => new List<string> { e.Title, TankWatchText.Priority(e.Priority), e.SinceUtc.ToString("yyyy-MM-dd HH:mm") + " UTC", e.Waiting ? "čeka potvrdu" : "potvrđeno", e.Cause, e.Checks.FirstOrDefault() ?? "" }).ToList();
        return new("Alarmi rezervoara", Route, new() { "Događaj", "Hitnost alarma", "Početak", "Potvrda", "Verovatan uzrok", "Prvo proveriti" }, rows)
        { Note = rows.Count == 0 ? "Nema alarma koji traju ni alarma bez potvrde." : "Uzrok je procena po pravilima. Zaštita rezervoara je u automatici, a ne u TMS-u." };
    }
}
