using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Tms.Domain;

namespace Tms.Application;

/// <param name="FirstProblem">Broj prvog zapisa na kome se lanac prekida.</param>
public record ChainCheck(bool Ok, int Checked, int? FirstProblem, string Text, DateTime? SealedFromUtc, string? LastHash);
public record ChainExport(string FileName, string Content, int Lines, string LastHash);

/// <summary>
/// Lanac heševa nad istorijom izmena: pečat svakog zapisa obuhvata i prethodni pečat, pa se naknadna izmena, brisanje ili umetanje vidi.
/// Ko ume da upisuje u bazu može da izračuna i ceo lanac iznova; zato se vrednost poslednjeg pečata čuva i van servisa, uz izvoz.
/// </summary>
public class AuditChain
{
    public const int Batch = 1000, MaxDays = 366; private const string Format = "tms-audit/1"; private static readonly string Zero = new('0', 64);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly TerminalService _terminal;
    public AuditChain(ITmsStore store, Journal journal, TerminalService terminal) { _store = store; _journal = journal; _terminal = terminal; }

    private sealed record Line(int Id, string At, int? UserId, string? Operator, string Type, int EntityId, string? Label, string Action, List<string?[]> Changes);
    /// <summary>Zapis kao tekst čiji se heš računa. Vreme je do milisekunde, jer baza čuva manje cifara nego program.</summary>
    public static string Text(AuditEntry e) => JsonSerializer.Serialize(new Line(e.Id, DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture), e.UserId, e.Operator, e.EntityType, e.EntityId, e.Label, e.Action.ToString(), e.Changes.Select(c => new[] { c.Field, c.Old, c.New }).ToList()), Json);
    public static string Hash(string previous, string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(previous + "\n" + text)));

    /// <summary>Pečati nove zapise; vraća da li je ostalo još.</summary>
    public bool Seal(int take = Batch)
    {
        var last = _store.Set<AuditSeal>().OrderByDescending(s => s.EntryId).FirstOrDefault(); var from = last?.EntryId ?? 0; var hash = last?.Hash ?? Zero;
        var entries = _store.Set<AuditEntry>().Where(a => a.Id > from).OrderBy(a => a.Id).Take(take).ToList();
        foreach (var e in entries) { hash = Hash(hash, Text(e)); _store.Add(new AuditSeal { EntryId = e.Id, Hash = hash, SealedUtc = _journal.Now }); }
        return entries.Count == take;
    }

    /// <summary>Poredi istoriju sa pečatima. <paramref name="last"/>: samo toliko najnovijih zapisa; bez toga ceo lanac.</summary>
    public ChainCheck Verify(int? last = null)
    {
        var seals = _store.Set<AuditSeal>(); var count = seals.Count(); var first = seals.OrderBy(s => s.EntryId).FirstOrDefault(); if (first is null) return new(true, 0, null, "Istorija izmena još nije zapečaćena.", null, null);
        var previous = Zero; var after = 0; var done = 0;
        if (last is { } n && count > n) { var start = seals.OrderByDescending(s => s.EntryId).Skip(n).First(); previous = start.Hash; after = start.EntryId; }
        ChainCheck Broken(int id, string text) => new(false, done, id, text, first.SealedUtc, previous);
        while (true)
        {
            var part = seals.Where(s => s.EntryId > after).OrderBy(s => s.EntryId).Take(Batch).ToList(); if (part.Count == 0) break;
            var to = part[^1].EntryId; var entries = _store.Set<AuditEntry>().Where(a => a.Id > after && a.Id <= to).OrderBy(a => a.Id).ToList().ToDictionary(a => a.Id);
            foreach (var s in part)
            {
                if (!entries.Remove(s.EntryId, out var e)) return Broken(s.EntryId, $"Zapis {s.EntryId} iz istorije izmena je obrisan.");
                if (Hash(previous, Text(e)) != s.Hash) return Broken(s.EntryId, $"Zapis {s.EntryId} iz istorije izmena je naknadno promenjen.");
                previous = s.Hash; done++;
            }
            if (entries.Count > 0) { var id = entries.Keys.Min(); return Broken(id, $"Zapis {id} je naknadno umetnut u istoriju izmena."); }
            after = to;
        }
        return new(true, done, null, $"Istorija izmena je nepromenjena; provereno zapisa: {done}.", first.SealedUtc, previous);
    }

    /// <summary>Izvoz za period: svaki red nosi zapis i pečat, a poslednji red broj zapisa i poslednji pečat.</summary>
    public ChainExport Export(DateOnly from, DateOnly to)
    {
        if (to < from) throw new TmsException("Kraj perioda je pre početka."); if (to.DayNumber - from.DayNumber >= MaxDays) throw new TmsException($"Period za izvoz može da ima najviše {MaxDays} dana.");
        while (Seal()) { }
        DateTime a = _terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)); var entries = _store.Set<AuditEntry>().Where(e => e.AtUtc >= a && e.AtUtc < b).OrderBy(e => e.Id).ToList();
        if (entries.Count == 0) throw TmsException.Conflict("U izabranom periodu nema izmena.");
        // Redosled određuje broj zapisa: uzimaju se svi između prvog i poslednjeg, da lanac u fajlu nema rupu.
        int low = entries[0].Id, high = entries[^1].Id; entries = _store.Set<AuditEntry>().Where(e => e.Id >= low && e.Id <= high).OrderBy(e => e.Id).ToList(); var seals = _store.Set<AuditSeal>().Where(s => s.EntryId >= low && s.EntryId <= high).ToDictionary(s => s.EntryId, s => s.Hash);
        var previous = _store.Set<AuditSeal>().Where(s => s.EntryId < low).OrderByDescending(s => s.EntryId).FirstOrDefault()?.Hash ?? Zero; var text = new StringBuilder(); var lastHash = previous;
        text.Append(JsonSerializer.Serialize(new { format = Format, terminal = _terminal.Current().Name, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), previous }, Json)).Append('\n');
        foreach (var e in entries) { lastHash = seals.GetValueOrDefault(e.Id) ?? throw TmsException.Conflict($"Zapis {e.Id} nema pečat; prvo proverite istoriju izmena."); text.Append("{\"hash\":\"").Append(lastHash).Append("\",\"entry\":").Append(Text(e)).Append("}\n"); }
        text.Append(JsonSerializer.Serialize(new { count = entries.Count, last = lastHash }, Json)).Append('\n'); _journal.Write(LogCategory.Operator, $"Izvezena istorija izmena od {from:yyyy-MM-dd} do {to:yyyy-MM-dd}; zapisa: {entries.Count}.");
        return new($"tms-izmene-{from:yyyyMMdd}-{to:yyyyMMdd}.ndjson", text.ToString(), entries.Count, lastHash);
    }

    /// <summary>Proverava ranije izvezen fajl: da li je ceo i nepromenjen, i da li se i dalje slaže sa bazom.</summary>
    public ChainCheck CheckFile(string content)
    {
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList(); var done = 0; var id = 0; string hash;
        ChainCheck Bad(string text) => new(false, done, id == 0 ? null : id, text, null, null);
        try
        {
            using var head = JsonDocument.Parse(lines.Count > 1 ? lines[0] : "{}"); if (!head.RootElement.TryGetProperty("format", out var f) || f.GetString() != Format) throw new TmsException("Fajl nije izvoz istorije izmena.");
            hash = head.RootElement.GetProperty("previous").GetString()!;
            foreach (var line in lines.Skip(1).SkipLast(1))
            {
                using var x = JsonDocument.Parse(line); var entry = x.RootElement.GetProperty("entry"); id = entry.GetProperty("Id").GetInt32(); var next = Hash(hash, entry.GetRawText());
                if (next != x.RootElement.GetProperty("hash").GetString()) return Bad($"Zapis {id} u fajlu se ne slaže sa pečatom."); hash = next; done++;
            }
            using var foot = JsonDocument.Parse(lines[^1]); if (!foot.RootElement.TryGetProperty("count", out var count) || count.GetInt32() != done || foot.RootElement.GetProperty("last").GetString() != hash) return Bad("Fajl nije ceo: poslednji red se ne slaže sa zapisima.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new TmsException("Fajl nije izvoz istorije izmena."); }
        return _store.Set<AuditSeal>().FirstOrDefault(s => s.EntryId == id)?.Hash == hash ? new(true, done, null, $"Fajl je ceo i slaže se sa bazom; zapisa: {done}.", null, hash) : Bad("Fajl je sam po sebi ispravan, ali se ne slaže sa bazom: jedno od njih je naknadno promenjeno ili je fajl sa drugog terminala.");
    }
}
