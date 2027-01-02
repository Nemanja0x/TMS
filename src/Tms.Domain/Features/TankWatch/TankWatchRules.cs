namespace Tms.Domain.Rules;

public readonly record struct TankPoint(DateTime AtUtc, decimal VolumeL, decimal LevelMm, decimal TemperatureC);
/// <param name="Change">Promena u litrima, sa predznakom.</param>
/// <param name="Sudden">Gotovo cela promena je nastala između dva susedna merenja.</param>
public readonly record struct TankMove(decimal Change, DateTime SinceUtc, bool Sudden);
public readonly record struct TankBreach(TankAlarmKind Kind, decimal Value, decimal Limit, string Unit);

/// <summary>Pravila nadzora rezervoara: protok, vreme do granice i prelazak granica. Bez skladišta i bez sata.</summary>
public static class TankWatchRules
{
    public const decimal LevelHysteresisMm = 20, TempHysteresisC = 0.5m;

    public static AlarmPriority DefaultPriority(TankAlarmKind k) => k switch
    {
        TankAlarmKind.Critical => AlarmPriority.Critical,
        TankAlarmKind.HighHigh or TankAlarmKind.LowLow or TankAlarmKind.UnexpectedMove or TankAlarmKind.RiseFast or TankAlarmKind.FallFast => AlarmPriority.High,
        _ => AlarmPriority.Medium
    };
    public static bool IsHighSide(TankAlarmKind k) => k is TankAlarmKind.Critical or TankAlarmKind.HighHigh or TankAlarmKind.High;
    public static bool IsLowSide(TankAlarmKind k) => k is TankAlarmKind.LowLow or TankAlarmKind.Low;

    /// <summary>Protok u L/h, pravom kroz sva merenja; plus je punjenje. Prazno kada merenja nema dovoljno.</summary>
    public static decimal? Flow(IReadOnlyList<TankPoint> points, DateTime now, int minutes)
    {
        var p = points.Where(x => x.AtUtc >= now.AddMinutes(-minutes) && x.AtUtc <= now).ToList();
        if (p.Count < 2 || (p[^1].AtUtc - p[0].AtUtc).TotalSeconds < 45) return null;
        var start = p[0].AtUtc; var x = p.Select(q => (q.AtUtc - start).TotalHours).ToList(); var y = p.Select(q => (double)q.VolumeL).ToList();
        double mx = x.Average(), my = y.Average(), top = 0, bottom = 0;
        for (var i = 0; i < p.Count; i++) { top += (x[i] - mx) * (y[i] - my); bottom += (x[i] - mx) * (x[i] - mx); }
        return bottom <= 0 ? null : Math.Round((decimal)(top / bottom), 0);
    }

    /// <summary>Sati do zadate količine pri sadašnjem protoku; prazno kada protok ne vodi ka njoj.</summary>
    public static decimal? Hours(decimal from, decimal to, decimal flowLph)
    {
        var distance = to - from; if (flowLph == 0 || distance != 0 && Math.Sign(distance) != Math.Sign(flowLph)) return null;
        var hours = distance / flowLph; return hours > 24 * 60 ? null : Math.Round(hours, 2);
    }

    /// <summary>Prva granica na koju se nailazi u smeru protoka.</summary>
    public static (TankAlarmKind Kind, decimal Limit)? Next(TankLimits? l, decimal volume, decimal flowLph)
    {
        if (l is null || flowLph == 0) return null;
        var all = flowLph > 0 ? new[] { (TankAlarmKind.High, l.HighL), (TankAlarmKind.HighHigh, l.HighHighL), (TankAlarmKind.Critical, l.CriticalL) } : new[] { (TankAlarmKind.Low, l.LowL), (TankAlarmKind.LowLow, l.LowLowL) };
        foreach (var (kind, limit) in all) if (limit is { } v && (flowLph > 0 ? v > volume : v < volume)) return (kind, v);
        return null;
    }
    /// <summary>Do koje količine sme da se prima: najniža uneta gornja granica, a bez granica ceo kapacitet.</summary>
    public static decimal Ceiling(TankLimits? l, decimal capacity) => l is { Active: true } ? l.HighL ?? l.HighHighL ?? l.CriticalL ?? capacity : capacity;

    public static List<string> Problems(TankLimits l, decimal capacity)
    {
        var errors = new List<string>();
        var order = new (string Name, decimal? Value)[] { ("nizak nizak", l.LowLowL), ("nizak", l.LowL), ("visok", l.HighL), ("visok visok", l.HighHighL), ("kritično", l.CriticalL) }.Where(x => x.Value is not null).Select(x => (x.Name, Value: x.Value!.Value)).ToList();
        foreach (var (name, value) in order)
        {
            if (value < 0) errors.Add($"Granica {name} ne može biti negativna.");
            if (value > capacity) errors.Add($"Granica {name} ({value:0} L) je veća od kapaciteta rezervoara ({capacity:0} L).");
        }
        for (var i = 1; i < order.Count; i++) if (order[i].Value <= order[i - 1].Value) errors.Add($"Granica {order[i].Name} mora biti veća od granice {order[i - 1].Name}.");
        if (l.CriticalLevelMm is <= 0) errors.Add("Kritičan nivo mora biti veći od nule.");
        if (l.TempMinC is { } min && l.TempMaxC is { } max && min >= max) errors.Add("Najniža temperatura mora biti manja od najviše.");
        if (l.MaxRiseLph is <= 0 || l.MaxFallLph is <= 0) errors.Add("Najveći protok mora biti veći od nule.");
        if (l.IdleThresholdL is <= 0) errors.Add("Prag za neočekivano kretanje mora biti veći od nule.");
        if (l.HysteresisL < 0) errors.Add("Povratna razlika ne može biti negativna.");
        if (l.DelaySeconds is < 0 or > 3600) errors.Add("Kašnjenje može biti od 0 do 3600 sekundi.");
        // Alarm koji prestaje tek iza susedne granice nikada ne bi prestao kako treba.
        for (var i = 1; i < order.Count; i++) if (l.HysteresisL > 0 && order[i].Value - order[i - 1].Value > 0 && l.HysteresisL >= order[i].Value - order[i - 1].Value) { errors.Add($"Povratna razlika mora biti manja od razmaka između granica {order[i - 1].Name} i {order[i].Name}."); break; }
        if (order.Count == 0 && l.CriticalLevelMm is null && l.TempMinC is null && l.TempMaxC is null && l.MaxRiseLph is null && l.MaxFallLph is null && l.IdleThresholdL is null) errors.Add("Unesite bar jednu granicu.");
        return errors;
    }

    /// <summary>
    /// Koje su granice pređene. Alarm koji već traje prestaje tek kada se vrednost vrati za povratnu razliku.
    /// Kada je pređena viša granica, niža se ne javlja kao nov alarm: to je isti događaj.
    /// </summary>
    public static List<TankBreach> Breaches(TankLimits l, TankPoint p, decimal? flow, Func<TankAlarmKind, bool> active)
    {
        var list = new List<TankBreach>(); if (!l.Active) return list;
        bool Above(TankAlarmKind k, decimal value, decimal limit, decimal back) => value >= limit || active(k) && value > limit - back;
        bool Below(TankAlarmKind k, decimal value, decimal limit, decimal back) => value <= limit || active(k) && value < limit + back;
        void Side(bool high, bool covered, params (TankAlarmKind Kind, decimal? Limit)[] worstFirst)
        {
            foreach (var (kind, limit) in worstFirst)
            {
                if (limit is not { } v || !(high ? Above(kind, p.VolumeL, v, l.HysteresisL) : Below(kind, p.VolumeL, v, l.HysteresisL))) continue;
                if (!covered || active(kind)) list.Add(new(kind, p.VolumeL, v, "L"));
                covered = true;
            }
        }
        if (l.CriticalL is { } volume && p.VolumeL >= volume) list.Add(new(TankAlarmKind.Critical, p.VolumeL, volume, "L"));
        else if (l.CriticalLevelMm is { } level && (p.LevelMm >= level || active(TankAlarmKind.Critical) && p.LevelMm > level - LevelHysteresisMm)) list.Add(new(TankAlarmKind.Critical, p.LevelMm, level, "mm"));
        else if (l.CriticalL is { } back && Above(TankAlarmKind.Critical, p.VolumeL, back, l.HysteresisL)) list.Add(new(TankAlarmKind.Critical, p.VolumeL, back, "L"));
        Side(true, list.Count > 0, (TankAlarmKind.HighHigh, l.HighHighL), (TankAlarmKind.High, l.HighL));
        Side(false, false, (TankAlarmKind.LowLow, l.LowLowL), (TankAlarmKind.Low, l.LowL));
        if (l.TempMaxC is { } hot && Above(TankAlarmKind.TempHigh, p.TemperatureC, hot, TempHysteresisC)) list.Add(new(TankAlarmKind.TempHigh, p.TemperatureC, hot, "°C"));
        if (l.TempMinC is { } cold && Below(TankAlarmKind.TempLow, p.TemperatureC, cold, TempHysteresisC)) list.Add(new(TankAlarmKind.TempLow, p.TemperatureC, cold, "°C"));
        if (l.MaxRiseLph is { } rise && flow is { } up && Above(TankAlarmKind.RiseFast, up, rise, rise * 0.1m)) list.Add(new(TankAlarmKind.RiseFast, up, rise, "L/h"));
        if (l.MaxFallLph is { } fall && flow is { } down && Above(TankAlarmKind.FallFast, -down, fall, fall * 0.1m)) list.Add(new(TankAlarmKind.FallFast, -down, fall, "L/h"));
        return list;
    }

    /// <summary>Da li se rezervoar koji treba da miruje promenio više od praga u odnosu na najstarije merenje u prozoru.</summary>
    /// <param name="wanted">+1: sumnjivo je samo punjenje, -1: samo pražnjenje, 0: oba.</param>
    public static TankMove? Moved(IReadOnlyList<TankPoint> points, decimal threshold, int wanted = 0)
    {
        if (points.Count < 2) return null; var last = points[^1];
        foreach (var p in points)
        {
            var change = last.VolumeL - p.VolumeL; if (Math.Abs(change) < threshold || wanted != 0 && Math.Sign(change) != wanted) continue;
            var step = 0m; for (var i = 1; i < points.Count; i++) if (points[i - 1].AtUtc >= p.AtUtc) step = Math.Max(step, Math.Abs(points[i].VolumeL - points[i - 1].VolumeL));
            return new(change, p.AtUtc, step >= Math.Abs(change) * 0.8m);
        }
        return null;
    }
}
