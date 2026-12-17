namespace Tms.Domain.Rules;

/// <summary>Stanje jednog ostrva u trenutku dodele.</summary>
public record BayLoad(Bay Bay, IReadOnlyList<Arm> Arms, int Occupied, int Utilization);
public record Allocation(int BayId, List<ArmPlan> Plan);

/// <summary>Automatska dodela ostrva i utakačkih ruku (3.9.1 i Dodatak A 5.4).</summary>
public static class QueueAllocator
{
    public static bool ArmUsable(Arm arm, bool topLoading, bool bottomLoading) =>
        arm.Active && arm.ControllerActive && arm.RecipeActive && arm.ProductId is not null && arm.Tanks.Count > 0 &&
        ((arm.Fill == FillType.Bottom && bottomLoading) || (arm.Fill == FillType.Top && topLoading));

    public static Allocation? Choose(Shipment shipment, IReadOnlyList<BayLoad> bays, bool topLoading, bool bottomLoading, out string? reason)
    {
        reason = null;
        var segments = shipment.Loadable().Where(s => s.Status != SegmentStatus.Done).OrderBy(s => s.CompartmentNo).ToList();
        var products = segments.Select(s => s.ProductId).Distinct().ToList();
        var candidates = new List<(BayLoad Load, Dictionary<int, List<Arm>> ArmsByProduct, int Servable)>();
        var anyCouldServe = false;
        foreach (var load in bays.Where(b => b.Bay.QueueEnabled && b.Bay.Kind == BayKind.TruckLoading))
        {
            var byProduct = new Dictionary<int, List<Arm>>();
            foreach (var p in products)
            {
                var arms = load.Arms.Where(a => a.ProductId == p && ArmUsable(a, topLoading, bottomLoading)).OrderBy(a => a.Id).ToList();
                if (arms.Count > 0 && p is not null) byProduct[p.Value] = arms;
            }
            if (byProduct.Count == products.Count) anyCouldServe = true;
            if (load.Occupied >= load.Bay.MaxVehicles) continue;
            candidates.Add((load, byProduct, byProduct.Count));
        }
        // Nalog se poziva samo ako se svi segmenti mogu dodeliti na jednom ostrvu.
        var full = candidates.Where(c => c.Servable == products.Count)
            .OrderByDescending(c => c.Servable).ThenBy(c => c.Load.Occupied).ThenBy(c => c.Load.Utilization).ThenBy(c => c.Load.Bay.Id).ToList();
        if (full.Count == 0)
        {
            reason = anyCouldServe ? "Čeka slobodno ostrvo." : "Nijedno ostrvo trenutno ne može da utoči sve proizvode sa naloga.";
            return null;
        }
        var best = full[0];
        var plan = new List<ArmPlan>();
        var cursor = new Dictionary<int, int>();
        var perArm = new Dictionary<int, int>();
        foreach (var seg in segments)
        {
            var arms = best.ArmsByProduct[seg.ProductId!.Value];
            var i = cursor.GetValueOrDefault(seg.ProductId.Value);
            var arm = arms[i % arms.Count];            // raspodela na sve ruke istog proizvoda na ostrvu
            cursor[seg.ProductId.Value] = i + 1;
            var seq = perArm.GetValueOrDefault(arm.Id) + 1;
            perArm[arm.Id] = seq;
            plan.Add(new ArmPlan { SegmentNumber = seg.Number, CompartmentNo = seg.CompartmentNo, ArmId = arm.Id, Sequence = seq });
        }
        return new Allocation(best.Load.Bay.Id, plan);
    }

    /// <summary>Mesto u redu za novo vozilo: iza poslednjeg koje ima isti ili viši prioritet (manji broj = viši prioritet).</summary>
    public static double RankFor(IReadOnlyList<QueueEntry> waitingOrdered, int priority)
    {
        if (waitingOrdered.Count == 0) return 1000;
        var idx = -1;
        for (var i = 0; i < waitingOrdered.Count; i++) if (waitingOrdered[i].Priority <= priority) idx = i;
        if (idx == -1) return waitingOrdered[0].Rank - 1000;
        if (idx == waitingOrdered.Count - 1) return waitingOrdered[idx].Rank + 1000;
        return (waitingOrdered[idx].Rank + waitingOrdered[idx + 1].Rank) / 2;
    }
}
