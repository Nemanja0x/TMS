using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Master podaci i oprema (3.2, 3.5).</summary>
public class MasterDataService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public MasterDataService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    /// <summary>Samo provera: sva pravila važe, a ništa se ne upisuje (pregled uvoza iz tabele).</summary>
    public bool DryRun { get; set; }
    private T Upsert<T>(T entity, string label) where T : Entity
    {
        if (DryRun) return entity;
        if (entity.Id == 0)
        {
            _store.Add(entity); _audit.Created(entity);
            _journal.Write(LogCategory.Operator, $"Dodato: {Names.Of<T>()} '{label}'.");
            return entity;
        }
        var stored = _store.Get<T>(entity.Id);
        Concurrency.Check(stored, entity.Version);
        var changes = Audit.Diff(stored, entity);          // pre Update: skladište posle toga prepisuje stari zapis novim
        _store.Update(entity);
        var saved = _store.Get<T>(entity.Id);
        _audit.Updated(saved, changes);
        _journal.Write(LogCategory.Operator, $"Izmenjeno: {Names.Of<T>()} '{label}'.");
        return saved;
    }
    private Company CompanyOfType(int id, CompanyType type, string field)
    {
        var c = _store.Find<Company>(id) ?? throw new TmsException($"Polje '{field}' je obavezno.");
        if (!c.Types.HasFlag(type)) throw new TmsException($"Kompanija '{c.Name}' nije tipa {type}.");
        return c;
    }

    public Company Save(Company c)
    {
        Guard.Required(c.Name, "Naziv");
        if (c.Types == CompanyType.None) throw new TmsException("Kompanija mora imati bar jedan tip.");
        if (c.Priority is < 1 or > 3) throw new TmsException("Prioritet mora biti 1, 2 ili 3.");
        return Upsert(c, c.Name);
    }
    public Material Save(Material m)
    {
        Guard.Required(m.Name, "Naziv"); Guard.Required(m.Uom, "Jedinica mere"); Guard.Required(m.DensityUom, "Jedinica mere gustine");
        CompanyOfType(m.OwnerId, CompanyType.Supplier, "Dobavljač");
        if (m.BioPercent is < 0 or > 100) throw new TmsException("Udeo biogoriva je od 0 do 100 %."); if (m.BioKind == BioKind.None) m.BioPercent = 0;
        return Upsert(m, m.Name);
    }
    public Product Save(Product p)
    {
        CompanyOfType(p.OwnerId, CompanyType.Supplier, "Dobavljač"); Guard.Required(p.Uom, "Jedinica mere");
        var materials = _store.Set<Material>().ToDictionary(m => m.Id);
        Guard.Run(() => ProductRules.Validate(p, materials));
        return Upsert(p, p.Name);
    }
    /// <summary>
    /// Čuva osobu. PIN se ne može pročitati, samo zameniti (<paramref name="newPin"/>) ili ukloniti (<paramref name="clearPin"/>);
    /// bez toga ostaje postojeći. Heš na prosleđenom zapisu se ne uzima u obzir, pa ga pozivalac ne može podmetnuti.
    /// </summary>
    public Person Save(Person p, string? newPin = null, bool clearPin = false)
    {
        Guard.Required(p.FirstName, "Ime"); Guard.Required(p.LastName, "Prezime");
        CompanyOfType(p.CarrierId, CompanyType.Carrier, "Prevoznik");
        var changePin = !string.IsNullOrWhiteSpace(newPin);
        if (changePin && clearPin) throw new TmsException("Zadajte novi PIN ili uklanjanje PIN-a, ne oba.");
        var pin = changePin ? PinRules.Check(newPin) : null;
        var stored = p.Id == 0 ? null : _store.Get<Person>(p.Id);
        if (stored is not null) Concurrency.Check(stored, p.Version);    // pre računanja heša
        p.PinHash = clearPin ? null : pin is not null ? PasswordHasher.Hash(pin) : stored?.PinHash;
        // Blokada zbog pogrešnih unosa ostaje pri običnoj izmeni osobe; nov ili uklonjen PIN je skida.
        var keepLock = stored is not null && !clearPin && pin is null;
        p.PinFailedAttempts = keepLock ? stored!.PinFailedAttempts : 0; p.PinLockedUntilUtc = keepLock ? stored!.PinLockedUntilUtc : null;
        return Upsert(p, p.FullName);
    }
    public TransportUnit Save(TransportUnit u)
    {
        Guard.Required(u.Name, "Ime"); Guard.Required(u.RegistrationNumber, "Registracioni broj"); Guard.Required(u.MassUom, "Jedinica mere mase");
        CompanyOfType(u.CarrierId, CompanyType.Carrier, "Prevoznik");
        Guard.Positive(u.TareKg, "Tara"); Guard.Positive(u.GrossKg, "Bruto težina");
        var rail = u.Kind is TransportUnitKind.Locomotive or TransportUnitKind.Wagon;
        if (!rail && !u.TopLoading && !u.BottomLoading) throw new TmsException("Mora se navesti način punjenja: gornje, donje ili oba.");
        if (u.Kind is TransportUnitKind.Trailer or TransportUnitKind.SemiTrailer && u.Compartments.Count == 0) throw new TmsException("Prikolica i poluprikolica moraju imati definisane komore.");
        if (u.Kind == TransportUnitKind.Wagon && u.Compartments.Count == 0) throw new TmsException("Vagon cisterna mora imati definisanu pregradu (kapacitet).");
        if (u.Compartments.GroupBy(c => c.Number).Any(g => g.Count() > 1)) throw new TmsException("Brojevi komora moraju biti jedinstveni.");
        if (u.Compartments.Any(c => c.CapacityL <= 0)) throw new TmsException("Kapacitet komore mora biti veći od nule.");
        if (_store.Set<TransportUnit>().Any(x => x.Id != u.Id && x.RegistrationNumber == u.RegistrationNumber)) throw TmsException.Conflict($"Registracija {u.RegistrationNumber} već postoji.");
        if (!string.IsNullOrWhiteSpace(u.TagSerial) && _store.Set<TransportUnit>().Any(x => x.Id != u.Id && x.TagSerial == u.TagSerial)) throw TmsException.Conflict("Identifikaciona oznaka je već dodeljena drugoj jedinici.");
        return Upsert(u, u.RegistrationNumber);
    }
    public Vehicle Save(Vehicle v)
    {
        CompanyOfType(v.CarrierId, CompanyType.Carrier, "Prevoznik");
        var truck = _store.Find<TransportUnit>(v.TruckId) ?? throw new TmsException("Polje 'Kamion' je obavezno.");
        if (truck.Kind != TransportUnitKind.Truck) throw new TmsException("Izabrana jedinica nije kamion.");
        foreach (var id in new[] { v.TrailerId, v.SemiTrailerId }.Where(i => i is not null)) _store.Get<TransportUnit>(id!.Value);
        return Upsert(v, truck.RegistrationNumber);
    }
    public Consist Save(Consist c)
    {
        CompanyOfType(c.CarrierId, CompanyType.Carrier, "Prevoznik");
        var loco = _store.Find<TransportUnit>(c.LocomotiveId) ?? throw new TmsException("Polje 'Lokomotiva' je obavezno.");
        if (loco.Kind != TransportUnitKind.Locomotive) throw new TmsException("Izabrana jedinica nije lokomotiva.");
        if (c.Wagons.Count == 0) throw new TmsException("Kompozicija mora imati bar jedan vagon.");
        if (c.Wagons.GroupBy(w => w.UnitId).Any(g => g.Count() > 1)) throw new TmsException("Isti vagon je naveden više puta.");
        foreach (var w in c.Wagons)
            if (_store.Find<TransportUnit>(w.UnitId) is not { Kind: TransportUnitKind.Wagon }) throw new TmsException($"Jedinica #{w.UnitId} nije vagon.");
        var n = 1;
        foreach (var w in c.Wagons.OrderBy(w => w.Sequence == 0 ? int.MaxValue : w.Sequence).ToList()) w.Sequence = n++;
        c.Wagons = c.Wagons.OrderBy(w => w.Sequence).ToList();
        if (string.IsNullOrWhiteSpace(c.Name)) c.Name = $"{loco.RegistrationNumber} + {c.Wagons.Count} VC";
        return Upsert(c, c.Name);
    }
    public Tank Save(Tank t)
    {
        Guard.Required(t.Name, "Naziv"); _store.Get<Material>(t.MaterialId); Guard.Positive(t.CapacityL, "Kapacitet");
        var old = _store.Find<Tank>(t.Id);
        if (old is not null && old.MaterialId != t.MaterialId && _store.Set<Sublot>().Any(s => s.TankId == t.Id && !s.Closed && s.RemainingQuantity > 0))
            throw TmsException.Conflict("Materijal rezervoara ne može da se menja dok u njemu ima otvorenih sublot-ova.");
        if (old is not null && !t.Commingled && _store.Set<Sublot>().Any(s => s.TankId == t.Id && !s.Closed && s.RemainingQuantity > 0 && s.OwnerId != t.OwnerId))
            throw TmsException.Conflict("U rezervoaru ima robe drugog vlasnika, pa mora ostati zajednički.");
        return Upsert(t, t.Name);
    }
    public Bay Save(Bay b)
    {
        Guard.Required(b.Name, "Naziv");
        if (b.MaxVehicles < 1) throw new TmsException("Maksimalan broj vozila mora biti bar 1.");
        return Upsert(b, b.Name);
    }
    public Arm Save(Arm a)
    {
        Guard.Required(a.Name, "Naziv"); _store.Get<Bay>(a.BayId);
        foreach (var t in a.Tanks)
        {
            var tank = _store.Get<Tank>(t.TankId);
            if (tank.MaterialId != t.MaterialId) throw new TmsException($"Rezervoar {tank.Name} ne sadrži materijal za koji se dodeljuje.");
        }
        return Upsert(a, a.Name);
    }

    public TransportUnit SetBlocked(int id, bool blocked, string? reason)
    {
        var u = _store.Get<TransportUnit>(id); var before = Audit.Copy(u);
        u.Blocked = blocked; u.BlockReason = blocked ? reason : null;
        _audit.Updated(before, u);
        _journal.Write(LogCategory.Operator, $"Vozilo {u.RegistrationNumber} {(blocked ? "blokirano" : "odblokirano")}{(blocked && reason is not null ? $": {reason}" : "")}.");
        return u;
    }

    public void Delete<T>(int id) where T : Entity
    {
        var e = _store.Get<T>(id);
        var used = e switch
        {
            Company => _store.Set<Order>().Any(o => o.PartnerId == id) || _store.Set<Shipment>().Any(s => s.CarrierId == id) || _store.Set<Material>().Any(m => m.OwnerId == id)
                       || _store.Set<Person>().Any(p => p.CarrierId == id) || _store.Set<TransportUnit>().Any(u => u.CarrierId == id)
                       || _store.Set<Quota>().Any(q => q.CustomerId == id) || _store.Set<CreditAccount>().Any(a => a.CustomerId == id) || _store.Set<Appointment>().Any(a => a.CarrierId == id)
                       || _store.Set<Sublot>().Any(s => s.OwnerId == id) || _store.Set<Tank>().Any(t => t.OwnerId == id) || _store.Set<Order>().Any(o => o.StockOwnerId == id) || _store.Set<ServiceContract>().Any(c => c.CustomerId == id)
                       || _store.Set<User>().Any(u => u.CompanyId == id) || _store.Set<LoadRequest>().Any(r => r.CompanyId == id) || _store.Set<OwnershipTransfer>().Any(t => t.FromOwnerId == id || t.ToOwnerId == id),
            Material => _store.Set<Tank>().Any(t => t.MaterialId == id) || _store.Set<Product>().ToList().Any(p => p.Components.Any(c => c.MaterialId == id)) || _store.Set<Order>().Any(o => o.MaterialId == id)
                        || _store.Set<QualitySpec>().Any(q => q.MaterialId == id) || _store.Set<QualityTest>().Any(q => q.MaterialId == id),
            Product => _store.Set<Order>().Any(o => o.ProductId == id) || _store.Set<Arm>().Any(a => a.ProductId == id) || _store.Set<Quota>().Any(q => q.ProductId == id),
            Person => _store.Set<Shipment>().Any(s => s.DriverId == id),
            TransportUnit => _store.Set<Vehicle>().Any(v => v.TruckId == id || v.TrailerId == id || v.SemiTrailerId == id)
                             || _store.Set<Consist>().ToList().Any(c => c.LocomotiveId == id || c.Wagons.Any(w => w.UnitId == id)),
            Consist => _store.Set<Shipment>().Any(s => s.ConsistId == id),
            Vehicle => _store.Set<Shipment>().Any(s => s.VehicleId == id) || _store.Set<Appointment>().Any(a => a.VehicleId == id),
            Tank => _store.Set<QualityTest>().Any(q => q.TankId == id) || _store.Set<Sublot>().Any(s => s.TankId == id) || _store.Set<Arm>().ToList().Any(a => a.Tanks.Any(t => t.TankId == id)),
            Bay => _store.Set<Arm>().Any(a => a.BayId == id),
            _ => false
        };
        if (used) throw TmsException.Conflict($"{Names.Of<T>()} se koristi u drugim zapisima i ne može se obrisati.");
        _audit.Deleted(e);
        _store.Remove(e);
        _journal.Write(LogCategory.Operator, $"Obrisano: {Names.Of<T>()} #{id}.");
    }
}

/// <summary>Prodajne porudžbine i porudžbenice (3.3.1, 3.3.2).</summary>
public class OrderService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public OrderService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    /// <summary>Samo provera, bez upisa (pregled uvoza iz tabele).</summary>
    public bool DryRun { get; set; }
    public Order Save(Order o)
    {
        var partner = _store.Find<Company>(o.PartnerId) ?? throw new TmsException(o.Type == OrderType.Sales ? "Polje 'Kupac' je obavezno." : "Polje 'Dobavljač' je obavezno.");
        Guard.Required(o.Uom, "Jedinica mere");
        if (o.Type == OrderType.Sales)
        {
            if (!partner.Types.HasFlag(CompanyType.Customer)) throw new TmsException($"Kompanija '{partner.Name}' nije kupac.");
            var p = _store.Find<Product>(o.ProductId) ?? throw new TmsException("Polje 'Proizvod' je obavezno.");
            if (p.State != MasterState.Valid) throw new TmsException($"Proizvod '{p.Name}' nije u stanju Važeći.");
            o.MaterialId = null;
        }
        else
        {
            if (!partner.Types.HasFlag(CompanyType.Supplier)) throw new TmsException($"Kompanija '{partner.Name}' nije dobavljač.");
            var m = _store.Find<Material>(o.MaterialId) ?? throw new TmsException("Polje 'Materijal' je obavezno.");
            if (m.State != MasterState.Valid) throw new TmsException($"Materijal '{m.Name}' nije u stanju Važeći.");
            o.ProductId = null; o.Contract = false;
        }
        if (!o.Contract) Guard.Positive(o.Quantity, "Količina");
        if (o.StockOwnerId is { } stockOwner) _store.Get<Company>(stockOwner);
        if (o.UnitPrice < 0) throw new TmsException("Cena ne može biti negativna.");
        if (o.Contract && o.ValidTo is null) throw new TmsException("Ugovorna porudžbina mora imati period važenja.");
        if (DryRun) return o.Id == 0 || _store.Get<Order>(o.Id).Status == OrderStatus.Created ? o : throw TmsException.Conflict("Porudžbina se može menjati samo u statusu Kreirana.");
        if (o.Id == 0)
        {
            o.Status = OrderStatus.Created; o.ProcessedQuantity = 0;
            _store.Add(o); _audit.Created(o);
            _journal.Write(LogCategory.Operator, $"Kreirana {(o.Type == OrderType.Sales ? "prodajna porudžbina" : "porudžbenica")} #{o.Id}.");
            return o;
        }
        var old = _store.Get<Order>(o.Id);
        Concurrency.Check(old, o.Version);
        if (old.Status != OrderStatus.Created) throw TmsException.Conflict("Porudžbina se može menjati samo u statusu Kreirana.");
        o.Type = old.Type; o.Status = old.Status; o.ProcessedQuantity = old.ProcessedQuantity;
        var changes = Audit.Diff(old, o);
        _store.Update(o);
        var saved = _store.Get<Order>(o.Id);
        _audit.Updated(saved, changes);
        return saved;
    }
    public Order SetLoaded(int id)
    {
        var o = _store.Get<Order>(id); var before = Audit.Copy(o);
        o.Status = OrderStatus.Loaded;
        _audit.Updated(before, o);
        _journal.Write(LogCategory.Operator, $"Porudžbina #{id} ručno postavljena u status Učitana.");
        return o;
    }
    public void Delete(int id)
    {
        var o = _store.Get<Order>(id);
        if (o.Status != OrderStatus.Created) throw TmsException.Conflict("Porudžbina se može obrisati samo u statusu Kreirana.");
        if (_store.Set<Shipment>().Any(s => s.Status != ShipmentStatus.Cancelled && s.OrderIds.Contains(id)))
            throw TmsException.Conflict("Porudžbina je vezana za nalog i ne može se obrisati.");
        _audit.Deleted(o);
        _store.Remove(o);
    }

    /// <summary>Količina koja je već raspoređena na naloge koji nisu poništeni.</summary>
    public decimal Allocated(int orderId, int? exceptShipmentId = null) =>
        _store.Set<Shipment>().Where(s => s.OrderIds.Contains(orderId) && s.Status != ShipmentStatus.Cancelled).ToList().Where(s => s.Id != exceptShipmentId)
            .SelectMany(s => s.Originals().Where(x => x.OrderId == orderId).Select(x => s.Status is ShipmentStatus.Loaded or ShipmentStatus.Processed ? x.LoadedQuantity : Math.Max(x.OrderedQuantity, x.LoadedQuantity))).Sum();

    /// <summary>Preračunava realizovanu količinu porudžbine iz svih naloga.</summary>
    public void Recalculate(int? orderId)
    {
        var o = _store.Find<Order>(orderId);
        if (o is null) return;
        var orderKey = o.Id;
        o.ProcessedQuantity = _store.Set<Shipment>().Where(s => s.OrderIds.Contains(orderKey) && s.Status != ShipmentStatus.Cancelled).ToList()
            .SelectMany(s => s.Originals()).Where(x => x.OrderId == o.Id).Sum(x => x.BookedVolumeL15 ?? x.LoadedQuantity);
        if (o.Status == OrderStatus.Created && o.ProcessedQuantity > 0) o.Status = OrderStatus.InProgress;
        if (o.Status == OrderStatus.InProgress && !o.Contract && o.ProcessedQuantity >= o.Quantity) o.Status = OrderStatus.Loaded;
        if (o.Status == OrderStatus.InProgress && o.ProcessedQuantity == 0) o.Status = OrderStatus.Created;
    }
}
