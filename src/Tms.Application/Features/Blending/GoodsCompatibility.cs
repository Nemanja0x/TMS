using Tms.Domain;

namespace Tms.Application;

public record ChangeoverInput(int TankId, int ToMaterialId, string? Reason);
public record StepInput(int Index, bool Done, int Version);
public record ChangeoverFinish(string? CertificateNumber, string? CertificateBy, DateOnly? CertificateDate, int Version);
public record PastGoods(int MaterialId, string Material, DateTime FirstUtc, DateTime LastUtc);
public record ChangeoverView(TankChangeover Changeover, string Tank, string From, string To, List<PastGoods> LastGoods);
public record LastCargo(int? MaterialId, string Name, DateTime AtUtc, string Source, string? Certificate, DateTime? CleanedUtc);
public record CargoCheck(int Compartment, string? Unit, string Product, LastCargo? Last, CompatibilityVerdict? Verdict, string? Problem);

/// <summary>
/// Prethodni teret po komori. Poslednji teret se čita iz točenja na ovom terminalu i iz izjava; za ono što se desilo drugde terminal zna samo ako neko to upiše.
/// Zove se iz utovara, pa čita samo skladište.
/// </summary>
public static class CargoGate
{
    /// <summary>Roba po kojoj se proizvod poredi u matrici: osnovna komponenta sa najvećim udelom.</summary>
    public static int? MainMaterial(Product product) => product.Components.Where(c => !c.IsAdditive).OrderByDescending(c => c.Percent).FirstOrDefault()?.MaterialId;

    public static TransportUnit? Unit(ITmsStore store, Shipment s, Segment seg)
    {
        if (seg.WagonId is { } wagon) return store.Find<TransportUnit>(wagon);
        if (s.VehicleId is not { } id || store.Find<Vehicle>(id) is not { } v) return null;
        return new int?[] { v.TruckId, v.TrailerId, v.SemiTrailerId }.Where(x => x is not null).Select(x => store.Find<TransportUnit>(x!.Value)).FirstOrDefault(u => u is not null && u.Compartments.Any(c => c.Number == seg.CompartmentNo));
    }

    public static LastCargo? Last(ITmsStore store, int unitId, int compartment)
    {
        var vehicles = store.Set<Vehicle>().Where(v => v.TruckId == unitId || v.TrailerId == unitId || v.SemiTrailerId == unitId).Select(v => (int?)v.Id).ToList();
        LastCargo? loaded = null;
        var wagon = store.Find<TransportUnit>(unitId)?.Kind == TransportUnitKind.Wagon;
        foreach (var s in wagon ? store.Set<Shipment>().Where(s => s.ConsistId != null).OrderByDescending(s => s.Id).Take(300).ToList() : store.Set<Shipment>().Where(s => vehicles.Contains(s.VehicleId)).OrderByDescending(s => s.Id).Take(50).ToList())
        {
            var numbers = s.Segments.Where(x => wagon ? x.WagonId == unitId : x.CompartmentNo == compartment).Select(x => x.Number).ToList(); if (numbers.Count == 0) continue;
            var t = store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList().Where(t => numbers.Contains(t.SegmentNumber) && t.GrossVolumeL + t.NetVolumeL15 > 0).OrderByDescending(t => t.EndedUtc).FirstOrDefault();
            if (t is null || loaded is not null && loaded.AtUtc >= t.EndedUtc) continue;
            var product = t.ProductId is { } p ? store.Find<Product>(p) : null; var material = product is null ? t.MaterialId : MainMaterial(product);
            loaded = new(material, product?.Name ?? (material is { } m ? store.Find<Material>(m)?.Name : null) ?? "?", t.EndedUtc, s.Number, null, null);
        }
        var d = store.Set<CargoDeclaration>().Where(d => d.UnitId == unitId && d.CompartmentNo == compartment).OrderByDescending(d => d.Id).FirstOrDefault();
        if (d is null || loaded is not null && loaded.AtUtc > (d.CleanedUtc ?? d.UnloadedUtc ?? d.AtUtc)) return loaded;
        // Izjava bez robe potvrđuje samo čišćenje; prethodni teret ostaje onaj poslednji poznat.
        if (d.MaterialId is null && string.IsNullOrWhiteSpace(d.Cargo)) return loaded is null ? null : loaded with { Certificate = d.CleaningCertificate, CleanedUtc = d.CleanedUtc };
        return new(d.MaterialId, d.MaterialId is { } id ? store.Find<Material>(id)?.Name ?? "?" : d.Cargo!, d.UnloadedUtc ?? d.AtUtc, "izjava", d.CleaningCertificate, d.CleanedUtc);
    }

    public static CompatibilityRule? Rule(ITmsStore store, int previous, int next, CompatibilityScope scope)
        => store.Set<CompatibilityRule>().Where(r => r.PreviousMaterialId == previous && r.NextMaterialId == next && (r.Scope == CompatibilityScope.Both || r.Scope == scope)).ToList().OrderByDescending(r => r.Scope == scope).FirstOrDefault();

    public static CargoCheck Check(ITmsStore store, Shipment s, Segment seg, Product product)
    {
        var unit = Unit(store, s, seg); var last = unit is null ? null : Last(store, unit.Id, seg.CompartmentNo); var next = MainMaterial(product); CompatibilityVerdict? verdict = null;
        CargoCheck Result(string? problem) => new(seg.CompartmentNo, unit?.RegistrationNumber, product.Name, last, verdict, problem);
        if (unit is null) return Result($"Komora {seg.CompartmentNo}: vozilo nije u matičnim podacima, pa prethodni teret nije poznat.");
        if (last is null) return Result($"Komora {seg.CompartmentNo}: prethodni teret nije poznat. Upišite izjavu o prethodnom teretu.");
        if (last.MaterialId is { } same && same == next) { verdict = CompatibilityVerdict.Allowed; return Result(null); }
        if (last.MaterialId is null || next is null || Rule(store, last.MaterialId.Value, next.Value, CompatibilityScope.Compartment) is not { } rule) return Result($"Komora {seg.CompartmentNo}: za prethodni teret {last.Name} i robu {product.Name} spojivost nije upisana.");
        verdict = rule.Verdict;
        return rule.Verdict switch
        {
            CompatibilityVerdict.Allowed => Result(null),
            CompatibilityVerdict.Forbidden => Result($"Komora {seg.CompartmentNo}: posle robe {last.Name} ne sme da se toči {product.Name}."),
            _ => last.CleanedUtc is not null && !string.IsNullOrWhiteSpace(last.Certificate) ? Result(null) : Result($"Komora {seg.CompartmentNo}: posle robe {last.Name} traži se potvrda o čišćenju.")
        };
    }
    /// <summary>Uslov pre utovara; podrazumevano je isključen u podešavanjima mešanja.</summary>
    public static void Ensure(ITmsStore store, Shipment s, Segment seg, Product product)
    {
        if (!store.Set<BlendSettings>().Any(x => x.PreviousCargoCheck)) return;
        if (Check(store, s, seg, product).Problem is { } problem) throw TmsException.Conflict(problem);
    }
}

/// <summary>Matrica spojivosti, promena robe u rezervoaru sa koracima čišćenja i izjave o prethodnom teretu.</summary>
public class GoodsCompatibilityService
{
    private readonly BlendKit _kit; private readonly StockService _stock; private readonly ITankGauging _gauging;
    public GoodsCompatibilityService(BlendKit kit, StockService stock, ITankGauging gauging) { _kit = kit; _stock = stock; _gauging = gauging; }

    public List<CompatibilityRule> Rules() => _kit.Store.Set<CompatibilityRule>().OrderBy(r => r.Id).ToList();
    public string Check(CompatibilityRule r)
    {
        var from = _kit.Store.Get<Material>(r.PreviousMaterialId); var to = _kit.Store.Get<Material>(r.NextMaterialId);
        if (from.Id == to.Id) throw new TmsException("Ista roba posle iste robe je uvek dozvoljena; izaberite dve različite.");
        if (Rules().Any(x => x.Id != r.Id && x.PreviousMaterialId == r.PreviousMaterialId && x.NextMaterialId == r.NextMaterialId && x.Scope == r.Scope)) throw TmsException.Conflict("Za taj par robe pravilo već postoji.");
        r.Steps = r.Steps.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        if (r.Verdict == CompatibilityVerdict.AfterCleaning && r.Steps.Count == 0) throw new TmsException("Navedite bar jedan korak čišćenja.");
        return $"{from.Name} -> {to.Name}";
    }
    public CompatibilityRule Save(CompatibilityRule r) => _kit.Save(r, Check(r));

    /// <summary>Poslednje tri robe u rezervoaru, od najnovije, izvedene iz primljenih količina.</summary>
    public List<PastGoods> LastGoods(int tankId)
    {
        var result = new List<PastGoods>();
        foreach (var s in _kit.Store.Set<Sublot>().Where(s => s.TankId == tankId && s.ReceivedQuantity > 0).OrderByDescending(s => s.CreatedUtc).ThenByDescending(s => s.Id).ToList())
        {
            if (result.Count > 0 && result[^1].MaterialId == s.MaterialId) { result[^1] = result[^1] with { FirstUtc = s.CreatedUtc }; continue; }
            if (result.Count == 3) break;
            result.Add(new(s.MaterialId, _kit.Dir.Name<Material>(s.MaterialId), s.CreatedUtc, s.CreatedUtc));
        }
        return result;
    }
    public List<ChangeoverView> Changeovers() => _kit.Store.Set<TankChangeover>().OrderByDescending(c => c.Id).Take(100).ToList().Select(View).ToList();
    private ChangeoverView View(TankChangeover c) => new(c, _kit.Dir.Name<Tank>(c.TankId), _kit.Dir.Name<Material>(c.FromMaterialId), _kit.Dir.Name<Material>(c.ToMaterialId), LastGoods(c.TankId));

    public async Task<ChangeoverView> StartAsync(ChangeoverInput r, CancellationToken ct = default)
    {
        if (_kit.Store.Find<Tank>(r.TankId) is not { } tank) throw new TmsException("Polje 'Rezervoar' je obavezno."); var to = _kit.Store.Get<Material>(r.ToMaterialId);
        if (to.Id == tank.MaterialId) throw new TmsException("U rezervoaru je već ta roba.");
        if (to.State != MasterState.Valid) throw new TmsException($"Materijal '{to.Name}' nije u stanju Važeći.");
        if (_kit.Store.Set<TankChangeover>().Any(c => c.TankId == tank.Id && c.Status == ChangeoverStatus.Open)) throw TmsException.Conflict($"Za rezervoar {tank.Name} je promena robe već započeta.");
        if (_kit.Booked(tank.Id) > 0 || _stock.Unassigned(tank.Id) > 0) throw TmsException.Conflict($"U rezervoaru {tank.Name} po knjigama još ima robe: {BlendKit.N(_kit.Booked(tank.Id))} L. Prvo ga ispraznite.");
        if (_kit.Busy(tank.Id)) throw TmsException.Conflict("Na rezervoaru je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.");
        if (_kit.Store.Set<BlendOrder>().Any(b => b.TankId == tank.Id && b.Status != BlendStatus.Draft && b.Status != BlendStatus.Released && b.Status != BlendStatus.Cancelled)) throw TmsException.Conflict($"Za rezervoar {tank.Name} postoji nezavršen nalog za mešanje.");
        var rule = CargoGate.Rule(_kit.Store, tank.MaterialId, to.Id, CompatibilityScope.Tank);
        if (rule?.Verdict == CompatibilityVerdict.Forbidden) throw TmsException.Conflict($"Po matrici spojivosti {to.Name} ne sme posle robe {_kit.Dir.Name<Material>(tank.MaterialId)}.");
        if (rule is null && string.IsNullOrWhiteSpace(r.Reason)) throw new TmsException("Za ovaj par robe spojivost nije upisana; za nastavak je obavezan razlog.", 409);
        try { if (await _gauging.ReadAsync(tank, ct) is var reading && reading.VolumeL > tank.CapacityL * 0.005m && string.IsNullOrWhiteSpace(r.Reason)) throw new TmsException($"Merač u rezervoaru {tank.Name} vidi {BlendKit.N(reading.VolumeL)} L, a po knjigama je prazan; za nastavak je obavezan razlog.", 409); }
        catch (TmsException ex) when (ex.StatusCode == 503) { /* bez merača odlučuju koraci koje čovek potvrđuje */ }
        var steps = rule?.Steps is { Count: > 0 } own ? own : rule?.Verdict == CompatibilityVerdict.Allowed ? new List<string>() : new List<string> { "Rezervoar je ispražnjen i ostatak je uklonjen", "Rezervoar je očišćen", "Rezervoar je pregledan i potvrđen za novu robu" };
        var c = new TankChangeover { Number = _kit.Next<TankChangeover>("PR"), TankId = tank.Id, FromMaterialId = tank.MaterialId, ToMaterialId = to.Id, Verdict = rule?.Verdict, WasInService = tank.InService, Steps = steps.Select(s => new ChangeoverStep { Text = s }).ToList(), Reason = r.Reason?.Trim(), StartedUtc = _kit.Journal.Now, StartedBy = _kit.Journal.Operator };
        _kit.Store.Add(c); _kit.Audit.Created(c); var before = Audit.Copy(tank); tank.InService = false; _kit.Audit.Updated(before, tank);
        _kit.Journal.Write(LogCategory.Operator, $"Počela promena robe {c.Number} u rezervoaru {tank.Name}; rezervoar je van rada.");
        return View(c);
    }
    private TankChangeover Get(int id, int version)
    {
        var c = _kit.Need<TankChangeover>(id, "Promena robe", version); if (c.Status != ChangeoverStatus.Open) throw TmsException.Conflict("Ova promena robe je već završena.");
        return c;
    }
    public ChangeoverView Step(int id, StepInput r)
    {
        var c = Get(id, r.Version); if (r.Index < 0 || r.Index >= c.Steps.Count) throw new TmsException("Korak ne postoji."); var before = Audit.Copy(c);
        var s = c.Steps[r.Index]; s.DoneUtc = r.Done ? _kit.Journal.Now : null; s.DoneBy = r.Done ? _kit.Journal.Operator : null; _kit.Audit.Updated(before, c);
        return View(c);
    }
    public ChangeoverView Finish(int id, ChangeoverFinish r)
    {
        var c = Get(id, r.Version); var tank = _kit.Store.Get<Tank>(c.TankId);
        if (c.Steps.Any(s => s.DoneUtc is null)) throw TmsException.Conflict("Nisu potvrđeni svi koraci čišćenja.");
        if (c.Verdict != CompatibilityVerdict.Allowed) { Guard.Required(r.CertificateNumber, "Broj potvrde"); Guard.Required(r.CertificateBy, "Ko je izdao potvrdu"); }
        if (tank.MaterialId != c.FromMaterialId || _kit.Booked(tank.Id) > 0) throw TmsException.Conflict($"Rezervoar {tank.Name} u međuvremenu nije ostao prazan ili je promenio robu.");
        var before = Audit.Copy(c); var oldTank = Audit.Copy(tank);
        c.CertificateNumber = r.CertificateNumber?.Trim(); c.CertificateBy = r.CertificateBy?.Trim(); c.CertificateDate = r.CertificateDate; c.Status = ChangeoverStatus.Done; c.FinishedUtc = _kit.Journal.Now; c.FinishedBy = _kit.Journal.Operator;
        tank.MaterialId = c.ToMaterialId; ClosureService.Return(_kit.Store, tank, c.WasInService);
        foreach (var arm in _kit.Store.Set<Arm>().ToList().Where(a => a.Tanks.Any(t => t.TankId == tank.Id && t.MaterialId != tank.MaterialId)))
        {
            arm.Tanks = arm.Tanks.Where(t => t.TankId != tank.Id || t.MaterialId == tank.MaterialId).ToList();
            _kit.Journal.Write(LogCategory.Operator, $"Ruka {arm.Name} više nije dodeljena rezervoaru {tank.Name} jer je promenio robu.");
        }
        _kit.Audit.Updated(before, c); _kit.Audit.Updated(oldTank, tank); _kit.Journal.Write(LogCategory.Operator, $"Završena promena robe {c.Number}: rezervoar {tank.Name} sada prima {_kit.Dir.Name<Material>(c.ToMaterialId)}.");
        return View(c);
    }
    public ChangeoverView Cancel(int id, BlendStep r)
    {
        var c = Get(id, r.Version); Guard.Required(r.Reason, "Razlog"); var before = Audit.Copy(c); var tank = _kit.Store.Get<Tank>(c.TankId); c.Status = ChangeoverStatus.Cancelled; c.FinishedUtc = _kit.Journal.Now; c.FinishedBy = _kit.Journal.Operator; ClosureService.Return(_kit.Store, tank, c.WasInService);
        _kit.Audit.Updated(before, c); _kit.Journal.Write(LogCategory.Operator, $"Otkazana promena robe {c.Number}. Razlog: {r.Reason!.Trim()}");
        return View(c);
    }

    // ---------- Cisterne ----------
    public List<CargoDeclaration> Declarations() => _kit.Store.Set<CargoDeclaration>().OrderByDescending(d => d.Id).Take(100).ToList();
    public CargoDeclaration Declare(CargoDeclaration d)
    {
        var unit = _kit.Store.Get<TransportUnit>(d.UnitId);
        if (unit.Compartments.Count > 0 && unit.Compartments.All(c => c.Number != d.CompartmentNo)) throw new TmsException($"Komora {d.CompartmentNo} ne postoji na vozilu {unit.RegistrationNumber}.");
        if (d.MaterialId is { } m) _kit.Store.Get<Material>(m); d.Cargo = string.IsNullOrWhiteSpace(d.Cargo) ? null : d.Cargo.Trim(); d.CleaningCertificate = string.IsNullOrWhiteSpace(d.CleaningCertificate) ? null : d.CleaningCertificate.Trim();
        if (d.MaterialId is null && d.Cargo is null && d.CleaningCertificate is null) throw new TmsException("Navedite prethodni teret ili potvrdu o čišćenju.");
        if (d.CleaningCertificate is not null != d.CleanedUtc is not null) throw new TmsException("Uz potvrdu o čišćenju ide i vreme čišćenja.");
        if (d.CleanedUtc > _kit.Journal.Now.AddMinutes(5) || d.UnloadedUtc > _kit.Journal.Now.AddMinutes(5)) throw new TmsException("Vreme ne može biti u budućnosti.");
        d.Id = 0; d.AtUtc = _kit.Journal.Now; d.DeclaredBy = _kit.Journal.Operator;
        return _kit.Save(d, $"izjava o teretu, {unit.RegistrationNumber}, komora {d.CompartmentNo}");
    }
    public List<CargoCheck> Shipment(string number)
    {
        var s = _kit.Store.Set<Shipment>().FirstOrDefault(x => x.Number == number) ?? throw TmsException.NotFound("Nalog");
        return s.Loadable().Where(x => x.ProductId is not null).OrderBy(x => x.CompartmentNo).Select(x => CargoGate.Check(_kit.Store, s, x, _kit.Store.Get<Product>(x.ProductId!.Value))).ToList();
    }
}
