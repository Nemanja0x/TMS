using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;

namespace Tms.Application;

public record ErpLoadingItem(string OrderNumber, string CustomerCode, string? ReceiverCode, string? Address, string ProductCode, decimal QuantityL15, int Compartment, bool ExactQuantity);
public record ErpLoadingOrder(string ShipmentNumber, bool Invalid, string? CarrierCode, string? VehicleRegistration, string? DriverName, DateTime? ValidTo, List<ErpLoadingItem>? Items);
public record ErpReceiptOrder(string DeliveryNumber, bool Invalid, string? SupplierCode, string? MaterialCode, decimal QuantityL15, decimal? MassKg, decimal? Density, string? CarrierCode,
    string? VehicleRegistration, string? DriverName, DateTime? DocumentDate, bool InternalProcurement);

/// <summary>Ulazni interfejs iz ERP-a (SAP): nalozi za utovar i prijem. Nevažeći nalog stiže sa oznakom Invalid.</summary>
public class ErpInboundService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly ShipmentService _shipments; private readonly QueueService _queue; private readonly Audit _audit;
    private readonly OutboundService _outbound;
    public ErpInboundService(ITmsStore store, Journal journal, Directory dir, ShipmentService shipments, QueueService queue, Audit audit, OutboundService outbound)
    { _outbound = outbound; _store = store; _journal = journal; _dir = dir; _shipments = shipments; _queue = queue; _audit = audit; }

    private Company? Company(string? code) => string.IsNullOrWhiteSpace(code) ? null : _store.Set<Company>().FirstOrDefault(c => c.ExternalId == code || c.Name == code);

    private async Task<Shipment?> ReplaceExistingAsync(string externalId, ShipmentType type, bool invalid, CancellationToken ct)
    {
        var existing = _store.Set<Shipment>().FirstOrDefault(s => s.ExternalId == externalId && s.Type == type && s.Status != ShipmentStatus.Cancelled);
        if (existing is null)
        {
            if (invalid) throw TmsException.NotFound($"Nalog {externalId}");
            return null;
        }
        if (existing.Status != ShipmentStatus.Created) throw TmsException.Conflict($"Nalog {existing.Number} je u statusu {existing.Status} i ne može se menjati iz ERP-a.");
        if (_queue.OpenEntryFor(existing.Id) is { } entry) await _queue.RemoveAsync(entry.Id, "nalog poništen iz ERP-a", ct);
        existing.Status = ShipmentStatus.Cancelled;
        _journal.Write(LogCategory.Erp, $"ERP: nalog {existing.Number} ({externalId}) označen kao nevažeći.", existing.Id);
        _outbound.Shipment(NotificationKind.ShipmentCancelled, existing);
        return existing;
    }

    public async Task<Shipment> ImportLoadingAsync(ErpLoadingOrder dto, CancellationToken ct = default)
    {
        Guard.Required(dto.ShipmentNumber, "shipmentNumber");
        var cancelled = await ReplaceExistingAsync(dto.ShipmentNumber, ShipmentType.TruckLoading, dto.Invalid, ct);
        if (dto.Invalid) return cancelled!;

        var errors = new List<string>();
        var carrier = Company(dto.CarrierCode); if (carrier is null) errors.Add($"Nepoznat prevoznik '{dto.CarrierCode}'.");
        var vehicle = dto.VehicleRegistration is null ? null : _dir.VehicleByRegistration(dto.VehicleRegistration);
        if (vehicle is null) errors.Add($"Nepoznato vozilo '{dto.VehicleRegistration}'.");
        var driver = _store.Set<Person>().ToList().FirstOrDefault(p => string.Equals(p.FullName, dto.DriverName, StringComparison.OrdinalIgnoreCase) && (carrier is null || p.CarrierId == carrier.Id));
        if (dto.DriverName is not null && driver is null) errors.Add($"Nepoznat vozač '{dto.DriverName}'.");
        if (dto.Items is null || dto.Items.Count == 0) errors.Add("Nalog nema stavki.");
        var segments = new List<Segment>();
        foreach (var item in dto.Items ?? new())
        {
            var customer = Company(item.CustomerCode); var product = _store.Set<Product>().FirstOrDefault(p => p.Code == item.ProductCode || p.Name == item.ProductCode);
            if (customer is null) errors.Add($"Stavka {item.OrderNumber}: nepoznat kupac '{item.CustomerCode}'.");
            if (product is null) errors.Add($"Stavka {item.OrderNumber}: nepoznat proizvod '{item.ProductCode}'.");
            if (customer is null || product is null) continue;
            var order = _store.Set<Order>().FirstOrDefault(o => o.ExternalId == item.OrderNumber && o.Type == OrderType.Sales);
            if (order is null)
            {
                order = _store.Add(new Order { Type = OrderType.Sales, ExternalId = item.OrderNumber, PartnerId = customer.Id, ReceiverId = Company(item.ReceiverCode)?.Id, DeliveryAddress = item.Address,
                    ProductId = product.Id, Quantity = item.QuantityL15, ExactQuantity = item.ExactQuantity, ValidTo = dto.ValidTo, Status = OrderStatus.Created });
                _audit.Created(order);
            }
            else if (order.Status == OrderStatus.Created)
            {
                var before = Audit.Copy(order);
                order.Quantity = item.QuantityL15; order.ExactQuantity = item.ExactQuantity; order.DeliveryAddress = item.Address ?? order.DeliveryAddress;
                _audit.Updated(before, order);
            }
            segments.Add(new Segment { ExternalId = item.OrderNumber, CompartmentNo = item.Compartment, OrderId = order.Id, OrderedQuantity = item.QuantityL15 });
        }
        if (errors.Count > 0) throw new TmsException("Nalog iz ERP-a nije prihvaćen.", 422, errors);
        var s = _shipments.Create(new Shipment { Type = ShipmentType.TruckLoading, ExternalId = dto.ShipmentNumber, CarrierId = carrier!.Id, VehicleId = vehicle!.Id, DriverId = driver?.Id, ValidTo = dto.ValidTo, Segments = segments });
        _journal.Write(LogCategory.Erp, $"ERP: primljen nalog za utovar {dto.ShipmentNumber} -> {s.Number}.", s.Id);
        return s;
    }

    public async Task<Shipment> ImportReceiptAsync(ErpReceiptOrder dto, CancellationToken ct = default)
    {
        Guard.Required(dto.DeliveryNumber, "deliveryNumber");
        var cancelled = await ReplaceExistingAsync(dto.DeliveryNumber, ShipmentType.TruckReceipt, dto.Invalid, ct);
        if (dto.Invalid) return cancelled!;
        var errors = new List<string>();
        var supplier = Company(dto.SupplierCode); if (supplier is null) errors.Add($"Nepoznat dobavljač '{dto.SupplierCode}'.");
        var material = _store.Set<Material>().FirstOrDefault(m => m.Code == dto.MaterialCode || m.Name == dto.MaterialCode); if (material is null) errors.Add($"Nepoznat materijal '{dto.MaterialCode}'.");
        var carrier = Company(dto.CarrierCode); if (carrier is null) errors.Add($"Nepoznat prevoznik '{dto.CarrierCode}'.");
        var vehicle = dto.VehicleRegistration is null ? null : _dir.VehicleByRegistration(dto.VehicleRegistration); if (vehicle is null) errors.Add($"Nepoznato vozilo '{dto.VehicleRegistration}'.");
        if (errors.Count > 0) throw new TmsException("Nalog iz ERP-a nije prihvaćen.", 422, errors);
        var driver = _store.Set<Person>().ToList().FirstOrDefault(p => string.Equals(p.FullName, dto.DriverName, StringComparison.OrdinalIgnoreCase));
        var order = _store.Add(new Order { Type = OrderType.Purchase, ExternalId = dto.DeliveryNumber, PartnerId = supplier!.Id, MaterialId = material!.Id, Quantity = dto.QuantityL15, InternalProcurement = dto.InternalProcurement });
        _audit.Created(order);
        var compartment = _dir.UnitsOf(vehicle!.Id).SelectMany(u => u.Compartments).Select(c => c.Number).DefaultIfEmpty(1).First();
        var s = _shipments.Create(new Shipment
        {
            Type = ShipmentType.TruckReceipt, ExternalId = dto.DeliveryNumber, SupplierDocumentNumber = dto.DeliveryNumber, SupplierDocumentDate = dto.DocumentDate, CarrierId = carrier!.Id, VehicleId = vehicle.Id, DriverId = driver?.Id,
            Segments = { new Segment { CompartmentNo = compartment, OrderId = order.Id, OrderedQuantity = dto.QuantityL15, DeclaredMassKg = dto.MassKg, DeclaredDensity = dto.Density } }
        });
        _journal.Write(LogCategory.Erp, $"ERP: primljen nalog za prijem {dto.DeliveryNumber} -> {s.Number}.", s.Id);
        return s;
    }
}

public static class ApplicationRegistration
{
    public static IServiceCollection AddTmsApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IOperatorContext, OperatorContext>();
        services.AddScoped<Journal>().AddScoped<Directory>();
        services.AddScoped<MasterDataService>().AddScoped<OrderService>().AddScoped<StockService>().AddScoped<DocumentService>().AddScoped<ErpOutbox>();
        services.AddScoped<ShipmentService>().AddScoped<QueueService>().AddScoped<LoadingService>().AddScoped<ReceiptService>().AddScoped<ErpInboundService>();
        services.AddScoped<UserService>().AddScoped<SignInLog>().AddSingleton<SignInLogClock>();
        services.AddScoped<Audit>().AddScoped<TankHistoryService>().AddSingleton<TankHistoryClock>();
        services.AddScoped<TerminalService>().AddScoped<QualityService>().AddScoped<AttachmentService>().AddScoped<LiftingService>().AddScoped<AppointmentService>().AddScoped<ReportService>();
        services.AddScoped<OwnershipService>().AddScoped<BillingService>().AddScoped<PortalService>();
        services.AddSingleton<OutboundClock>().AddScoped<OutboundService>().AddSingleton<NoticeClock>().AddScoped<NoticeService>().AddScoped<ImportService>().AddSingleton<SignInThrottle>();
        services.AddScoped<MeterService>().AddScoped<BalanceService>().AddSingleton<BalanceClock>();
        services.AddScoped<TransferService>().AddScoped<RailService>().AddScoped<AdditiveReceiptService>();
        services.AddScoped<FieldEventService>().AddScoped<IFieldEvents>(sp => sp.GetRequiredService<FieldEventService>());
        return services;
    }
}
