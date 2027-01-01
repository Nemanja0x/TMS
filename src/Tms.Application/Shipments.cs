using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Nalozi za utovar, prijem i povraćaj (3.4).</summary>
public class ShipmentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir;
    private readonly OrderService _orders; private readonly StockService _stock; private readonly ErpOutbox _erp; private readonly Audit _audit;
    private readonly OutboundService _outbound;
    public ShipmentService(ITmsStore store, Journal journal, Directory dir, OrderService orders, StockService stock, ErpOutbox erp, Audit audit, OutboundService outbound)
    { _outbound = outbound; _store = store; _journal = journal; _dir = dir; _orders = orders; _stock = stock; _erp = erp; _audit = audit; }

    public int TransactionCount(int shipmentId) => _store.Set<Transaction>().Count(t => t.ShipmentId == shipmentId && !t.Reversed);
    public bool InOpenQueue(int shipmentId) => _store.Set<QueueEntry>().Any(e => e.ShipmentId == shipmentId && e.Status != QueueStatus.Completed && e.Status != QueueStatus.Removed && e.Status != QueueStatus.TimedOut);

    public Shipment Create(Shipment s)
    {
        s.Id = 0; s.Status = ShipmentStatus.Created; s.CreatedUtc = _journal.Now; s.ErrorText = null;
        Normalize(s); Validate(s, null);
        var prefix = s.Type switch { ShipmentType.TruckLoading => "U", ShipmentType.TruckReceipt => "P", ShipmentType.RailLoading => "VU", ShipmentType.RailReceipt => "VP", _ => "PV" };
        var seq = _store.Set<Shipment>().Count(x => x.Type == s.Type) + 1;
        s.Number = $"{prefix}-{seq:000000}";
        _store.Add(s); _audit.Created(s);
        _journal.Write(LogCategory.Operator, $"Kreiran nalog {s.Number}.", s.Id);
        return s;
    }

    public Shipment Update(Shipment s)
    {
        var old = _store.Get<Shipment>(s.Id);
        Concurrency.Check(old, s.Version);
        if (!ShipmentStateMachine.IsEditable(old)) throw TmsException.Conflict("Nalog se može menjati samo u statusu Kreirano.");
        if (InOpenQueue(old.Id)) throw TmsException.Conflict("Nalog je u redu čekanja; prvo ga uklonite iz reda.");
        s.Type = old.Type; s.Number = old.Number; s.Status = old.Status; s.CreatedUtc = old.CreatedUtc; s.ExternalId ??= old.ExternalId;
        Normalize(s); Validate(s, old.Id);
        var changes = Audit.Diff(old, s);
        _store.Update(s);
        var saved = _store.Get<Shipment>(s.Id);
        _audit.Updated(saved, changes);
        _journal.Write(LogCategory.Operator, $"Izmenjen nalog {saved.Number}.", saved.Id);
        return saved;
    }

    public void Delete(int id)
    {
        var s = _store.Get<Shipment>(id);
        if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.Cancelled)) throw TmsException.Conflict("Nalog se može obrisati samo u statusu Kreirano.");
        if (InOpenQueue(id)) throw TmsException.Conflict("Nalog je u redu čekanja; prvo ga uklonite iz reda.");
        _audit.Deleted(s);
        _store.Remove(s);
        _journal.Write(LogCategory.Operator, $"Obrisan nalog {s.Number}.");
    }

    private void Normalize(Shipment s)
    {
        s.Segments.RemoveAll(x => x.IsControl);
        var n = 1;
        foreach (var seg in s.Segments.OrderBy(x => x.Number == 0 ? int.MaxValue : x.Number))
        {
            seg.Number = n++; seg.Status = SegmentStatus.Pending; seg.LoadedQuantity = 0; seg.LoadedGrossL = 0; seg.LoadedMassKg = 0; seg.ControlNumber = null; seg.ArmId = null;
        }
    }

    private void Validate(Shipment s, int? existingId)
    {
        if (s.Segments.Count == 0) throw new TmsException("Nalog mora imati bar jedan segment.");
        if (s.ValidFrom is not null && s.ValidTo is not null && s.ValidTo < s.ValidFrom) throw new TmsException("Period važenja nije ispravan.");
        var errors = new List<string>();
        var rail = s.Type is ShipmentType.RailLoading or ShipmentType.RailReceipt;
        var needsVehicle = !rail && (s.Type != ShipmentType.Return || s.ReturnCase == ReturnCase.LoadedGoods);
        var consist = _store.Find<Consist>(s.ConsistId);
        if (rail)
        {
            s.VehicleId = null;
            if (consist is null) errors.Add("Polje 'Kompozicija' je obavezno.");
            else s.CarrierId ??= consist.CarrierId;
            var carrier = _store.Find<Company>(s.CarrierId);
            if (carrier is null || !carrier.Types.HasFlag(CompanyType.Carrier)) errors.Add("Polje 'Prevoznik' je obavezno.");
            if (s.Segments.Where(x => x.WagonId is not null).GroupBy(x => x.WagonId).Any(g => g.Count() > 1)) errors.Add("Isti vagon je naveden na više segmenata; jedan segment je jedan vagon.");
        }

        if (s.Type == ShipmentType.Return)
        {
            if (s.ReturnCase == ReturnCase.None) errors.Add("Mora se izabrati slučaj povraćaja: baždarenje ili povraćaj utovarene robe.");
            if (string.IsNullOrWhiteSpace(s.InternalNumber)) errors.Add("Interni broj povraćaja robe je obavezan.");
            if (s.ReturnCase == ReturnCase.LoadedGoods)
            {
                var original = _store.Find<Shipment>(s.OriginalShipmentId);
                if (original is null || original.Type != ShipmentType.TruckLoading) errors.Add("Mora se izabrati nalog za utovar po kome je roba utovarena.");
                else { s.CarrierId ??= original.CarrierId; s.VehicleId ??= original.VehicleId; s.DriverId ??= original.DriverId; }
            }
            else if (s.VehicleId is null && string.IsNullOrWhiteSpace(s.VehicleText)) errors.Add("Registarska oznaka ili naziv vozila je obavezan.");
        }
        if (needsVehicle)
        {
            var carrier = _store.Find<Company>(s.CarrierId);
            if (carrier is null || !carrier.Types.HasFlag(CompanyType.Carrier)) errors.Add("Polje 'Prevoznik' je obavezno.");
            var vehicle = _store.Find<Vehicle>(s.VehicleId);
            if (vehicle is null) errors.Add("Polje 'Vozilo' je obavezno.");
            else if (carrier is not null && vehicle.CarrierId != carrier.Id) errors.Add("Vozilo ne pripada izabranom prevozniku.");
            if (_store.Find<Person>(s.DriverId) is { } driver && carrier is not null && driver.CarrierId != carrier.Id) errors.Add("Vozač ne pripada izabranom prevozniku.");
        }
        var units = _dir.UnitsOf(s.VehicleId);
        var compartments = units.SelectMany(u => u.Compartments).ToList();

        foreach (var seg in s.Segments)
        {
            var label = $"Segment {seg.Number}";
            if (seg.OrderedQuantity <= 0) errors.Add($"{label}: količina mora biti veća od nule.");
            if (!rail && units.Count > 0 && compartments.Count > 0 && compartments.All(c => c.Number != seg.CompartmentNo)) errors.Add($"{label}: komora {seg.CompartmentNo} ne postoji na vozilu.");
            var order = _store.Find<Order>(seg.OrderId);
            if (rail)
            {
                var wagonRef = consist?.Wagons.FirstOrDefault(w => w.UnitId == seg.WagonId);
                var wagon = _store.Find<TransportUnit>(seg.WagonId);
                if (wagonRef is null || wagon is null) errors.Add($"{label}: vagon je obavezan i mora biti u izabranoj kompoziciji.");
                else
                {
                    seg.CompartmentNo = wagonRef.Sequence;
                    var capacity = wagon.Compartments.Sum(c => c.CapacityL);
                    if (capacity > 0 && seg.OrderedQuantity > capacity) errors.Add($"{label}: količina {seg.OrderedQuantity:0} L prelazi kapacitet vagona {wagon.RegistrationNumber} ({capacity:0} L).");
                    if (wagon.Blocked) errors.Add($"{label}: vagon {wagon.RegistrationNumber} je blokiran.");
                }
            }
            switch (s.Type)
            {
                case ShipmentType.RailLoading:
                    if (order is null || order.Type != OrderType.Sales) { errors.Add($"{label}: prodajna porudžbina je obavezna."); break; }
                    if (order.Status is OrderStatus.Cancelled or OrderStatus.Loaded) errors.Add($"{label}: porudžbina #{order.Id} je zatvorena.");
                    seg.ProductId = order.ProductId; seg.MaterialId = null; seg.PartnerId = order.PartnerId;
                    break;
                case ShipmentType.RailReceipt:
                    if (order is null || order.Type != OrderType.Purchase) { errors.Add($"{label}: porudžbenica je obavezna."); break; }
                    seg.MaterialId = order.MaterialId; seg.ProductId = null; seg.PartnerId = order.PartnerId;
                    if (seg.TankId is null) errors.Add($"{label}: prijemni rezervoar je obavezan.");
                    break;
                case ShipmentType.TruckLoading:
                    if (order is null || order.Type != OrderType.Sales) { errors.Add($"{label}: prodajna porudžbina je obavezna."); break; }
                    if (order.Status is OrderStatus.Cancelled or OrderStatus.Loaded) errors.Add($"{label}: porudžbina #{order.Id} je zatvorena.");
                    seg.ProductId = order.ProductId; seg.MaterialId = null; seg.PartnerId = order.PartnerId; seg.ExactQuantity = order.ExactQuantity;
                    var product = _store.Find<Product>(order.ProductId);
                    if (product is not null && units.Any(u => u.Compartments.Any(c => c.Number == seg.CompartmentNo) && u.ProductKind != product.Kind))
                        errors.Add($"{label}: vozilo nije predviđeno za ovu vrstu proizvoda.");
                    if (order.ValidTo is { } to && to < _journal.Now) errors.Add($"{label}: porudžbini #{order.Id} je istekla važnost.");
                    break;
                case ShipmentType.TruckReceipt:
                    if (order is null || order.Type != OrderType.Purchase) { errors.Add($"{label}: porudžbenica je obavezna."); break; }
                    seg.MaterialId = order.MaterialId; seg.ProductId = null; seg.PartnerId = order.PartnerId;
                    break;
                case ShipmentType.Return:
                    seg.OrderId = null;
                    if (seg.MaterialId is null && _store.Find<Product>(seg.ProductId) is { } rp) seg.MaterialId = rp.Components.Where(c => !c.IsAdditive).OrderByDescending(c => c.Percent).First().MaterialId;
                    if (_store.Find<Material>(seg.MaterialId) is null) errors.Add($"{label}: vrsta robe je obavezna.");
                    if (seg.TankId is null) errors.Add($"{label}: prijemni rezervoar je obavezan.");
                    break;
            }
            // Blokada pogrešnog rezervoara u odnosu na vrstu robe (mešanje robe).
            if (s.Type != ShipmentType.TruckLoading && _store.Find<Tank>(seg.TankId) is { } tank && seg.MaterialId is not null && tank.MaterialId != seg.MaterialId)
                errors.Add($"{label}: rezervoar {tank.Name} sadrži drugu robu ({_dir.Name<Material>(tank.MaterialId)}).");
        }
        foreach (var seg in s.Segments.Where(_ => s.Type is ShipmentType.TruckReceipt or ShipmentType.RailReceipt))
            if (_store.Find<Order>(seg.OrderId)?.StockOwnerId is { } owner && _store.Find<Tank>(seg.TankId) is { } target && _stock.Refuses(target, owner) is { } refusal) errors.Add($"Segment {seg.Number}: {refusal}");
        if (s.Type == ShipmentType.Return && s.Segments.Count != 1) errors.Add("Nalog za povraćaj ima tačno jedan segment.");

        // Količina po porudžbini: zbir na otvorenim nalozima ne sme preći naručeno (osim kod ugovornih porudžbina).
        if (s.Type != ShipmentType.Return)
            foreach (var g in s.Segments.Where(x => x.OrderId is not null).GroupBy(x => x.OrderId!.Value))
            {
                var order = _store.Find<Order>(g.Key);
                if (order is null || order.Contract) continue;
                var total = _orders.Allocated(order.Id, existingId) + g.Sum(x => x.OrderedQuantity);
                if (total > order.Quantity) errors.Add($"Porudžbina #{order.Id}: raspoređeno {total:0} od naručenih {order.Quantity:0} {order.Uom}.");
            }
        if (errors.Count > 0) throw new TmsException("Nalog nije ispravan.", 400, errors);
        s.OrderIds = s.Segments.Where(x => x.OrderId is not null).Select(x => x.OrderId!.Value).Distinct().ToList();
        if (s.Type == ShipmentType.TruckLoading) Guard.Run(() => ControlSegments.Build(s));
        if (s.Type == ShipmentType.RailReceipt)
        {
            if (s.Segments.Select(x => x.TankId).Distinct().Count() > 1 && s.Segments.Select(x => x.MaterialId).Distinct().Count() == 1) throw new TmsException("Vagoni sa istim materijalom istovaraju se zajedno, pa moraju imati isti prijemni rezervoar.");
            ControlSegments.BuildForRailReceipt(s);
        }
    }

    /// <summary>Ručna promena statusa od strane operatera (3.4.1).</summary>
    public async Task<Shipment> SetStatusAsync(int id, ShipmentStatus target, CancellationToken ct = default)
    {
        var s = _store.Get<Shipment>(id);
        // Prijem, povraćaj i železnica se knjiže posebnim korakom (zalihe, ERP); ručno vraćanje bi dovelo do dvostrukog knjiženja.
        if (s.Type != ShipmentType.TruckLoading && (s.Status == ShipmentStatus.Processed || target == ShipmentStatus.Processed))
            throw TmsException.Conflict("Ovaj nalog se knjiži i zaključuje svojim korakom obračuna; ručna promena tog statusa nije dozvoljena.");
        Guard.Run(() => ShipmentStateMachine.EnsureManualTransition(s, target, TransactionCount(id)));
        var from = s.Status;
        if (target == ShipmentStatus.Processed) await ProcessAsync(s, ct);
        else
        {
            s.Status = target;
            if (target == ShipmentStatus.Created) foreach (var seg in s.Segments) seg.Status = SegmentStatus.Pending;
            if (from == ShipmentStatus.Error) s.ErrorText = null;
            if (target == ShipmentStatus.Loaded) foreach (var seg in s.Segments.Where(x => x.Status != SegmentStatus.Done)) seg.Status = SegmentStatus.Done;
        }
        _audit.Updated(s, new List<AuditChange> { new() { Field = "status", Old = from.ToString(), New = s.Status.ToString() } });
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: ručna promena statusa {from} -> {s.Status}.", s.Id);
        return s;
    }

    /// <summary>Zaključuje nalog za utovar: status Obrađeno i slanje podataka u ERP (procedura, korak 07.8).</summary>
    public async Task ProcessAsync(Shipment s, CancellationToken ct = default)
    {
        if (s.Status == ShipmentStatus.Processed) return;
        s.Status = ShipmentStatus.Processed;
        if (s.Type != ShipmentType.TruckLoading) return;
        if (_store.Set<ErpPosting>().Any(p => p.ShipmentId == s.Id && p.Kind == "GoodsIssue"))
        {
            _journal.Write(LogCategory.Erp, $"Nalog {s.Number}: poruka o otpremi za ERP već postoji; ponovno zaključenje ne pravi drugu.", s.Id);
            return;
        }
        var txs = _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList();
        await _erp.PostAsync("GoodsIssue", s, new
        {
            shipmentNumber = s.Number, externalId = s.ExternalId, vehicle = _dir.Registration(s), driver = _dir.Name<Person>(s.DriverId),
            items = s.Originals().Where(x => x.LoadedQuantity > 0).Select(x => new
            {
                segment = x.Number, orderExternalId = _store.Find<Order>(x.OrderId)?.ExternalId, product = _store.Find<Product>(x.ProductId)?.Code,
                compartment = x.CompartmentNo, orderedL15 = x.OrderedQuantity, loadedL15 = x.LoadedQuantity, grossL = x.LoadedGrossL, massKg = x.LoadedMassKg,
                tanks = txs.Where(t => t.SegmentNumber == (x.ControlNumber ?? x.Number)).SelectMany(t => t.Draws).Select(d => _dir.Name<Tank>(d.TankId)).Distinct()
            }),
            // Utrošak osnovnog derivata i aditiva po materijalu (procedura Aditiviranje, korak 04).
            consumption = txs.SelectMany(t => t.Draws).GroupBy(d => d.MaterialId).Select(g => new { material = _store.Find<Material>(g.Key)?.Code, quantityL = g.Sum(d => d.Quantity) })
        }, ct);
        _outbound.Shipment(NotificationKind.ShipmentCompleted, s);
    }

    /// <summary>Upisuje izmerenu količinu u segment; kod kontrolnog segmenta raspoređuje je na originalne naloge.</summary>
    public void ApplyQuantity(Shipment s, Segment seg, decimal net, decimal gross, decimal mass, bool done)
    {
        seg.LoadedQuantity += net; seg.LoadedGrossL += gross; seg.LoadedMassKg += mass;
        seg.Status = done ? SegmentStatus.Done : seg.LoadedQuantity > 0 ? SegmentStatus.Partial : SegmentStatus.Pending;
        if (seg.IsControl)
        {
            var originals = s.Segments.Where(o => o.ControlNumber == seg.Number).ToList();
            foreach (var share in ControlSegments.Distribute(originals, Math.Max(0, seg.LoadedQuantity), Math.Max(0, seg.LoadedGrossL), Math.Max(0, seg.LoadedMassKg)))
            {
                var o = originals.First(x => x.Number == share.SegmentNumber);
                o.LoadedQuantity = share.NetL15; o.LoadedGrossL = share.GrossL; o.LoadedMassKg = share.MassKg; o.Status = seg.Status;
            }
        }
        foreach (var orderId in s.Originals().Select(x => x.OrderId).Distinct()) _orders.Recalculate(orderId);
    }

    /// <summary>Brisanje (poništavanje) izvršene transakcije: vraća zalihe i umanjuje utovarenu količinu.</summary>
    public Shipment ReverseTransaction(int transactionId)
    {
        var tx = _store.Get<Transaction>(transactionId);
        if (tx.Reversed) throw TmsException.Conflict("Transakcija je već poništena.");
        var s = _store.Get<Shipment>(tx.ShipmentId);
        if (s.Status == ShipmentStatus.Processed) throw TmsException.Conflict("Nalog je obrađen; prvo ga vratite u status Utovareno.");
        _stock.Reverse(tx);
        var seg = s.Segments.First(x => x.Number == tx.SegmentNumber);
        ApplyQuantity(s, seg, -tx.NetVolumeL15, -tx.GrossVolumeL, -tx.MassKg, false);
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: poništena transakcija {tx.Reference}.", s.Id);
        return s;
    }
}
