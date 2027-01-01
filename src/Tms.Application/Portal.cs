using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record PortalNotice(bool Urgent, string Text);
public record PortalProduct(int Id, string Name);
public record PortalHome(string Company, bool Customer, bool Carrier, string Terminal, string? TimeZone, string Currency, List<PortalNotice> Notices, List<PortalProduct> Products, bool HoldsStock);
public record PortalStock(string Material, decimal Quantity, decimal Reserved, decimal Available);
public record PortalMovement(DateTime AtUtc, StockMovementKind Kind, string Material, decimal Quantity, string Reference);
public record PortalOrder(int Id, string Number, string Product, decimal Quantity, decimal Processed, bool Contract, OrderStatus Status, DateTime? ValidTo, string? DeliveryAddress);
public record PortalItem(int Compartment, string Goods, decimal Ordered, decimal Loaded, string? DeliveryAddress);
public record PortalDocument(int Id, DocumentType Type, string Title, DateTime CreatedUtc);
public record PortalShipment(int Id, string Number, ShipmentStatus Status, string? Registration, string? Driver, DateTime CreatedUtc, DateTime? LoadedUtc, List<PortalItem> Items, List<PortalDocument> Documents, DateTime? AppointmentUtc, bool CanBook);
public record PortalSlot(int ScheduleId, string Schedule, DateTime StartUtc, DateTime EndUtc, bool Open);
public record PortalBooking(int ScheduleId, DateTime StartUtc, int? VehicleId, int? ShipmentId, string? Note);
public record PortalUnit(int Id, string Registration, DateTime? AdrValidUntil, bool Blocked);
public record PortalVehicle(int Id, string Registration, List<PortalUnit> Units);
public record PortalDriver(int Id, string Name, DateTime? AdrValidUntil, bool Blocked);
public record PortalFleet(List<PortalVehicle> Vehicles, List<PortalDriver> Drivers);
public record PortalQuota(string? Product, QuotaPeriod Period, decimal Quantity, decimal Loaded, decimal Reserved, decimal Remaining);
public record PortalCredit(decimal Limit, decimal Available, bool OnHold);
public record PortalLimits(List<PortalQuota> Quotas, PortalCredit? Credit);
public record LoadRequestInput(int ProductId, decimal Quantity, DateOnly WantedDay, string? DeliveryAddress, bool FromOwnStock, string? Reference, string? Note);

/// <summary>
/// Portal za kupce i prevoznike. Svaki podatak se sužava na kompaniju prijavljenog korisnika ovde, a ne na ekranu:
/// tuđ zapis se ponaša kao da ne postoji, pa se ni po odgovoru ne može saznati da ga ima.
/// </summary>
public class PortalService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly OwnershipService _ownership;
    private readonly AppointmentService _appointments; private readonly LiftingService _lifting; private readonly BillingService _billing; private readonly OrderService _orders; private readonly IOperatorContext _operator;
    private readonly CredentialService _credentials;
    public PortalService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, OwnershipService ownership, AppointmentService appointments, LiftingService lifting, BillingService billing, OrderService orders, IOperatorContext op, CredentialService credentials)
    {  _credentials = credentials; _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; _ownership = ownership; _appointments = appointments; _lifting = lifting; _billing = billing; _orders = orders; _operator = op; }

    private Company Me => _store.Find<Company>(_operator.CompanyId) ?? throw new TmsException("Portal je samo za korisnike kupaca i prevoznika.", 403);
    private Company Customer => Me is { } c && c.Types.HasFlag(CompanyType.Customer) ? c : throw new TmsException("Ovaj deo portala je za kupce.", 403);
    private Company Carrier => Me is { } c && c.Types.HasFlag(CompanyType.Carrier) ? c : throw new TmsException("Ovaj deo portala je za prevoznike.", 403);

    public PortalHome Home()
    {
        var me = Me; var t = _terminal.Current(); var now = _journal.Now; var notices = new List<PortalNotice>();
        void Adr(string what, string name, DateTime? until)
        {
            if (until is { } u && u < now) notices.Add(new(true, $"{what} {name}: ADR je istekao, utovar neće biti dozvoljen."));
            else if (until is { } soon && soon < now.AddDays(30)) notices.Add(new(false, $"{what} {name}: ADR ističe {_terminal.ToLocal(soon):dd.MM.yyyy.}"));
        }
        if (me.Types.HasFlag(CompanyType.Carrier))
        {
            foreach (var p in _store.Set<Person>().Where(p => p.CarrierId == me.Id).OrderBy(p => p.Id).ToList()) { Adr("Vozač", p.FullName, p.AdrValidUntil); if (p.Blocked) notices.Add(new(true, $"Vozač {p.FullName} je blokiran na terminalu.")); }
            foreach (var v in _credentials.Overview(me.Id).Where(v => v.State != CredentialState.Valid)) notices.Add(new(v.Blocking && v.State != CredentialState.DueSoon, CredentialService.Describe(v)));
            foreach (var u in _store.Set<TransportUnit>().Where(u => u.CarrierId == me.Id).OrderBy(u => u.Id).ToList()) { Adr("Vozilo", u.RegistrationNumber, u.AdrValidUntil); if (u.Blocked) notices.Add(new(true, $"Vozilo {u.RegistrationNumber} je blokirano na terminalu.")); }
        }
        if (me.Types.HasFlag(CompanyType.Customer) && _store.Set<CreditAccount>().Any(a => a.CustomerId == me.Id && a.OnHold)) notices.Add(new(true, "Isporuke su trenutno zaustavljene. Obratite se prodaji."));
        return new PortalHome(me.Name, me.Types.HasFlag(CompanyType.Customer), me.Types.HasFlag(CompanyType.Carrier), t.Name, t.TimeZone, t.Currency, notices,
            _store.Set<Product>().Where(p => p.State == MasterState.Valid).OrderBy(p => p.Name).ToList().Select(p => new PortalProduct(p.Id, p.Name)).ToList(), _store.Set<Sublot>().Any(s => s.OwnerId == me.Id));
    }

    // ---------- Roba ----------
    public List<PortalStock> Stock() => _ownership.Overview(Me.Id).Select(s => new PortalStock(s.Material, s.Quantity, s.Reserved, s.Available)).ToList();
    public List<OwnerBalance> Balance(DateOnly from, DateOnly to) { var (f, t) = Period(from, to); return _ownership.Balance(f, t, Me.Id); }
    public List<PortalMovement> Movements(DateOnly from, DateOnly to)
    {
        var (f, t) = Period(from, to);
        return _ownership.Movements(f, t, Me.Id).Where(m => m.Kind is not (StockMovementKind.TransferIn or StockMovementKind.TransferOut)).OrderByDescending(m => m.AtUtc).Select(m => new PortalMovement(m.AtUtc, m.Kind, _dir.Name<Material>(m.MaterialId), m.Quantity, m.Reference)).ToList();
    }
    private (DateTime, DateTime) Period(DateOnly from, DateOnly to)
    {
        if (to < from) throw new TmsException("Kraj perioda je pre početka.");
        if (to.DayNumber - from.DayNumber > 366) throw new TmsException("Period može biti najviše godinu dana.");
        return (_terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)));
    }

    // ---------- Porudžbine i nalozi ----------
    public List<PortalOrder> Orders()
    {
        var id = Customer.Id;
        return _store.Set<Order>().Where(o => o.Type == OrderType.Sales && o.PartnerId == id).OrderByDescending(o => o.Id).Take(300).ToList()
            .Select(o => new PortalOrder(o.Id, o.ExternalId ?? $"#{o.Id}", _dir.Name<Product>(o.ProductId), o.Quantity, o.ProcessedQuantity, o.Contract, o.Status, o.ValidTo, o.DeliveryAddress)).ToList();
    }

    private static readonly DocumentType[] Shared = { DocumentType.DeliveryNote, DocumentType.QualityCertificate };
    /// <summary>Stavke naloga koje ova kompanija sme da vidi: prevoznik sve na svom vozilu, kupac samo svoje.</summary>
    private static List<Segment> Visible(Shipment s, int company) => s.Type == ShipmentType.Return ? new() : s.CarrierId == company ? s.Originals().ToList()
        : s.Type is ShipmentType.TruckLoading or ShipmentType.RailLoading ? s.Originals().Where(x => x.PartnerId == company).ToList() : new();
    /// <summary>Otpremnica se vidi uz svoju stavku. Sertifikat važi za celo vozilo, pa ga kupac vidi samo kada na vozilu nema tuđe robe druge vrste.</summary>
    private static bool Sees(Shipment s, IReadOnlyCollection<Segment> visible, DocumentType type, int? segment) => visible.Count > 0 && Shared.Contains(type)
        && (segment is null ? s.Originals().All(x => visible.Any(v => v.ProductId == x.ProductId && v.MaterialId == x.MaterialId)) : visible.Any(x => x.Number == segment));

    public List<PortalShipment> Shipments()
    {
        var me = Me; var now = _journal.Now;
        var mine = _store.Set<Shipment>().Where(s => s.CarrierId == me.Id).OrderByDescending(s => s.Id).Take(200).ToList();
        if (me.Types.HasFlag(CompanyType.Customer))
        {
            // Kupac je na stavci, a stavke su unutar naloga; zato se do naloga stiže preko njegovih porudžbina.
            var orders = _store.Set<Order>().Where(o => o.Type == OrderType.Sales && o.PartnerId == me.Id).OrderByDescending(o => o.Id).Take(500).Select(o => o.Id).ToHashSet();
            var recent = _store.Set<Shipment>().OrderByDescending(s => s.Id).Take(5000).ToList().Where(s => s.OrderIds.Any(orders.Contains));
            mine = mine.Concat(recent).DistinctBy(s => s.Id).OrderByDescending(s => s.Id).Take(200).ToList();
        }
        var ids = mine.Select(s => s.Id).ToHashSet();
        var documents = _store.Set<Document>().Where(d => ids.Contains(d.ShipmentId) && (d.Type == DocumentType.DeliveryNote || d.Type == DocumentType.QualityCertificate)).OrderBy(d => d.Id).Select(d => new { d.Id, d.Type, d.Title, d.CreatedUtc, d.ShipmentId, d.SegmentNumber }).ToList().ToLookup(d => d.ShipmentId);
        var ended = _store.Set<Transaction>().Where(t => ids.Contains(t.ShipmentId) && !t.Reversed).Select(t => new { t.ShipmentId, t.EndedUtc }).ToList().GroupBy(t => t.ShipmentId).ToDictionary(g => g.Key, g => g.Max(t => t.EndedUtc));
        var booked = _store.Set<Appointment>().Where(a => a.ShipmentId != null && ids.Contains(a.ShipmentId.Value) && a.Status != AppointmentStatus.Cancelled).ToList().GroupBy(a => a.ShipmentId!.Value).ToDictionary(g => g.Key, g => g.Max(a => a.StartUtc));
        return mine.Select(s =>
        {
            var visible = Visible(s, me.Id); DateTime? appointment = booked.TryGetValue(s.Id, out var at) ? at : null;
            var truck = s.Type is ShipmentType.TruckLoading or ShipmentType.TruckReceipt;
            return new PortalShipment(s.Id, s.ExternalId ?? s.Number, s.Status, _dir.Registration(s), _store.Find<Person>(s.DriverId)?.FullName, s.CreatedUtc, ended.TryGetValue(s.Id, out var end) ? end : null,
                visible.Select(x => new PortalItem(x.CompartmentNo, x.ProductId is null ? _dir.Name<Material>(x.MaterialId) : _dir.Name<Product>(x.ProductId), x.OrderedQuantity, x.BookedVolumeL15 ?? x.LoadedQuantity, _store.Find<Order>(x.OrderId)?.DeliveryAddress)).ToList(),
                documents[s.Id].Where(d => Sees(s, visible, d.Type, d.SegmentNumber)).Select(d => new PortalDocument(d.Id, d.Type, d.Title, d.CreatedUtc)).ToList(),
                appointment, truck && s.CarrierId == me.Id && me.Types.HasFlag(CompanyType.Carrier) && s.Status is ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded && (appointment is null || appointment < now));
        }).Where(s => s.Items.Count > 0).ToList();
    }

    /// <summary>Dokument koji ova kompanija sme da otvori; za svaki drugi se kaže da ne postoji.</summary>
    public Document Document(int id)
    {
        var d = _store.Find<Document>(id); var s = d is null ? null : _store.Find<Shipment>(d.ShipmentId); var me = Me.Id;
        return d is not null && s is not null && Sees(s, Visible(s, me), d.Type, d.SegmentNumber) ? d : throw TmsException.NotFound("Dokument");
    }

    // ---------- Termini i vozni park ----------
    public List<PortalSlot> Slots(DateOnly day) { _ = Carrier; return _appointments.Slots(day).Select(s => new PortalSlot(s.ScheduleId, s.Schedule, s.StartUtc, s.EndUtc, s.Open)).ToList(); }
    public List<AppointmentView> Appointments() { var id = Carrier.Id; var now = _journal.Now; return _appointments.List(now.AddDays(-7), now.AddDays(90)).Where(a => a.CarrierId == id).ToList(); }
    public void Book(PortalBooking r)
    {
        var me = Carrier;
        if (r.VehicleId is null && r.ShipmentId is null) throw new TmsException("Izaberite nalog ili vozilo.");
        if (r.ShipmentId is { } s && _store.Find<Shipment>(s)?.CarrierId != me.Id) throw TmsException.NotFound("Nalog");
        if (r.VehicleId is { } v && _store.Find<Vehicle>(v)?.CarrierId != me.Id) throw TmsException.NotFound("Vozilo");
        _appointments.Book(new BookRequest(r.ScheduleId, r.StartUtc, me.Id, r.VehicleId, r.ShipmentId, r.Note));
    }
    public void CancelAppointment(int id)
    {
        if (_store.Find<Appointment>(id)?.CarrierId != Carrier.Id) throw TmsException.NotFound("Termin");
        _appointments.Cancel(id);
    }
    public PortalFleet Fleet()
    {
        var id = Carrier.Id;
        return new PortalFleet(
            _store.Set<Vehicle>().Where(v => v.CarrierId == id).OrderBy(v => v.Id).ToList().Select(v => { var units = _dir.UnitsOf(v.Id); return new PortalVehicle(v.Id, string.Join(" / ", units.Select(u => u.RegistrationNumber)), units.Select(u => new PortalUnit(u.Id, u.RegistrationNumber, u.AdrValidUntil, u.Blocked)).ToList()); }).ToList(),
            _store.Set<Person>().Where(p => p.CarrierId == id).OrderBy(p => p.LastName).ToList().Select(p => new PortalDriver(p.Id, p.FullName, p.AdrValidUntil, p.Blocked)).ToList());
    }

    // ---------- Kvote, kredit i obračuni ----------
    public PortalLimits Limits()
    {
        var id = Customer.Id; var credit = _lifting.CreditOverview().FirstOrDefault(c => c.Account.CustomerId == id);
        return new PortalLimits(_lifting.QuotaOverview().Where(q => q.Quota.CustomerId == id && q.Quota.Active).Select(q => new PortalQuota(q.Product, q.Quota.Period, q.Quota.QuantityL15, q.LoadedL15, q.ReservedL15, q.RemainingL15)).ToList(),
            credit is null ? null : new PortalCredit(credit.Account.Limit, credit.Available, credit.Account.OnHold));
    }
    public List<ServiceStatement> Statements() { var id = Me.Id; return _billing.Statements(id).Where(s => s.Status == StatementStatus.Issued).ToList(); }
    public ServiceStatement Statement(int id) => _store.Find<ServiceStatement>(id) is { Status: StatementStatus.Issued } s && s.CustomerId == Me.Id ? s : throw TmsException.NotFound("Obračun");

    // ---------- Zahtevi za utovar ----------
    public List<LoadRequest> Requests() { var id = Customer.Id; return _store.Set<LoadRequest>().Where(r => r.CompanyId == id).OrderByDescending(r => r.Id).Take(200).ToList(); }
    public LoadRequest Submit(LoadRequestInput r)
    {
        var me = Customer;
        if (_store.Find<Product>(r.ProductId) is not { State: MasterState.Valid } product) throw new TmsException("Polje 'Proizvod' je obavezno.");
        Guard.Positive(r.Quantity, "Količina");
        if (r.WantedDay < DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now))) throw new TmsException("Željeni dan je prošao.");
        if (new[] { r.DeliveryAddress, r.Reference, r.Note }.Any(t => t?.Length > 500)) throw new TmsException("Tekst može imati najviše 500 znakova.");
        if (_store.Set<LoadRequest>().Count(x => x.CompanyId == me.Id && x.Status == LoadRequestStatus.Submitted) >= 100) throw TmsException.Conflict("Previše zahteva čeka odgovor. Sačekajte da terminal odgovori na njih.");
        var request = _store.Add(new LoadRequest { Number = $"ZU-{(_store.Set<LoadRequest>().OrderByDescending(x => x.Id).Select(x => (int?)x.Id).FirstOrDefault() ?? 0) + 1:000000}", CompanyId = me.Id, ProductId = product.Id, Quantity = r.Quantity, WantedDay = r.WantedDay,
            DeliveryAddress = Clean(r.DeliveryAddress), FromOwnStock = r.FromOwnStock, Reference = Clean(r.Reference), Note = Clean(r.Note), CreatedUtc = _journal.Now, CreatedBy = _operator.Name });
        _audit.Created(request);
        _journal.Write(LogCategory.Operator, $"Zahtev za utovar {request.Number}: {me.Name}, {product.Name}, {r.Quantity:0} L.");
        return request;
    }
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    public LoadRequest Withdraw(int id)
    {
        if (_store.Find<LoadRequest>(id) is not { } r || r.CompanyId != Customer.Id) throw TmsException.NotFound("Zahtev za utovar");
        return Decide(r, LoadRequestStatus.Withdrawn, null);
    }

    // ---------- Terminal odgovara na zahteve ----------
    public List<LoadRequest> AllRequests(LoadRequestStatus? status) => _store.Set<LoadRequest>().Where(r => status == null || r.Status == status).OrderByDescending(r => r.Id).Take(500).ToList();
    /// <summary>Prihvata zahtev: nastaje prodajna porudžbina, a dalje ide kao i svaka druga (nalog, kvota, kredit, zaliha).</summary>
    public LoadRequest Accept(int id)
    {
        var r = _store.Get<LoadRequest>(id);
        if (r.Status != LoadRequestStatus.Submitted) throw Answered();
        var order = _orders.Save(new Order { Type = OrderType.Sales, ExternalId = r.Reference ?? r.Number, PartnerId = r.CompanyId, ProductId = r.ProductId, Quantity = r.Quantity, DeliveryAddress = r.DeliveryAddress, StockOwnerId = r.FromOwnStock ? r.CompanyId : null });
        r.OrderId = order.Id;
        return Decide(r, LoadRequestStatus.Accepted, null);
    }
    public LoadRequest Reject(int id, string? reason) { Guard.Required(reason, "Razlog"); return Decide(_store.Get<LoadRequest>(id), LoadRequestStatus.Rejected, reason!.Trim()); }
    private static TmsException Answered() => TmsException.Conflict("Na ovaj zahtev je već odgovoreno.");
    private LoadRequest Decide(LoadRequest r, LoadRequestStatus status, string? reason)
    {
        if (r.Status != LoadRequestStatus.Submitted) throw Answered();
        var before = Audit.Copy(r);
        r.Status = status; r.Reason = reason; r.DecidedUtc = _journal.Now; r.DecidedBy = _journal.Operator;
        _audit.Updated(before, r);
        return r;
    }
}
