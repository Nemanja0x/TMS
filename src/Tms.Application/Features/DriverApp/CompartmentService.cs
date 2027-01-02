using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Šta je vozač izjavio o komori: poslednja roba i da li je oprana. Ima prednost nad istorijom iz servisa.</summary>
public record DeclaredCompartment(int CompartmentNo, int? ProductId, bool Cleaned);
public record CompartmentInfo(int Number, string Unit, decimal CapacityL, string? Previous, bool FromHistory);
public record CompartmentProposal(int ShipmentId, int Version, string Number, string Vehicle, bool Editable, List<CompartmentInfo> Compartments, CargoPlan Current, CargoPlan Proposal, IReadOnlyDictionary<int, string> Products, IReadOnlyDictionary<int, string> Orders);

/// <summary>Predlog rasporeda robe po komorama, po pravilima i bez modela. Operater ga prihvata, a menja se kroz isti nalog i iste provere kao ručni unos.</summary>
public class CompartmentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly ShipmentService _shipments; private readonly Records _records;
    public CompartmentService(ITmsStore store, Journal journal, Directory dir, ShipmentService shipments, Records records) { _store = store; _journal = journal; _dir = dir; _shipments = shipments; _records = records; }

    private (CargoProblem Problem, List<CompartmentInfo> Info) Problem(Shipment s, IReadOnlyList<DeclaredCompartment>? declared)
    {
        if (s.Type != ShipmentType.TruckLoading) throw new TmsException("Raspored po komorama se pravi samo za utovar kamiona.");
        var units = _dir.UnitsOf(s.VehicleId); var ids = units.Select(u => u.Id).ToList(); var limits = _store.Set<TankerLoadLimit>().Where(l => ids.Contains(l.UnitId)).ToList();
        // Poslednja roba iz servisa: poslednji utovar istog vozila na ovom terminalu. Ono što je vozilo nosilo drugde servis ne zna.
        var last = s.VehicleId is { } vehicle ? _store.Set<Shipment>().Where(x => x.VehicleId == vehicle && x.Id != s.Id && x.Type == ShipmentType.TruckLoading).OrderByDescending(x => x.Id).Take(20).ToList() : new();
        int? History(int number) => last.SelectMany(x => x.Loadable().Where(g => g.CompartmentNo == number && g.LoadedQuantity > 0)).FirstOrDefault()?.ProductId;
        var compartments = new List<CargoCompartment>(); var info = new List<CompartmentInfo>();
        foreach (var u in units)
            foreach (var c in u.Compartments.Where(c => compartments.All(x => x.Number != c.Number)).OrderBy(c => c.Number))
            {
                var said = declared?.FirstOrDefault(d => d.CompartmentNo == c.Number); var previous = said?.ProductId ?? History(c.Number);
                compartments.Add(new(c.Number, u.Id, c.CapacityL, c.MinQuantityL, previous, said?.Cleaned == true)); info.Add(new(c.Number, u.RegistrationNumber, c.CapacityL, _store.Find<Product>(previous)?.Name, said?.ProductId is null && previous is not null));
            }
        var lots = s.Originals().Where(x => x.OrderId is not null && x.ProductId is not null).GroupBy(x => (x.OrderId, x.ProductId)).Select(g => new CargoLot(g.Key.OrderId!.Value, g.Key.ProductId!.Value, g.Sum(x => x.OrderedQuantity))).ToList();
        var products = lots.Select(l => l.ProductId).Concat(compartments.Where(c => c.PreviousProductId is not null).Select(c => c.PreviousProductId!.Value)).Distinct().Select(id => _store.Get<Product>(id)).Select(p =>
            new CargoProduct(p.Id, p.Name, p.Density15, p.Components.Where(c => !c.IsAdditive).OrderByDescending(c => c.Percent).Select(c => _store.Find<Material>(c.MaterialId)?.Group).FirstOrDefault())).ToList();
        return (new(lots, products, units.Select(u => new CargoUnit(u.Id, u.RegistrationNumber, u.TareKg, u.GrossKg, limits.FirstOrDefault(l => l.UnitId == u.Id))).ToList(), compartments, _store.Set<CargoMixBan>().ToList()), info);
    }
    private static List<CompartmentFill> Fills(Shipment s) => s.Originals().Where(x => x.OrderId is not null && x.ProductId is not null).Select(x => new CompartmentFill(x.CompartmentNo, x.OrderId!.Value, x.ProductId!.Value, x.OrderedQuantity)).ToList();

    public CompartmentProposal Propose(int shipmentId, IReadOnlyList<DeclaredCompartment>? declared = null)
    {
        var s = _store.Get<Shipment>(shipmentId); var (problem, info) = Problem(s, declared); var current = Fills(s);
        return new(s.Id, s.Version, s.Number, _dir.Registration(s), s.Status == ShipmentStatus.Created && !_shipments.InOpenQueue(s.Id), info, CompartmentPlanner.Evaluate(problem, current), CompartmentPlanner.Propose(problem, current),
            problem.Products.ToDictionary(p => p.Id, p => p.Name), problem.Lots.Select(l => l.OrderId).Distinct().ToDictionary(id => id, id => _store.Find<Order>(id)?.ExternalId ?? $"#{id}"));
    }

    /// <summary>Operater prihvata raspored (i kada ga je doterao): ponovo se proverava, pa se upisuje kao izmena naloga.</summary>
    public Shipment Accept(int shipmentId, int version, IReadOnlyList<CompartmentFill> fills, IReadOnlyList<DeclaredCompartment>? declared)
    {
        var s = _store.Get<Shipment>(shipmentId); Concurrency.Check(s, version); var (problem, _) = Problem(s, declared);
        var plan = CompartmentPlanner.Evaluate(problem, fills);
        if (!plan.Acceptable) throw new TmsException("Raspored po komorama ne prolazi provere.", 409, plan.Findings.Where(f => f.Kind == CargoFindingKind.Blocks).Select(f => f.Text).ToArray());
        var copy = Audit.Copy(s); var old = s.Originals().ToList();
        copy.Segments = plan.Fills.GroupBy(f => (f.CompartmentNo, f.OrderId, f.ProductId)).Select((g, i) =>
        {
            var segment = Audit.Copy(s).Segments[s.Segments.IndexOf(old.First(x => x.OrderId == g.Key.OrderId && x.ProductId == g.Key.ProductId))];
            segment.Number = i + 1; segment.CompartmentNo = g.Key.CompartmentNo; segment.OrderedQuantity = g.Sum(f => f.QuantityL15); return segment;
        }).ToList();
        var saved = _shipments.Update(copy); _journal.Write(LogCategory.Operator, $"Nalog {saved.Number}: prihvaćen raspored robe po komorama.", saved.Id);
        return saved;
    }

    public TankerLoadLimit Save(TankerLoadLimit l)
    {
        _store.Get<TransportUnit>(l.UnitId); if (_store.Set<TankerLoadLimit>().Any(x => x.UnitId == l.UnitId && x.Id != l.Id)) throw TmsException.Conflict("Granice za ovo vozilo su već unete; izmenite postojeći zapis.");
        foreach (var p in new[] { l.MaxFillPercent, l.NoFillFromPercent, l.NoFillToPercent }) if (p is < 0 or > 100) throw new TmsException("Punjenje je procenat od 0 do 100.");
        if ((l.NoFillFromPercent is null) != (l.NoFillToPercent is null) || l.NoFillFromPercent >= l.NoFillToPercent) throw new TmsException("Zabranjen opseg punjenja mora imati početak manji od kraja.");
        if (new[] { l.FrontEmptyKg, l.RearEmptyKg, l.FrontMaxKg, l.RearMaxKg }.Any(x => x < 0)) throw new TmsException("Masa ne može biti negativna.");
        if (l.FrontPositionM is not null && l.FrontPositionM == l.RearPositionM) throw new TmsException("Prednji i zadnji oslonac ne mogu biti na istom mestu.");
        if (l.Positions.GroupBy(p => p.CompartmentNo).Any(g => g.Count() > 1)) throw new TmsException("Položaj iste komore je unet dva puta.");
        return _records.Save(l);
    }
    public CargoMixBan Save(CargoMixBan b)
    {
        _store.Get<Product>(b.FirstProductId); _store.Get<Product>(b.SecondProductId); if (b.FirstProductId == b.SecondProductId) throw new TmsException("Zabrana mešanja se odnosi na dva različita proizvoda.");
        return _records.Save(b);
    }
}
