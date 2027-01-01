namespace Tms.Domain.Rules;

/// <param name="Waited">Koliko minuta vozilo već čeka.</param>
/// <param name="Minutes">Procena zauzeća ostrva.</param>
/// <param name="Due">Vozilu teče zakazani termin.</param>
/// <param name="Bays">Ostrva koja mogu da utoče sve sa naloga.</param>
public record QueueJob(int EntryId, int Priority, double Waited, double Minutes, bool Due, IReadOnlyList<int> Bays);
/// <param name="FreeIn">Za svako mesto na ostrvu, za koliko minuta se oslobađa.</param>
public record QueueBay(int BayId, IReadOnlyList<double> FreeIn);
public record QueuePlan(List<int> Order, IReadOnlyDictionary<int, double> Before, IReadOnlyDictionary<int, double> After)
{
    public double Saved => Before.Values.Sum() - After.Values.Sum();
    public double LongestDelay => Order.Select(i => After[i] - Before[i]).DefaultIfEmpty(0).Max();
}

/// <summary>
/// Predlog redosleda poziva. Prioritet kupca se ne menja, vozilu koje dugo čeka se ništa ne produžava, a nikome ne više od zadatog.
/// </summary>
public static class QueuePlanner
{
    public const int MaxJobs = 40;
    public const double LongWait = 90, MaxDelay = 30, WorthIt = 10;

    /// <summary>Za koliko minuta bi svako vozilo bilo pozvano: kad se mesto oslobodi, ide prvo u redu koje na njemu može da se utoči.</summary>
    public static Dictionary<int, double> Simulate(IReadOnlyList<QueueJob> order, IReadOnlyList<QueueBay> bays)
    {
        var slots = bays.SelectMany(b => b.FreeIn.Select(f => (b.BayId, Free: Math.Max(0, f)))).ToList();
        var left = order.Where(j => slots.Any(s => j.Bays.Contains(s.BayId))).ToList(); var start = new Dictionary<int, double>(); var now = 0d;
        while (left.Count > 0)
        {
            var moved = false;
            foreach (var job in left.ToList())
            {
                var i = slots.FindIndex(s => s.Free <= now && job.Bays.Contains(s.BayId));
                if (i < 0) continue;
                start[job.EntryId] = now; slots[i] = (slots[i].BayId, now + Math.Max(1, job.Minutes)); left.Remove(job); moved = true;
            }
            if (left.Count == 0) break;
            var later = slots.Where(s => s.Free > now).Select(s => s.Free).DefaultIfEmpty(double.NaN).Min();
            if (double.IsNaN(later)) { if (!moved) break; continue; }
            now = later;
        }
        return start;
    }

    /// <summary>Bolji redosled, ili null kada se ne dobija bar deset minuta ukupnog čekanja.</summary>
    public static QueuePlan? Plan(IReadOnlyList<QueueJob> waiting, IReadOnlyList<QueueBay> bays)
    {
        var order = waiting.Take(MaxJobs).ToList(); var before = Simulate(order, bays);
        if (before.Count < 2) return null;
        double Cost(Dictionary<int, double> times) => order.Sum(j => times.GetValueOrDefault(j.EntryId) * (j.Due ? 1.5 : 1));
        bool Fair(Dictionary<int, double> times) => order.All(j => !before.TryGetValue(j.EntryId, out var b) || times[j.EntryId] - b <= (j.Waited >= LongWait ? 0.01 : MaxDelay));
        var best = Cost(before);
        for (var pass = 0; pass < order.Count; pass++)
        {
            var improved = false;
            for (var i = 0; i < order.Count; i++)
                for (var j = i + 1; j < order.Count && order[j].Priority == order[i].Priority; j++)
                {
                    var job = order[j]; order.RemoveAt(j); order.Insert(i, job);
                    var times = Simulate(order, bays); var cost = Cost(times);
                    if (cost < best - 0.5 && Fair(times)) { best = cost; improved = true; }
                    else { order.RemoveAt(i); order.Insert(j, job); }
                }
            if (!improved) break;
        }
        // Gde zamena ništa ne donosi, ko je ranije došao ostaje ispred.
        var came = waiting.Select((j, i) => (j.EntryId, i)).ToDictionary(x => x.EntryId, x => x.i);
        for (var pass = 0; pass < order.Count; pass++)
        {
            var changed = false;
            for (var i = 0; i + 1 < order.Count; i++)
            {
                if (came[order[i].EntryId] < came[order[i + 1].EntryId] || order[i].Priority != order[i + 1].Priority) continue;
                (order[i], order[i + 1]) = (order[i + 1], order[i]); var times = Simulate(order, bays);
                if (Cost(times) <= best + 0.5 && Fair(times)) { best = Cost(times); changed = true; } else (order[i], order[i + 1]) = (order[i + 1], order[i]);
            }
            if (!changed) break;
        }
        var plan = new QueuePlan(order.Where(j => before.ContainsKey(j.EntryId)).Select(j => j.EntryId).ToList(), before, Simulate(order, bays));
        return plan.Saved >= WorthIt ? plan : null;
    }
}
