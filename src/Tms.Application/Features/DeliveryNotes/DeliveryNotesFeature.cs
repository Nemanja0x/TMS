using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public class DeliveryNoteClock { public DateTime? NextUtc { get; set; } public DateTime? NextNoticeUtc { get; set; } }

/// <summary>Funkcija: elektronske otpremnice i akcizne poruke.</summary>
public sealed class DeliveryNotesFeature : IFeature
{
    /// <summary>Radnje traže postojeće pravo „propisi“ (compliance.manage), pa nova prava nisu potrebna.</summary>
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddSingleton<DeliveryNoteClock>().AddScoped<DeliveryNoteService>().AddScoped<EmcsService>().AddScoped<IFeature, DeliveryNotesFeature>();

    private readonly DeliveryNoteService _notes; private readonly ITmsStore _store; private readonly Journal _journal; private readonly DeliveryNoteClock _clock;
    public DeliveryNotesFeature(DeliveryNoteService notes, ITmsStore store, Journal journal, DeliveryNoteClock clock) { _notes = notes; _store = store; _journal = journal; _clock = clock; }

    public IEnumerable<AttentionItem> Attention() => _notes.Attention();
    public string? ExitBlock(Shipment shipment) => _notes.ExitBlock(shipment);
    public Task TickAsync(CancellationToken ct = default)
    {
        var now = _journal.Now; if (now < (_clock.NextUtc ?? now)) return Task.CompletedTask; _clock.NextUtc = now.AddSeconds(10);
        var notices = now >= (_clock.NextNoticeUtc ?? now); if (notices) _clock.NextNoticeUtc = now.AddHours(1); _notes.Sweep(notices); return Task.CompletedTask;
    }
    public IEnumerable<FeatureTool> Tools() => new[] { new FeatureTool("otpremnice", "Elektronske otpremnice: stanje, šta nedostaje, rok, zašto je odbijena ili u grešci i šta može da se uradi.", new[] { ("trazi", "string", "broj otpremnice, naloga, vozilo ili firma", false), ("samo_otvorene", "boolean", "samo otpremnice koje još traže radnju", false) }, Run, new[] { "otpremnic", "prijemnic", "delivery note", "despatch advice", "waybill" }) };

    public static string Word(DeliveryNoteStatus s) => s switch { DeliveryNoteStatus.Draft => "nacrt", DeliveryNoteStatus.Sending => "šalje se", DeliveryNoteStatus.Sent => "poslata", DeliveryNoteStatus.Received => "primljena", DeliveryNoteStatus.Accepted => "prihvaćena", DeliveryNoteStatus.Partial => "delimično prihvaćena", DeliveryNoteStatus.Rejected => "odbijena", DeliveryNoteStatus.Error => "greška", DeliveryNoteStatus.Paper => "papirna", _ => "stornirana" };
    private ToolAnswer Run(JsonElement input)
    {
        string? find = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("trazi", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()?.Trim() : null; var open = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("samo_otvorene", out var o) && o.ValueKind == JsonValueKind.True;
        var rows = _notes.List(null, open).Where(r => string.IsNullOrEmpty(find) || new[] { r.Number, r.Shipment, r.Vehicle, r.Partner }.Any(x => x?.Contains(find, StringComparison.OrdinalIgnoreCase) == true)).Take(40).ToList();
        var table = rows.Select(r =>
        {
            var n = _store.Get<DeliveryNote>(r.Id); var why = DeliveryNoteRules.Explain(n); var gaps = DeliveryNoteRules.CanSend(n) ? DeliveryNoteRules.Gaps(n) : new();
            return new List<string> { r.Number, n.Outgoing ? "izlazna" : "ulazna", Word(r.Status), r.Partner, r.Goods, r.Due is null ? "-" : $"{r.Due}: {r.DueOn:yyyy-MM-dd}", why?.Why ?? (gaps.Count > 0 ? string.Join(" ", gaps.Select(g => g.Text)) : "-"), why?.Advice ?? "-" };
        }).ToList();
        return new ToolAnswer("Elektronske otpremnice", rows.Count == 1 ? $"/e-otpremnice/{rows[0].Id}" : "/e-otpremnice", new() { "Broj", "Smer", "Stanje", "Firma", "Roba", "Rok", "Razlog ili šta nedostaje", "Predlog" }, table) { Note = _notes.State().Simulated ? "Veza sa portalom je simulacija: ništa nije stvarno poslato." : null };
    }
}
