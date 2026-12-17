namespace Tms.Domain.Rules;

public class DomainException : Exception { public DomainException(string message) : base(message) { } }

/// <summary>Pravila sastava proizvoda (3.2.3).</summary>
public static class ProductRules
{
    public static void Validate(Product product, IReadOnlyDictionary<int, Material> materials)
    {
        if (string.IsNullOrWhiteSpace(product.Name)) throw new DomainException("Naziv proizvoda je obavezan.");
        if (product.Density15 <= 0) throw new DomainException("Gustina proizvoda je obavezna.");
        if (product.Components.Count == 0) throw new DomainException("Proizvod mora imati bar jedan materijal.");
        foreach (var c in product.Components)
        {
            if (!materials.TryGetValue(c.MaterialId, out var m)) throw new DomainException($"Materijal {c.MaterialId} ne postoji.");
            if (m.State != MasterState.Valid) throw new DomainException($"Materijal '{m.Name}' nije u stanju Važeći.");
            if (m.OwnerId != product.OwnerId) throw new DomainException($"Materijal '{m.Name}' ne pripada istom vlasniku kao proizvod.");
        }
        var sum = product.Components.Where(c => !c.IsAdditive).Sum(c => c.Percent);
        if (sum != 100m) throw new DomainException($"Zbir udela materijala mora biti 100 % (aditivi se ne računaju); trenutno je {sum} %.");
    }
}

/// <summary>Statusi naloga i dozvoljene ručne promene (3.4.1, slika 3-42).</summary>
public static class ShipmentStateMachine
{
    public static bool IsEditable(Shipment s) => s.Status == ShipmentStatus.Created;

    /// <summary>Proverava ručnu promenu statusa koju traži operater.</summary>
    public static void EnsureManualTransition(Shipment s, ShipmentStatus target, int transactionCount)
    {
        var ok = (s.Status, target) switch
        {
            (ShipmentStatus.PartiallyLoaded, ShipmentStatus.Created) => transactionCount == 0,
            (ShipmentStatus.InProgress, ShipmentStatus.Created) => transactionCount == 0,
            (ShipmentStatus.PartiallyLoaded, ShipmentStatus.Loaded) => transactionCount > 0,
            (ShipmentStatus.Loaded, ShipmentStatus.PartiallyLoaded) => true,
            (ShipmentStatus.Loaded, ShipmentStatus.Processed) => true,
            (ShipmentStatus.Processed, ShipmentStatus.Loaded) => true,
            (ShipmentStatus.Error, ShipmentStatus.PartiallyLoaded) => true,
            (ShipmentStatus.Created, ShipmentStatus.Cancelled) => true,
            _ => false
        };
        if (ok) return;
        if (target == ShipmentStatus.Created && transactionCount > 0)
            throw new DomainException("Nalog ima izvršene transakcije; pre vraćanja u status Kreirano transakcije se moraju obrisati.");
        if (target == ShipmentStatus.Loaded && transactionCount == 0)
            throw new DomainException("Nalog nema nijednu transakciju, pa ne može ručno u status Utovareno.");
        throw new DomainException($"Promena statusa {s.Status} -> {target} nije dozvoljena.");
    }

    /// <summary>Status naloga posle transakcije: sve točive stavke gotove -> Utovareno, inače Delimično utovareno.</summary>
    public static ShipmentStatus AfterTransaction(Shipment s) =>
        s.Loadable().All(x => x.Status == SegmentStatus.Done) ? ShipmentStatus.Loaded : ShipmentStatus.PartiallyLoaded;
}

/// <summary>Kontrolni segmenti i raspodela utočene količine (Dodatak A 5.1; procedura utovara korak 07.2).</summary>
public static class ControlSegments
{
    /// <summary>Za svaku komoru sa više naloga pravi kontrolni segment koji je zbir tih naloga.</summary>
    public static void Build(Shipment shipment)
    {
        shipment.Segments.RemoveAll(s => s.IsControl);
        foreach (var s in shipment.Segments) s.ControlNumber = null;
        var next = shipment.Segments.Count == 0 ? 1 : shipment.Segments.Max(s => s.Number) + 1;
        foreach (var group in shipment.Segments.GroupBy(s => s.CompartmentNo).Where(g => g.Count() > 1).ToList())
        {
            var products = group.Select(s => s.ProductId ?? -s.MaterialId).Distinct().Count();
            if (products > 1) throw new DomainException($"Komora {group.Key}: svi nalozi za istu komoru moraju imati isti proizvod.");
            var first = group.First();
            var control = new Segment
            {
                Number = next++, IsControl = true, CompartmentNo = group.Key, ProductId = first.ProductId, MaterialId = first.MaterialId,
                PartnerId = first.PartnerId, OrderedQuantity = group.Sum(s => s.OrderedQuantity), TankId = first.TankId
            };
            foreach (var s in group) s.ControlNumber = control.Number;
            shipment.Segments.Add(control);
        }
    }

    /// <summary>
    /// Istovar vagona (Dodatak A 5.2): svi vagoni sa istim materijalom spajaju se u jedan kontrolni segment,
    /// jer se cela kompozicija istovara odjednom preko jednog računara protoka.
    /// </summary>
    public static void BuildForRailReceipt(Shipment shipment)
    {
        shipment.Segments.RemoveAll(s => s.IsControl);
        foreach (var s in shipment.Segments) s.ControlNumber = null;
        var next = shipment.Segments.Count == 0 ? 1 : shipment.Segments.Max(s => s.Number) + 1;
        foreach (var group in shipment.Segments.GroupBy(s => s.MaterialId).ToList())
        {
            var first = group.First();
            var control = new Segment { Number = next++, IsControl = true, CompartmentNo = 0, MaterialId = first.MaterialId, PartnerId = first.PartnerId, OrderedQuantity = group.Sum(s => s.OrderedQuantity), TankId = first.TankId };
            foreach (var s in group) s.ControlNumber = control.Number;
            shipment.Segments.Add(control);
        }
    }

    public record Share(int SegmentNumber, decimal NetL15, decimal GrossL, decimal MassKg, bool Corrective);

    /// <summary>
    /// Raspodela ukupno utočene količine na originalne naloge u komori:
    /// VIP/avansni i svi standardni osim poslednjeg dobijaju tačno naručenu količinu u L15,
    /// poslednji standardni (korigujući) dobija ostatak. Bruto zapremina i masa dele se srazmerno L15.
    /// </summary>
    public static IReadOnlyList<Share> Distribute(IReadOnlyList<Segment> originals, decimal netL15, decimal grossL, decimal massKg)
    {
        if (originals.Count == 0) throw new DomainException("Nema naloga za raspodelu.");
        var ordered = originals.OrderBy(s => s.Number).ToList();
        // Korigujući nalog: poslednji koji nije VIP/avansni; ako su svi VIP, poslednji u komori.
        var corrective = ordered.LastOrDefault(s => !s.ExactQuantity) ?? ordered[^1];
        var exactTotal = ordered.Where(s => s != corrective).Sum(s => s.OrderedQuantity);
        var result = new List<Share>();
        if (netL15 < exactTotal)
        {
            // Utočeno je manje od zbira tačnih naloga (prekinut utovar): puni se redom dok ima količine.
            var left = netL15;
            foreach (var s in ordered)
            {
                var q = Math.Min(left, s.OrderedQuantity);
                left -= q;
                result.Add(Make(s, q));
            }
            return result;
        }
        foreach (var s in ordered)
            result.Add(Make(s, s == corrective ? netL15 - exactTotal : s.OrderedQuantity));
        return result;

        Share Make(Segment s, decimal q)
        {
            var ratio = netL15 == 0 ? 0 : q / netL15;
            return new Share(s.Number, q, Math.Round(grossL * ratio, 1), Math.Round(massKg * ratio, 1), s == corrective);
        }
    }
}

/// <summary>Izbor sublot-a pri otpremi (3.8.1).</summary>
public static class SublotAllocator
{
    /// <summary>Najstariji aktivan sublot u rezervoaru koji ima dovoljno preostale količine; null ako takvog nema.</summary>
    public static Sublot? Pick(IEnumerable<Sublot> sublots, int tankId, int materialId, decimal quantity) =>
        sublots.Where(s => s.TankId == tankId && s.MaterialId == materialId && s.Active && !s.Closed && s.RemainingQuantity >= quantity)
               .OrderBy(s => s.CreatedUtc).ThenBy(s => s.Id).FirstOrDefault();

    public static void Draw(Sublot sublot, decimal quantity)
    {
        if (quantity <= 0) throw new DomainException("Količina mora biti veća od nule.");
        if (sublot.Closed || !sublot.Active) throw new DomainException($"Sublot {sublot.Number} nije aktivan.");
        if (sublot.RemainingQuantity < quantity) throw new DomainException($"Sublot {sublot.Number} nema dovoljno preostale količine.");
        sublot.RemainingQuantity -= quantity;
    }
}

/// <summary>Provere pre otvaranja naloga vozaču (procedura utovara, korak 01.3 i 03).</summary>
public static class AdmissionRules
{
    public static List<string> Check(Shipment shipment, Person? driver, IReadOnlyList<TransportUnit> units, DateTime nowUtc)
    {
        var errors = new List<string>();
        if (shipment.Status == ShipmentStatus.Cancelled) errors.Add("Nalog je poništen.");
        if (shipment.ValidFrom is { } from && nowUtc < from) errors.Add("Nalog još nije važeći.");
        if (shipment.ValidTo is { } to && nowUtc > to) errors.Add("Nalogu je istekla važnost.");
        if (driver is null) errors.Add("Vozač nije definisan na nalogu.");
        else
        {
            if (driver.Blocked) errors.Add($"Vozač {driver.FullName} je blokiran.");
            if (driver.AdrValidUntil is { } adr && adr < nowUtc) errors.Add($"Vozaču {driver.FullName} je istekao ADR.");
        }
        if (units.Count == 0) errors.Add("Vozilo nije definisano na nalogu.");
        foreach (var u in units)
        {
            if (u.Blocked) errors.Add($"Vozilo {u.RegistrationNumber} je blokirano{(u.BlockReason is null ? "" : $" ({u.BlockReason})")}.");
            if (u.AdrValidUntil is { } adr && adr < nowUtc) errors.Add($"Vozilu {u.RegistrationNumber} je istekao ADR.");
        }
        var compartments = units.SelectMany(u => u.Compartments).ToList();
        foreach (var seg in shipment.Loadable())
        {
            var c = compartments.FirstOrDefault(x => x.Number == seg.CompartmentNo);
            if (c is null) { errors.Add($"Komora {seg.CompartmentNo} ne postoji na vozilu."); continue; }
            if (seg.OrderedQuantity > c.CapacityL) errors.Add($"Komora {seg.CompartmentNo}: naručeno {seg.OrderedQuantity:0} L, kapacitet {c.CapacityL:0} L.");
            if (c.MinQuantityL > 0 && seg.OrderedQuantity < c.MinQuantityL) errors.Add($"Komora {seg.CompartmentNo}: količina je ispod minimalne ({c.MinQuantityL:0} L).");
        }
        return errors;
    }
}

/// <summary>
/// Poređenje izmerene i deklarisane količine pri prijemu (izveštaj "Obračun zaprimljene količine").
/// Razlika = deklarisano - izmereno; procenat je apsolutna razlika u odnosu na deklarisano.
/// </summary>
public record Deviation(decimal? MeasuredL15, decimal? MeasuredKg, decimal? DiffL15, decimal? DiffKg, decimal? Percent, bool? ExceedsAllowed);
public static class DeviationCheck
{
    public static Deviation Compare(decimal declaredL15, decimal? declaredKg, decimal? measuredL15, decimal? measuredKg, decimal allowedPercent)
    {
        decimal? diffL = measuredL15 is null ? null : declaredL15 - measuredL15;
        decimal? diffKg = measuredKg is null || declaredKg is null ? null : declaredKg - measuredKg;
        decimal? percent = diffL is null || declaredL15 <= 0 ? null : Math.Round(Math.Abs(diffL.Value) / declaredL15 * 100m, 2);
        return new Deviation(measuredL15, measuredKg, diffL, diffKg, percent, percent is null ? null : percent > allowedPercent);
    }
    public static decimal Allowed(decimal declared, decimal allowedPercent) => Math.Round(declared * allowedPercent / 100m, 3);
}

/// <summary>Obračun po železničkoj vagi: neto masa i zapremina na 15 °C iz mase i gustine.</summary>
public static class RailWeighing
{
    public static decimal NetKg(Segment s)
    {
        if (s.WeighedGrossKg is null || s.WeighedTareKg is null) throw new DomainException($"Vagon na segmentu {s.Number} nema oba vaganja (bruto i tara).");
        var net = s.WeighedGrossKg.Value - s.WeighedTareKg.Value;
        if (net <= 0) throw new DomainException($"Segment {s.Number}: bruto masa mora biti veća od tare.");
        return net;
    }
    public static decimal VolumeL15(decimal netKg, decimal density15)
    {
        if (density15 <= 0) throw new DomainException("Gustina na 15 °C nije poznata; unesite laboratorijsku ili deklarisanu gustinu.");
        return Math.Round(netKg / density15 * 1000m, 0);
    }
}
