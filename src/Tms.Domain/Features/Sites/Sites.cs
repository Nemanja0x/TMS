using System.Globalization;

namespace Tms.Domain;

// ---------- Centar: više terminala ----------
public class SiteGoods
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Raspoloživo posle otvorenih naloga; minus znači da već nedostaje.</summary>
    public decimal AvailableL15 { get; set; }
}
/// <summary>U centru: zbirni podaci koje je terminal poslao uz stanje. Stariji terminal ih ne šalje, pa zapisa nema.</summary>
public class SiteReport : Entity
{
    public string Site { get; set; } = "";
    public DateTime AtUtc { get; set; }
    /// <summary>Za koliko dana unazad važe proseci.</summary>
    public int Days { get; set; }
    public int Loads { get; set; }
    /// <summary>Od početka prvog do kraja poslednjeg točenja jednog naloga.</summary>
    public decimal? LoadMinutes { get; set; }
    /// <summary>Od toga vreme u kom je roba tekla.</summary>
    public decimal? PumpMinutes { get; set; }
    public decimal? LoadL15 { get; set; }
    public int Interrupted { get; set; }
    public int Waits { get; set; }
    public decimal? WaitMinutes { get; set; }
    public int Bays { get; set; }
    public int AtBays { get; set; }
    public int LossDays { get; set; }
    public int UnmeasuredDays { get; set; }
    /// <summary>Zbir dnevnih razlika; minus je manjak.</summary>
    public decimal? LossL { get; set; }
    public decimal? ThroughputL { get; set; }
    public LossCause? LossCause { get; set; }
    public decimal? LossCauseL { get; set; }
    public int ProblemsNow { get; set; }
    public int ProblemsToday { get; set; }
    public List<string> Problems { get; set; } = new();
    public List<SiteGoods> Goods { get; set; } = new();
    /// <summary>Izmišljen terminal iz primera: ne javlja se i to nije kvar.</summary>
    public bool Demo { get; set; }
}
public class SiteRules : Entity
{
    /// <summary>Posle koliko minuta bez javljanja se terminal smatra nedostupnim.</summary>
    public int LateMinutes { get; set; } = 15;
    /// <summary>Od koliko vozila u redu se smatra da na terminalu nema mesta za još.</summary>
    public int MaxQueue { get; set; } = 10;
}

public enum RerouteStatus { Cancelling, Sent, Failed, Dismissed }
/// <summary>Odluka o preusmeravanju naloga. Na drugi terminal se šalje tek kada prvi potvrdi da ga je poništio, da se ista roba ne utovari dvaput.</summary>
public class SiteReroute : Entity
{
    /// <summary>Poruka centra na koju se odluka odnosi; isti predlog se posle odluke ne ponavlja.</summary>
    public int OrderId { get; set; }
    public string ShipmentNumber { get; set; } = "";
    public string FromSite { get; set; } = "";
    public string? ToSite { get; set; }
    public string Payload { get; set; } = "";
    public List<string> Reasons { get; set; } = new();
    public RerouteStatus Status { get; set; }
    public int? CancelOrderId { get; set; }
    public int? NewOrderId { get; set; }
    public string? Result { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime AtUtc { get; set; }
}

public sealed record SiteNeed(string Product, decimal Quantity);
/// <param name="Reserved">Količine iz naloga koje terminal još nije uračunao u svoj izveštaj.</param>
public sealed record SiteCapacity(string Code, string Name, bool Online, int InQueue, decimal? WaitMinutes, IReadOnlyDictionary<string, decimal> Available, IReadOnlyDictionary<string, decimal> Reserved)
{
    public decimal? Free(string product) => Available.TryGetValue(product, out var have) ? have - Reserved.GetValueOrDefault(product) : null;
}
public static class RerouteRules
{
    private static string N(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);
    /// <summary>Zašto terminal ne može da primi nalog; prazno znači da može.</summary>
    /// <param name="counted">Nalog je već uračunat u raspoloživo stanje (terminal ga je prihvatio ranije).</param>
    public static List<string> Problems(IReadOnlyList<SiteNeed> needs, SiteCapacity site, int maxQueue, bool counted = false)
    {
        var problems = new List<string>();
        if (!site.Online) problems.Add($"Terminal {site.Name} se ne javlja.");
        foreach (var n in needs)
            if (site.Free(n.Product) is not { } free) problems.Add($"Terminal {site.Name} nema proizvod {n.Product}.");
            else if (free + (counted ? n.Quantity : 0) is var have && have < n.Quantity) problems.Add($"Proizvoda {n.Product} nema dovoljno: treba {N(n.Quantity)}, raspoloživo je {N(Math.Max(0, have))} L15.");
        if (maxQueue > 0 && site.InQueue >= maxQueue) problems.Add($"U redu čeka vozila: {site.InQueue}, a granica je {maxQueue}.");
        return problems;
    }
    /// <summary>Terminali koji mogu da prime ceo nalog: prvo oni sa kraćim redom, pa kraćim čekanjem, pa većom zalihom.</summary>
    public static List<SiteCapacity> Candidates(IReadOnlyList<SiteNeed> needs, string from, IEnumerable<SiteCapacity> sites, int maxQueue) =>
        sites.Where(s => s.Code != from && Problems(needs, s, maxQueue).Count == 0).OrderBy(s => s.InQueue).ThenBy(s => s.WaitMinutes ?? decimal.MaxValue).ThenByDescending(s => needs.Min(n => s.Free(n.Product)!.Value - n.Quantity)).ThenBy(s => s.Code, StringComparer.Ordinal).ToList();
}

/// <param name="Text">Zaključak.</param>
/// <param name="Evidence">Brojevi iz kojih zaključak sledi.</param>
public sealed record SiteFinding(string Metric, string Site, string Text, List<string> Evidence);
/// <summary>Poređenje terminala po pravilima, bez AI modela. Svaki zaključak nosi brojeve iz kojih je izveden.</summary>
public static class SiteComparison
{
    /// <summary>Ispod ovoliko utovara ili čekanja prosek ne govori ništa o terminalu.</summary>
    public const int MinSamples = 5;
    private const decimal Ratio = 1.2m;
    private static string F(decimal v) => v.ToString("#,0.#", CultureInfo.InvariantCulture);
    private static string L(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);

    public static (List<SiteFinding> Findings, List<string> Missing) Compare(IReadOnlyList<(string Name, SiteReport Report)> sites)
    {
        var findings = new List<SiteFinding>(); var missing = new List<string>();
        foreach (var (name, r) in sites)
        {
            if (r.Loads < MinSamples || r.LoadMinutes is null) missing.Add($"Terminal {name}: premalo utovara za poređenje ({r.Loads}).");
            if (r.UnmeasuredDays > 0) missing.Add($"Terminal {name}: dana bez merenja rezervoara: {r.UnmeasuredDays}, pa gubitak nije potpun.");
        }
        Loading(sites.Where(s => s.Report is { Loads: >= MinSamples, LoadMinutes: > 0, PumpMinutes: > 0, LoadL15: > 0 }).ToList(), findings);
        Waiting(sites.Where(s => s.Report is { Waits: >= MinSamples, WaitMinutes: not null }).ToList(), findings);
        Losses(sites.Where(s => s.Report is { ThroughputL: > 0, LossL: not null, LossDays: > 0 }).ToList(), findings);
        return (findings, missing);
    }

    private static void Loading(List<(string Name, SiteReport Report)> sites, List<SiteFinding> findings)
    {
        if (sites.Count < 2) return; var (bestName, b) = sites.MinBy(s => s.Report.LoadMinutes!.Value);
        foreach (var (name, r) in sites.Where(s => s.Name != bestName && s.Report.LoadMinutes > b.LoadMinutes * Ratio))
        {
            // Trajanje je količina kroz protok, plus vreme u kom roba ne teče. Razlika se deli na ta tri dela bez ostatka.
            decimal flow = r.LoadL15!.Value / r.PumpMinutes!.Value, best = b.LoadL15!.Value / b.PumpMinutes!.Value;
            var size = (r.LoadL15.Value - b.LoadL15.Value) / best; var slower = r.LoadL15.Value / flow - r.LoadL15.Value / best; var idle = r.LoadMinutes!.Value - r.PumpMinutes.Value - (b.LoadMinutes!.Value - b.PumpMinutes.Value);
            var main = new[] { (size, "Najviše zbog većih utovara."), (slower, "Najviše zbog sporijeg točenja."), (idle, "Najviše zbog vremena u kom roba ne teče: priprema, povezivanje i zastoji između komora.") }.MaxBy(x => x.Item1).Item2;
            var evidence = new List<string>
            {
                $"Utovar: {F(r.LoadMinutes.Value)} min prema {F(b.LoadMinutes.Value)} min (utovara: {r.Loads} i {b.Loads}).",
                $"Količina po utovaru: {L(r.LoadL15.Value)} prema {L(b.LoadL15.Value)} L15, deo razlike {F(size)} min.",
                $"Protok: {L(flow)} prema {L(best)} L/min, deo razlike {F(slower)} min.",
                $"Roba ne teče: {F(r.LoadMinutes.Value - r.PumpMinutes.Value)} prema {F(b.LoadMinutes.Value - b.PumpMinutes.Value)} min, deo razlike {F(idle)} min."
            };
            if (r.Interrupted > 0) evidence.Add($"Prekinutih točenja: {r.Interrupted}.");
            findings.Add(new("load", name, $"Utovar na terminalu {name} traje {F(r.LoadMinutes.Value - b.LoadMinutes.Value)} min duže nego na terminalu {bestName}. {main}", evidence));
        }
    }

    private static void Waiting(List<(string Name, SiteReport Report)> sites, List<SiteFinding> findings)
    {
        if (sites.Count < 2) return; var (bestName, b) = sites.MinBy(s => s.Report.WaitMinutes!.Value);
        foreach (var (name, r) in sites.Where(s => s.Name != bestName && s.Report.WaitMinutes > b.WaitMinutes * Ratio && s.Report.WaitMinutes - b.WaitMinutes >= 5))
        {
            decimal? PerBay(SiteReport x) => x.Bays > 0 && x.Days > 0 ? (decimal)x.Loads / x.Bays / x.Days : null;
            decimal? mine = PerBay(r), other = PerBay(b); var evidence = new List<string> { $"Čekanje: {F(r.WaitMinutes!.Value)} min prema {F(b.WaitMinutes!.Value)} min (vozila: {r.Waits} i {b.Waits})." };
            if (mine is not null && other is not null) evidence.Add($"Utovara po ostrvu dnevno: {F(mine.Value)} prema {F(other.Value)} (ostrva: {r.Bays} i {b.Bays}).");
            if (r.LoadMinutes is { } t && b.LoadMinutes is { } u) evidence.Add($"Trajanje utovara: {F(t)} prema {F(u)} min.");
            var busier = mine > other * Ratio; var longer = r.LoadMinutes > b.LoadMinutes * Ratio;
            var why = busier && longer ? "Ostrva imaju više vozila, a utovar duže traje." : busier ? "Ostrva imaju više vozila nego drugde." : longer ? "Utovar duže traje, pa ostrva kasnije postaju slobodna." : "Iz podataka se ne vidi zašto; proverite raspored dolazaka i rad ostrva.";
            findings.Add(new("wait", name, $"Vozila na terminalu {name} čekaju {F(r.WaitMinutes.Value - b.WaitMinutes.Value)} min duže nego na terminalu {bestName}. {why}", evidence));
        }
    }

    private static void Losses(List<(string Name, SiteReport Report)> sites, List<SiteFinding> findings)
    {
        static decimal Share(SiteReport x) => x.LossL!.Value / x.ThroughputL!.Value * 1000m;
        if (sites.Count < 2) return; var (bestName, b) = sites.MinBy(s => Math.Abs(Share(s.Report))); var least = Math.Abs(Share(b));
        foreach (var (name, r) in sites.Where(s => s.Name != bestName && Math.Abs(Share(s.Report)) > least * Ratio && Math.Abs(Share(s.Report)) - least >= 0.1m))
        {
            static string P(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            var evidence = new List<string> { $"Razlika: {L(r.LossL!.Value)} L na promet od {L(r.ThroughputL!.Value)} L ({P(Share(r))} ‰).", $"Terminal {bestName}: {L(b.LossL!.Value)} L na promet od {L(b.ThroughputL!.Value)} L ({P(Share(b))} ‰)." };
            var why = "Uzrok nije razdvojen u podacima.";
            if (r.LossCause is { } cause && r.LossCauseL is { } part)
            {
                evidence.Add($"Najveći pojedinačni deo: {L(part)} L.");
                why = cause switch
                {
                    Domain.LossCause.Meter => "Najveći deo dolazi od merila protoka.", Domain.LossCause.Receipt => "Najveći deo nastaje pri prijemu.", Domain.LossCause.Transfer => "Najveći deo nastaje pri prepumpavanju.", Domain.LossCause.Unposted => "Najveći deo je roba koja je prošla, a nije proknjižena.",
                    Domain.LossCause.Evaporation => "Najveći deo je očekivano isparenje.", Domain.LossCause.Temperature => "Najveći deo dolazi od svođenja na 15 °C.", _ => "Najveći deo nema objašnjenje u podacima."
                };
            }
            findings.Add(new("loss", name, r.LossL < 0 ? $"Manjak na terminalu {name} je veći u odnosu na promet nego na terminalu {bestName}. {why}" : $"Višak na terminalu {name} je veći u odnosu na promet nego na terminalu {bestName}. {why}", evidence));
        }
    }
}
