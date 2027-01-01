using Tms.Domain;

namespace Tms.Application;

public record BioLotView(BioLot Lot, decimal RemainingL15);
public record BioClaimInput(DateOnly Day, BioKind Kind, int OwnerId, int PartnerId, decimal QuantityL15, int? LotId, string? Note);
/// <param name="Physical">Koliko biogoriva vlasnik stvarno ima na terminalu na kraju perioda.</param>
/// <param name="Excess">Potvrde koje na kraju perioda nisu pokrivene robom; ne prenose se dalje.</param>
public record BioBalance(int OwnerId, string Owner, BioKind Kind, decimal Opening, decimal Received, decimal Claimed, decimal Closing, decimal Physical, decimal Excess);

/// <summary>
/// Poreklo biogoriva po bilansu mase: roba se na terminalu meša, a potvrde o održivosti se vode odvojeno. Izdati se može samo ono što je primljeno,
/// a najviše onoliko koliko je kupcu stvarno isporučeno biogoriva u toj robi ili čistog goriva u koje je umešano.
/// </summary>
public class BioService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly OwnershipService _ownership; private readonly TerminalService _terminal; private readonly DocumentService _documents;
    public BioService(ITmsStore store, Journal journal, Directory dir, Records records, OwnershipService ownership, TerminalService terminal, DocumentService documents) { _store = store; _journal = journal; _dir = dir; _records = records; _ownership = ownership; _terminal = terminal; _documents = documents; }
    /// <summary>Energija fosilnog goriva sa kojom se poredi ušteda, g CO2eq/MJ (Direktiva 2018/2001, Prilog V).</summary>
    public const decimal FossilComparator = 94m;
    public static decimal Saving(decimal ghg) => Math.Round((FossilComparator - ghg) / FossilComparator * 100m, 1);

    private Dictionary<int, decimal> Used(DateOnly? before = null) => _store.Set<BioClaim>().Where(c => !c.Cancelled).ToList().Where(c => before is null || c.Day < before).SelectMany(c => c.Parts).GroupBy(p => p.LotId).ToDictionary(g => g.Key, g => g.Sum(p => p.QuantityL15));
    public List<BioLotView> Lots() { var used = Used(); return _store.Set<BioLot>().OrderByDescending(l => l.Id).Take(500).ToList().Select(l => new BioLotView(l, l.Revoked ? 0 : l.QuantityL15 - used.GetValueOrDefault(l.Id))).ToList(); }

    public BioLot Save(BioLot l)
    {
        Guard.Required(l.Number, "Broj potvrde"); Guard.Required(l.Feedstock, "Sirovina"); Guard.Positive(l.QuantityL15, "Količina"); Guard.Positive(l.MjPerL, "Energija po litru"); _store.Get<Company>(l.OwnerId); if (l.Kind == BioKind.None) throw new TmsException("Izaberite vrstu biogoriva.");
        if (l.ReceivedOn == default) throw new TmsException("Datum prijema potvrde je obavezan."); l.Number = l.Number.Trim();
        if (_store.Set<BioLot>().Any(x => x.Id != l.Id && x.Number == l.Number && x.SupplierId == l.SupplierId)) throw TmsException.Conflict("Ta potvrda je već upisana.");
        var used = l.Id == 0 ? 0 : Used().GetValueOrDefault(l.Id);
        if (used > 0)
        {
            var old = _store.Get<BioLot>(l.Id);
            if (l.Revoked) throw TmsException.Conflict("Po ovoj potvrdi su već izdate potvrde kupcima; prvo ih poništite.");
            if (l.QuantityL15 < used || l.Kind != old.Kind || l.OwnerId != old.OwnerId || l.GhgGPerMj != old.GhgGPerMj || l.MjPerL != old.MjPerL) throw TmsException.Conflict("Po ovoj potvrdi su već izdate potvrde kupcima; menjaju se samo opisni podaci.");
        }
        return _records.Save(l);
    }
    public void Delete(int id) { if (Used().GetValueOrDefault(id) > 0) throw TmsException.Conflict("Po ovoj potvrdi su već izdate potvrde kupcima; prvo ih poništite."); _records.Delete<BioLot>(id); }

    /// <summary>Isporučeno kupcu iz zalihe vlasnika: sva roba u čijem je sastavu ta vrsta biogoriva.</summary>
    private decimal Delivered(BioKind kind, int owner, int partner, DateOnly until)
    {
        var end = _terminal.ToUtc(until.AddDays(1).ToDateTime(TimeOnly.MinValue)); var materials = _store.Set<Material>().Where(m => m.BioKind == kind && m.BioPercent > 0).ToDictionary(m => m.Id, m => m.BioPercent); decimal sum = 0;
        foreach (var t in _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.ShipmentId != 0 && t.EndedUtc < end).ToList())
        {
            var s = _store.Find<Shipment>(t.ShipmentId); var seg = s?.Segments.FirstOrDefault(x => x.Number == t.SegmentNumber); if (seg is null) continue;
            var items = seg.IsControl ? s!.Segments.Where(x => x.ControlNumber == seg.Number).ToList() : new List<Segment> { seg }; var total = items.Sum(x => x.OrderedQuantity); if (total <= 0) continue;
            var share = items.Where(x => x.PartnerId == partner).Sum(x => x.OrderedQuantity) / total; if (share == 0) continue;
            sum += share * t.Draws.Where(d => materials.ContainsKey(d.MaterialId) && (d.ForOwnerId ?? _store.Find<Sublot>(d.SublotId)?.OwnerId) == owner).Sum(d => d.Quantity * materials[d.MaterialId] / 100m);
        }
        return sum;
    }

    public BioClaim Claim(BioClaimInput input)
    {
        Guard.Positive(input.QuantityL15, "Količina"); _store.Get<Company>(input.OwnerId); _store.Get<Company>(input.PartnerId); if (input.Day == default) throw new TmsException("Datum je obavezan.");
        if (input.Day > DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now))) throw new TmsException("Potvrda se ne izdaje unapred.");
        var claimed = _store.Set<BioClaim>().Where(c => !c.Cancelled && c.Kind == input.Kind && c.OwnerId == input.OwnerId && c.PartnerId == input.PartnerId).Sum(c => c.QuantityL15); var free = Math.Floor(Delivered(input.Kind, input.OwnerId, input.PartnerId, input.Day) - claimed);
        if (input.QuantityL15 > free) throw TmsException.Conflict($"Kupcu je isporučeno još {Math.Max(0, free):0} L ovog biogoriva bez potvrde; potvrda ne može biti veća.");
        // Najpre se troše najstarije potvrde.
        var used = Used(); var left = input.QuantityL15; var parts = new List<(BioLot Lot, decimal Quantity)>();
        foreach (var lot in _store.Set<BioLot>().Where(l => l.Kind == input.Kind && l.OwnerId == input.OwnerId && !l.Revoked && l.ReceivedOn <= input.Day && (input.LotId == null || l.Id == input.LotId)).OrderBy(l => l.ReceivedOn).ThenBy(l => l.Id).ToList())
        { var take = Math.Min(left, lot.QuantityL15 - used.GetValueOrDefault(lot.Id)); if (take > 0) { parts.Add((lot, take)); left -= take; } if (left == 0) break; }
        if (left > 0) throw TmsException.Conflict($"Primljene potvrde pokrivaju {input.QuantityL15 - left:0} L, a traži se {input.QuantityL15:0} L.");
        var energy = parts.Sum(p => p.Quantity * p.Lot.MjPerL);
        var c = _store.Add(new BioClaim { Number = $"PO-{_store.Set<BioClaim>().Count() + 1:000000}", Day = input.Day, Kind = input.Kind, OwnerId = input.OwnerId, PartnerId = input.PartnerId, QuantityL15 = input.QuantityL15, EnergyMj = Math.Round(energy, 0), GhgGPerMj = Math.Round(parts.Sum(p => p.Quantity * p.Lot.MjPerL * p.Lot.GhgGPerMj) / energy, 2),
            Parts = parts.Select(p => new BioClaimPart { LotId = p.Lot.Id, QuantityL15 = p.Quantity }).ToList(), Note = input.Note?.Trim() });
        c.DocumentId = _documents.BioCertificate(c, parts).Id;
        _journal.Write(LogCategory.Operator, $"Izdata potvrda o poreklu biogoriva {c.Number}: {c.QuantityL15:0} L15, {_dir.Name<Company>(c.PartnerId)}.");
        return c;
    }
    public BioClaim Cancel(int id, string? reason)
    {
        var c = _store.Get<BioClaim>(id); Guard.Required(reason, "Razlog"); if (c.Cancelled) throw TmsException.Conflict("Potvrda je već poništena."); var before = Audit.Copy(c);
        c.Cancelled = true; c.Note = reason!.Trim(); _records.Changed(before, c, $"Poništena potvrda o poreklu biogoriva {c.Number}. Razlog: {c.Note}");
        return c;
    }

    /// <summary>Bilans mase za period, po vlasniku i vrsti biogoriva. Preko granice perioda prelazi samo ono što je pokriveno robom.</summary>
    public List<BioBalance> Balance(DateOnly from, DateOnly to)
    {
        if (to < from) throw new TmsException("Kraj perioda je pre početka."); var lots = _store.Set<BioLot>().Where(l => !l.Revoked).ToList(); var claims = _store.Set<BioClaim>().Where(c => !c.Cancelled).ToList();
        DateTime a = _terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)); var materials = _store.Set<Material>().Where(m => m.BioKind != BioKind.None && m.BioPercent > 0).ToDictionary(m => m.Id);
        var physical = _ownership.Balance(a, b).Where(x => materials.ContainsKey(x.MaterialId)).GroupBy(x => (x.OwnerId, materials[x.MaterialId].BioKind)).ToDictionary(g => g.Key, g => g.Sum(x => x.Closing * materials[x.MaterialId].BioPercent / 100m));
        return lots.Select(l => (l.OwnerId, l.Kind)).Concat(physical.Keys).Distinct().OrderBy(k => k.OwnerId).ThenBy(k => k.Item2).Select(k =>
        {
            var mine = lots.Where(l => (l.OwnerId, l.Kind) == k).ToList(); var given = claims.Where(c => (c.OwnerId, c.Kind) == k).ToList();
            var opening = mine.Where(l => l.ReceivedOn < from).Sum(l => l.QuantityL15) - given.Where(c => c.Day < from).Sum(c => c.QuantityL15); var received = mine.Where(l => l.ReceivedOn >= from && l.ReceivedOn <= to).Sum(l => l.QuantityL15); var claimed = given.Where(c => c.Day >= from && c.Day <= to).Sum(c => c.QuantityL15);
            var stock = Math.Round(physical.GetValueOrDefault(k), 1); var closing = opening + received - claimed;
            return new BioBalance(k.OwnerId, _dir.Name<Company>(k.OwnerId), k.Item2, opening, received, claimed, closing, stock, Math.Max(0, closing - Math.Max(0, stock)));
        }).ToList();
    }
}
