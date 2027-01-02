using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkciju: vozač na telefonu i utovar bez posade. Sve granice su izmišljen primer.</summary>
internal static class DriverAppDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        var store = sp.GetRequiredService<ITmsStore>(); var links = sp.GetRequiredService<DriverLinkService>(); var cargo = sp.GetRequiredService<CompartmentService>(); var unattended = sp.GetRequiredService<UnattendedService>();
        string X(string sr, string en) => language == "sr" ? sr : en;
        links.Save(new DriverAppSettings
        {
            PublicUrl = "http://localhost:5080", LinkHours = 24,
            SafetyText = "Primer teksta, zameniti tekstom terminala.\n\nNosite zaštitnu opremu. Motor je ugašen dok se toči. Pušenje i telefon na ostrvu nisu dozvoljeni. Ako nešto curi, pritisnite dugme za hitno zaustavljanje i udaljite se.",
            SafetyTextEn = "Sample text, replace with the terminal's own.\n\nWear protective equipment. Keep the engine off while loading. No smoking or phones at the bay. If anything leaks, press the emergency stop and move away."
        });
        var units = store.Set<TransportUnit>().Where(u => u.Kind == TransportUnitKind.Truck).OrderBy(u => u.Id).ToList(); var products = store.Set<Product>().OrderBy(p => p.Id).ToList(); if (units.Count == 0 || products.Count < 2) return;
        cargo.Save(new TankerLoadLimit
        {
            UnitId = units[0].Id, MaxFillPercent = 97, LoadTemperatureC = 20, FrontPositionM = 0, RearPositionM = 6, FrontEmptyKg = 7000, RearEmptyKg = 7000, FrontMaxKg = 16000, RearMaxKg = 26000, Note = X("Izmišljen primer", "Invented example"),
            Positions = units[0].Compartments.Select((c, i) => new CompartmentPosition { CompartmentNo = c.Number, CenterM = 1.5m + i * 1.5m }).ToList()
        });
        cargo.Save(new CargoMixBan { Kind = CargoBanKind.AfterInCompartment, FirstProductId = products[1].Id, SecondProductId = products[0].Id, Reason = X("Primer: posle benzina u istu komoru ne ide dizel dok se ne opere.", "Example: no diesel after petrol in the same compartment until it is cleaned.") });
        unattended.Save(new UnattendedPlan
        {
            Name = X("Noćni rad - primer", "Night operation - example"), Active = false, Days = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday }, ProductIds = { products[0].Id }, CarrierIds = { units[0].CarrierId }, MaxQuantityL15 = 30_000,
            DutyName = X("Dežurni operater", "Duty operator"), DutyPhone = "000 111", EscalationName = X("Šef terminala", "Terminal manager"), EscalationPhone = "000 222"
        });
    }
}
