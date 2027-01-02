using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public class TmsException : Exception
{
    public int StatusCode { get; }
    public IReadOnlyList<string> Details { get; }
    /// <summary>Izmene napravljene pre greške treba sačuvati (npr. zapis o odbijenoj prijavi ili odbijenom ulazu).</summary>
    public bool KeepChanges { get; init; }
    public TmsException(string message, int statusCode = 400, IEnumerable<string>? details = null) : base(message)
    { StatusCode = statusCode; Details = details?.ToList() ?? new List<string>(); }
    public static TmsException NotFound(string what) => new($"{what} ne postoji.", 404);
    public static TmsException Conflict(string message) => new(message, 409);
}

public static class StoreExtensions
{
    public static T Get<T>(this ITmsStore store, int id) where T : Entity =>
        store.Find<T>(id) ?? throw TmsException.NotFound($"{Names.Of<T>()} #{id}");
    public static T? Find<T>(this ITmsStore store, int? id) where T : Entity => id is null ? null : store.Find<T>(id.Value);
}

public static class Names
{
    public static string Of<T>() => Of(typeof(T).Name);
    public static string Of(string type) => type switch
    {
        nameof(Company) => "Kompanija", nameof(Berth) => "Vez", nameof(AiTask) => "Zadatak pomoćnika", nameof(AiProposal) => "Predlog", nameof(AiFile) => "Fajl", nameof(ShiftHandover) => "Primopredaja", nameof(LateEntry) => "Naknadni unos", nameof(CenterOrder) => "Nalog iz centra", nameof(CenterSite) => "Terminal", nameof(CredentialType) => "Vrsta dozvole", nameof(Credential) => "Dozvola", nameof(TruckCheck) => "Pregled cisterne", nameof(ExciseDocument) => "Akcizni dokument", nameof(ExciseRate) => "Stopa akcize", nameof(BioLot) => "Potvrda o održivosti", nameof(BioClaim) => "Potvrda o poreklu biogoriva", nameof(Vessel) => "Brod", nameof(VesselCall) => "Pristajanje", nameof(BulkMovement) => "Pretovar", nameof(ChecklistTemplate) => "Kontrolna lista", nameof(Pipeline) => "Cevovod", nameof(PipelineBatch) => "Serija", nameof(NotificationRule) => "Obaveštenje", nameof(PrinterDevice) => "Štampač", nameof(OutboundMessage) => "Poruka", nameof(Material) => "Materijal", nameof(Product) => "Proizvod", nameof(Person) => "Osoba",
        nameof(TransportUnit) => "Transportna jedinica", nameof(Vehicle) => "Vozilo", nameof(Tank) => "Rezervoar", nameof(Bay) => "Ostrvo",
        nameof(MaintenanceAsset) => "Oprema za održavanje", nameof(MaintenancePlan) => "Plan pregleda", nameof(WorkOrder) => "Radni nalog", nameof(SparePart) => "Rezervni deo", nameof(WorkPermitType) => "Vrsta dozvole za rad", nameof(WorkPermit) => "Dozvola za rad",
        nameof(Arm) => "Utakačka ruka", nameof(Order) => "Porudžbina", nameof(Shipment) => "Nalog", nameof(Sublot) => "Sublot",
        nameof(QueueEntry) => "Stavka reda čekanja", nameof(User) => "Korisnik", nameof(Consist) => "Kompozicija", nameof(AdditiveReceipt) => "Prijem aditiva", nameof(TankTransfer) => "Transfer", nameof(Role) => "Rola", nameof(Transaction) => "Transakcija", nameof(Document) => "Dokument",
        nameof(QualitySpec) => "Zahtev kvaliteta", nameof(QualityTest) => "Ispitivanje", nameof(Attachment) => "Fajl", nameof(Quota) => "Kvota", nameof(CreditAccount) => "Kreditni račun",
        nameof(SlotSchedule) => "Raspored termina", nameof(Appointment) => "Termin", nameof(TerminalSettings) => "Podešavanja terminala",
        nameof(OwnershipTransfer) => "Prenos vlasništva", nameof(ServiceContract) => "Ugovor", nameof(ServiceStatement) => "Obračun", nameof(LoadRequest) => "Zahtev za utovar",
        nameof(Meter) => "Merilo", nameof(MeterCalibration) => "Baždarenje", nameof(BalanceRule) => "Pravilo bilansa", nameof(DailyBalance) => "Dnevni bilans",
        _ => type
    };
}

/// <summary>Dnevnik operatera i događaja (3.10.3, 3.11.1).</summary>
public class Journal
{
    private readonly ITmsStore _store; private readonly TimeProvider _clock; private readonly IOperatorContext _operator;
    public Journal(ITmsStore store, TimeProvider clock, IOperatorContext op) { _store = store; _clock = clock; _operator = op; }
    public DateTime Now => _clock.GetUtcNow().UtcDateTime;
    public string? Operator => _operator.Name;
    public void Write(LogCategory category, string message, int? shipmentId = null) =>
        _store.Add(new LogEntry { AtUtc = Now, Category = category, Message = message, Operator = _operator.Name, ShipmentId = shipmentId });
}

/// <summary>Zajednički upiti nad master podacima.</summary>
public class Directory
{
    private readonly ITmsStore _store;
    public Directory(ITmsStore store) => _store = store;

    public List<TransportUnit> UnitsOf(int? vehicleId)
    {
        var v = _store.Find<Vehicle>(vehicleId);
        if (v is null) return new();
        return new[] { v.TruckId, v.TrailerId, v.SemiTrailerId }.Where(i => i is not null)
            .Select(i => _store.Find<TransportUnit>(i!.Value)).Where(u => u is not null).Select(u => u!).ToList();
    }
    public string Registration(Shipment s)
    {
        if (_store.Find<Consist>(s.ConsistId) is { } consist) return consist.Name;
        var units = UnitsOf(s.VehicleId);
        return units.Count > 0 ? string.Join(" / ", units.Select(u => u.RegistrationNumber)) : s.VehicleText ?? "-";
    }
    public Vehicle? VehicleByTag(string tagSerial)
    {
        var unit = _store.Set<TransportUnit>().FirstOrDefault(u => u.TagSerial == tagSerial);
        return unit is null ? null : _store.Set<Vehicle>().FirstOrDefault(v => v.TruckId == unit.Id || v.TrailerId == unit.Id || v.SemiTrailerId == unit.Id);
    }
    public Vehicle? VehicleByRegistration(string registration)
    {
        var norm = Normalize(registration);
        var unit = _store.Set<TransportUnit>().ToList().FirstOrDefault(u => Normalize(u.RegistrationNumber) == norm);
        return unit is null ? null : _store.Set<Vehicle>().FirstOrDefault(v => v.TruckId == unit.Id);
    }
    private static string Normalize(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    public string Name<T>(int? id) where T : Entity => _store.Find<T>(id) switch
    { Meter m => m.Name, Vessel v => v.Name, Berth b => b.Name, Pipeline p => p.Name,
        Company c => c.Name, Material m => m.Name, Product p => p.Name, Tank t => t.Name, Arm a => a.Name, Bay b => b.Name,
        Person p => p.FullName, null => "-", var e => $"#{e.Id}"
    };
}

public static class Guard
{
    public static void Run(Action action)
    {
        try { action(); } catch (DomainException ex) { throw new TmsException(ex.Message); }
    }
    public static void Required(string? value, string field) { if (string.IsNullOrWhiteSpace(value)) throw new TmsException($"Polje '{field}' je obavezno."); }
    public static void Positive(decimal value, string field) { if (value <= 0) throw new TmsException($"Polje '{field}' mora biti veće od nule."); }
}
