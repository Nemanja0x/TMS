using Tms.Domain;

namespace Tms.Application;

/// <summary>Dodatni zbirni podaci za centar. Polje je neobavezno, pa se stariji terminal i noviji centar, i obrnuto, i dalje razumeju.</summary>
public record CenterMore(int Days, int Loads, decimal? LoadMinutes, decimal? PumpMinutes, decimal? LoadL15, int Interrupted, int Waits, decimal? WaitMinutes, int Bays, int AtBays, int LossDays, int UnmeasuredDays, decimal? LossL, decimal? ThroughputL, LossCause? LossCause, decimal? LossCauseL, int ProblemsNow, int ProblemsToday, List<string>? Problems, List<SiteGoods>? Goods);

/// <summary>Na terminalu: računa zbirne podatke za centar. Šalju se samo zbirovi i naslovi problema, ne i podaci o vozačima.</summary>
public class SiteReporter
{
    public const int Days = 7, MaxProblems = 5, Minutes = 5;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly StockService _stock; private readonly AttentionService _attention; private readonly TerminalService _terminal; private readonly SitesClock _clock;
   
    public SiteReporter(ITmsStore store, Journal journal, StockService stock, AttentionService attention, TerminalService terminal, SitesClock clock) { _store = store; _journal = journal; _stock = stock; _attention = attention; _terminal = terminal; _clock = clock; }

    /// <summary>Proseci se računaju najviše na pet minuta; javljanje centru je češće.</summary>
    public CenterMore Build() { if (_clock.More is { } m && _clock.NextReportUtc > _journal.Now) return m; _clock.More = Compute(); _clock.NextReportUtc = _journal.Now.AddMinutes(Minutes); return _clock.More; }

    private CenterMore Compute()
    {
        var since = _journal.Now.AddDays(-Days); static decimal? Avg(IEnumerable<decimal> v) { var x = v.ToList(); return x.Count == 0 ? null : Math.Round(x.Average(), 1); }
        var transactions = _store.Set<Transaction>().Where(t => !t.Reversed && !t.Manual && t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= since).ToList(); var ids = transactions.Select(t => t.ShipmentId).Distinct().ToList();
        var trucks = _store.Set<Shipment>().Where(s => ids.Contains(s.Id) && s.Type == ShipmentType.TruckLoading).Select(s => s.Id).ToHashSet(); var loads = transactions.Where(t => trucks.Contains(t.ShipmentId)).GroupBy(t => t.ShipmentId).ToList();
        var waits = _store.Set<QueueEntry>().Where(q => q.CalledUtc != null && q.CalledUtc >= since).ToList(); var open = _store.Set<QueueEntry>().Where(q => q.Status == QueueStatus.AtBay || q.Status == QueueStatus.Loading).Count();
        var day = DateOnly.FromDateTime(_terminal.ToLocal(since)); var balances = _store.Set<DailyBalance>().Where(b => b.Day >= day).ToList(); var measured = balances.Where(b => b.Difference is not null).ToList();
        var cause = measured.SelectMany(b => b.Parts).GroupBy(p => p.Cause).Select(g => (Cause: g.Key, Quantity: g.Sum(p => p.Quantity))).OrderByDescending(x => Math.Abs(x.Quantity)).FirstOrDefault(); var hasCause = measured.Any(b => b.Parts.Count > 0);
        var items = _attention.List();
        return new(Days, loads.Count, Avg(loads.Select(g => (decimal)(g.Max(t => t.EndedUtc) - g.Min(t => t.StartedUtc)).TotalMinutes)), Avg(loads.Select(g => (decimal)Flowing(g).TotalMinutes)), Avg(loads.Select(g => g.Sum(t => t.NetVolumeL15))), loads.Sum(g => g.Count(t => !t.CompletedNormally)),
            waits.Count, Avg(waits.Select(q => (decimal)(q.CalledUtc!.Value - q.EnteredUtc).TotalMinutes)), _store.Set<Bay>().Count(b => b.Kind == BayKind.TruckLoading), open,
            measured.Select(b => b.Day).Distinct().Count(), balances.Where(b => b.Status == BalanceStatus.NoMeasurement).Select(b => b.Day).Distinct().Count(), measured.Count == 0 ? null : measured.Sum(b => b.Difference!.Value), measured.Count == 0 ? null : measured.Sum(b => b.Receipts + b.Dispatches), hasCause ? cause.Cause : null, hasCause ? cause.Quantity : null,
            items.Count(i => i.Level == AttentionLevel.Now), items.Count(i => i.Level == AttentionLevel.Today), items.Where(i => i.Level == AttentionLevel.Now).Take(MaxProblems).Select(i => i.Text).ToList(), Goods());
    }
    /// <summary>Vreme u kom je tekla bar jedna ruka; uporedna točenja se ne broje dvaput.</summary>
    private static TimeSpan Flowing(IEnumerable<Transaction> transactions)
    {
        var total = TimeSpan.Zero; var end = DateTime.MinValue;
        foreach (var t in transactions.OrderBy(t => t.StartedUtc)) { var from = t.StartedUtc > end ? t.StartedUtc : end; if (t.EndedUtc > from) { total += t.EndedUtc - from; end = t.EndedUtc; } }
        return total;
    }
    /// <summary>Koliko još može da se obeća: knjiženo stanje manje ono što traže otvoreni nalozi za utovar. Kod mešavine odlučuje komponenta koje ima najmanje.</summary>
    private List<SiteGoods> Goods()
    {
        var products = _store.Set<Product>().ToList(); var stock = _store.Set<Tank>().ToList().GroupBy(t => t.MaterialId).ToDictionary(g => g.Key, g => g.Sum(t => _stock.Booked(t.Id)));
        foreach (var s in _store.Set<Shipment>().Where(s => s.Status != ShipmentStatus.Processed && s.Status != ShipmentStatus.Cancelled && (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading)).ToList())
            foreach (var x in s.Originals())
                if (Math.Max(0, x.OrderedQuantity - x.LoadedQuantity) is > 0 and var left && products.FirstOrDefault(p => p.Id == x.ProductId) is { } p)
                    foreach (var c in p.Components.Where(c => !c.IsAdditive)) stock[c.MaterialId] = stock.GetValueOrDefault(c.MaterialId) - left * c.Percent / 100m;
        return products.Where(p => p.State == MasterState.Valid).OrderBy(p => p.Id).Select(p => (Product: p, Parts: p.Components.Where(c => !c.IsAdditive && c.Percent > 0).ToList())).Where(x => x.Parts.Count > 0 && x.Parts.All(c => stock.ContainsKey(c.MaterialId)))
            .Select(x => new SiteGoods { Code = string.IsNullOrWhiteSpace(x.Product.Code) ? x.Product.Name : x.Product.Code, Name = x.Product.Name, AvailableL15 = Math.Round(x.Parts.Min(c => stock[c.MaterialId] / (c.Percent / 100m))) }).ToList();
    }
}
