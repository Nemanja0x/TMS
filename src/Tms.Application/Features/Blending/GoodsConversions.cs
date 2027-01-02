using Tms.Domain;

namespace Tms.Application;

public record ConversionInput(ConversionKind Kind, int SourceTankId, int TargetTankId, int TargetMaterialId, int? OwnerId, decimal QuantityL15, string? Reason, int? TestId = null, bool SampleRequired = true);

/// <summary>Spuštanje robe u drugu vrstu i povratak neispravne robe u preradu. Traži se, pa odobrava, i tek odobrenje knjiži.</summary>
public class GoodsConversionService
{
    private readonly BlendKit _kit; private readonly GoodsBooking _booking; private readonly StockService _stock;
    public GoodsConversionService(BlendKit kit, GoodsBooking booking, StockService stock) { _kit = kit; _booking = booking; _stock = stock; }
    private const string What = "Promena kvaliteta";
    public List<GoodsConversion> List() => _kit.Store.Set<GoodsConversion>().OrderByDescending(c => c.Id).Take(200).ToList();

    private (Tank Source, Tank Target) Validate(GoodsConversion c)
    {
        var source = _kit.Store.Get<Tank>(c.SourceTankId); var target = _kit.Store.Get<Tank>(c.TargetTankId); var to = _kit.Store.Get<Material>(c.TargetMaterialId); var errors = new List<string>();
        if (source.MaterialId != c.SourceMaterialId) errors.Add($"Rezervoar {source.Name} je u međuvremenu promenio robu.");
        if (to.State != MasterState.Valid) errors.Add($"Materijal '{to.Name}' nije u stanju Važeći.");
        if (source.Id == target.Id)
        {
            if (to.Id == source.MaterialId) errors.Add("Roba se spušta u drugu vrstu; izaberite drugi materijal.");
            if (c.OwnerId is not null || c.QuantityL15 != _kit.Booked(source.Id)) errors.Add($"Na mestu se menja ceo sadržaj rezervoara: {BlendKit.N(_kit.Booked(source.Id))} L, za sve vlasnike. Za deo robe izaberite drugi rezervoar.");
            if (_stock.Unassigned(source.Id) > 0) errors.Add("Rezervoar ima otpreme kojima nije dodeljen sublot; prvo njih rešite.");
        }
        else
        {
            if (target.MaterialId != to.Id) errors.Add($"Rezervoar {target.Name} ne sadrži izabranu robu.");
            if (c.Kind == ConversionKind.Downgrade && to.Id == source.MaterialId) errors.Add("Roba se spušta u drugu vrstu; izaberite drugi materijal.");
            if (!target.InService) errors.Add($"Rezervoar {target.Name} nije u radu.");
            if (c.OwnerId is not { } owner) errors.Add("Izaberite vlasnika robe.");
            else
            {
                if (_stock.Refuses(target, owner) is { } refusal) errors.Add(refusal);
                if (_kit.Available(source.Id, owner) < c.QuantityL15) errors.Add($"Vlasnik {_kit.Dir.Name<Company>(owner)} u rezervoaru {source.Name} ima slobodno {BlendKit.N(_kit.Available(source.Id, owner))} L.");
            }
            if (_kit.Capacity(target) - _kit.Booked(target.Id) < c.QuantityL15) errors.Add($"U rezervoaru {target.Name} nema dovoljno mesta.");
        }
        foreach (var t in new[] { source, target }.Distinct()) if (_kit.Store.Set<BlendOrder>().Any(b => b.TankId == t.Id && (b.Status == BlendStatus.InProgress || b.Status == BlendStatus.Mixing))) errors.Add($"U rezervoaru {t.Name} je mešanje u toku.");
        if (errors.Count > 0) throw new TmsException("Promena kvaliteta nije moguća.", 409, errors);
        return (source, target);
    }

    public GoodsConversion Request(ConversionInput r)
    {
        if (_kit.Store.Find<Tank>(r.SourceTankId) is not { } source) throw new TmsException("Polje 'Izvorni rezervoar' je obavezno.");
        Guard.Required(r.Reason, "Razlog"); Guard.Positive(r.QuantityL15, "Količina");
        if (r.TestId is { } test && _kit.Store.Get<QualityTest>(test).TankId != source.Id) throw new TmsException("Ispitivanje nije iz izvornog rezervoara.");
        var c = new GoodsConversion { Kind = r.Kind, SourceTankId = source.Id, SourceMaterialId = source.MaterialId, TargetTankId = r.TargetTankId, TargetMaterialId = r.TargetMaterialId, OwnerId = r.OwnerId, QuantityL15 = r.QuantityL15, Reason = r.Reason!.Trim(), TestId = r.TestId, SampleRequired = r.SampleRequired, RequestedUtc = _kit.Journal.Now, RequestedBy = _kit.Journal.Operator };
        Validate(c); c.Number = _kit.Next<GoodsConversion>("PK"); _kit.Store.Add(c); _kit.Audit.Created(c);
        _kit.Journal.Write(LogCategory.Operator, $"Zatražena promena kvaliteta {c.Number}: {c.QuantityL15:0.#} L15 iz rezervoara {source.Name}. Razlog: {c.Reason}");
        return c;
    }
    private GoodsConversion Get(int id, int version, ConversionStatus status)
    {
        var c = _kit.Need<GoodsConversion>(id, What, version); if (c.Status != status) throw TmsException.Conflict("O ovoj promeni je već odlučeno.");
        return c;
    }

    public GoodsConversion Approve(int id, BlendStep step)
    {
        var c = Get(id, step.Version, ConversionStatus.Requested); _kit.EnsureOther(c.RequestedBy); var (source, target) = Validate(c);
        if (_kit.Busy(source.Id) || _kit.Busy(target.Id)) throw TmsException.Conflict("Na rezervoaru je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.");
        var before = Audit.Copy(c); var label = $"{(c.Kind == ConversionKind.Downgrade ? "Promena kvaliteta" : "Povratak u preradu")} {c.Number}";
        if (source.Id == target.Id)
        {
            var old = source.MaterialId; c.TransferIds = _booking.Convert(source, c.TargetMaterialId, label);
            // Ruka je bila vezana za staru robu; iz ovog rezervoara sme ponovo tek kada je neko dodeli proizvodu koji mu odgovara.
            foreach (var arm in _kit.Store.Set<Arm>().ToList().Where(a => a.Tanks.Any(t => t.TankId == source.Id && t.MaterialId == old))) { arm.Tanks = arm.Tanks.Where(t => t.TankId != source.Id).ToList(); c.ReleasedArmIds.Add(arm.Id); }
        }
        else c.TransferIds = _booking.Move(source, target, c.OwnerId!.Value, c.QuantityL15, label);
        c.Status = ConversionStatus.Booked; c.DecidedUtc = _kit.Journal.Now; c.DecidedBy = _kit.Journal.Operator; c.DecisionNote = step.Reason?.Trim();
        _kit.Audit.Updated(before, c); _kit.Journal.Write(LogCategory.Stock, $"Proknjižena promena kvaliteta {c.Number}: {c.QuantityL15:0.#} L15, {_kit.Dir.Name<Material>(c.SourceMaterialId)} -> {_kit.Dir.Name<Material>(c.TargetMaterialId)}.");
        return c;
    }
    public GoodsConversion Reject(int id, BlendStep step)
    {
        var c = Get(id, step.Version, ConversionStatus.Requested); Guard.Required(step.Reason, "Razlog"); var before = Audit.Copy(c);
        c.Status = ConversionStatus.Rejected; c.DecidedUtc = _kit.Journal.Now; c.DecidedBy = _kit.Journal.Operator; c.DecisionNote = step.Reason!.Trim(); _kit.Audit.Updated(before, c);
        _kit.Journal.Write(LogCategory.Operator, $"Odbijena promena kvaliteta {c.Number}. Razlog: {c.DecisionNote}");
        return c;
    }
    public GoodsConversion Reverse(int id, BlendStep step)
    {
        var c = Get(id, step.Version, ConversionStatus.Booked); Guard.Required(step.Reason, "Razlog"); var tank = _kit.Store.Get<Tank>(c.SourceTankId);
        if (_kit.Busy(c.SourceTankId) || _kit.Busy(c.TargetTankId)) throw TmsException.Conflict("Na rezervoaru je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.");
        if (c.SourceTankId == c.TargetTankId)
        {
            var made = c.TransferIds.Select(t => _kit.Store.Get<TankTransfer>(t).CreatedSublotId).ToHashSet();
            if (tank.MaterialId != c.TargetMaterialId || _kit.Store.Set<Sublot>().Where(s => s.TankId == tank.Id && !s.Closed && s.RemainingQuantity > 0).ToList().Any(s => !made.Contains(s.Id))) throw TmsException.Conflict("U rezervoaru je u međuvremenu druga roba; knjiženje se ne može poništiti.");
        }
        var before = Audit.Copy(c); _booking.Undo(c.TransferIds);
        if (c.SourceTankId == c.TargetTankId)
        {
            tank.MaterialId = c.SourceMaterialId;
            foreach (var arm in c.ReleasedArmIds.Select(a => _kit.Store.Find<Arm>(a)).Where(a => a is not null && a.Tanks.All(t => t.MaterialId != c.SourceMaterialId))) arm!.Tanks = arm.Tanks.Append(new TankAssignment { MaterialId = c.SourceMaterialId, TankId = tank.Id }).ToList();
        }
        c.Status = ConversionStatus.Reversed; c.DecidedUtc = _kit.Journal.Now; c.DecidedBy = _kit.Journal.Operator; c.DecisionNote = step.Reason!.Trim(); _kit.Audit.Updated(before, c);
        _kit.Journal.Write(LogCategory.Override, $"Poništena promena kvaliteta {c.Number}. Razlog: {c.DecisionNote}");
        return c;
    }
}
