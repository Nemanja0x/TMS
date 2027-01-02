namespace Tms.Domain.Rules;

/// <summary>Trenutni period rada bez posade, po vremenu terminala.</summary>
public record UnattendedWindow(DateTime StartLocal, DateTime EndLocal, DateTime StopLocal);
/// <summary>Ono što pravila gledaju na nalogu.</summary>
public record UnattendedFacts(IReadOnlyList<(int? Id, string Name)> Products, int? CarrierId, string Carrier, decimal QuantityL15, bool HasAppointment, bool HasPin, bool SafetyConfirmed, bool TruckChecked);

/// <summary>Pravila za rad bez posade. Zaustavljaju samo odobravanje iz servisa; tehničke blokade su u automatici i ovde se ne menjaju.</summary>
public static class UnattendedRules
{
    public static UnattendedWindow? Window(UnattendedPlan p, DateTime local)
    {
        foreach (var day in new[] { local.Date, local.Date.AddDays(-1) })
        {
            if (!p.Days.Contains(day.DayOfWeek)) continue;
            var start = day.AddMinutes(p.StartMinute); var end = day.AddMinutes(p.EndMinute); if (p.EndMinute <= p.StartMinute) end = end.AddDays(1);
            if (start <= local && local < end) return new(start, end, end.AddMinutes(-Math.Max(0, p.StopBeforeEndMinutes)));
        }
        return null;
    }

    /// <summary>Zašto nalog sada ne sme dalje bez operatera; null kada sme.</summary>
    public static string? Refusal(UnattendedPlan p, UnattendedWindow w, DateTime local, UnattendedFacts f)
    {
        if (p.StoppedUtc is not null) return $"Rad bez posade: nova odobravanja su obustavljena. Razlog: {p.StopReason}";
        if (local >= w.StopLocal) return $"Rad bez posade: posle {w.StopLocal:HH:mm} nema novih odobravanja.";
        if (f.Products.FirstOrDefault(x => x.Id is null || !p.ProductIds.Contains(x.Id.Value)) is { Name: not null } product) return $"Rad bez posade: proizvod {product.Name} nije dozvoljen.";
        if (f.CarrierId is null || !p.CarrierIds.Contains(f.CarrierId.Value)) return $"Rad bez posade: prevoznik {f.Carrier} nije dozvoljen.";
        if (p.MaxQuantityL15 > 0 && f.QuantityL15 > p.MaxQuantityL15) return $"Rad bez posade: na nalogu je {f.QuantityL15:0} L15, a dozvoljeno je najviše {p.MaxQuantityL15:0}.";
        if (p.RequireAppointment && !f.HasAppointment) return "Rad bez posade: vozilo nema zakazan termin.";
        if (p.RequirePin && !f.HasPin) return "Rad bez posade: vozač nema PIN.";
        if (p.RequireSafety && !f.SafetyConfirmed) return "Rad bez posade: vozač nije potvrdio bezbednosno obaveštenje.";
        if (p.RequireTruckCheck && !f.TruckChecked) return "Rad bez posade: pregled cisterne nije završen.";
        return null;
    }
}
