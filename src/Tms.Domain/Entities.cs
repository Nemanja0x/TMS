namespace Tms.Domain;

/// <summary>
/// Polje koje sistem sam održava (brojač, vreme poslednje prijave). Njegova promena nije izmena zapisa u smislu
/// verzije: ne sme da obori izmenu koju korisnik upravo unosi u formi.
/// </summary>
[AttributeUsage(AttributeTargets.Property)] public sealed class SystemMaintainedAttribute : Attribute { }

/// <summary>
/// Tajna vrednost (heš lozinke ili PIN-a): čuva se, ali je API nikada ne vraća i ne prima, a u istoriji izmena
/// se beleži samo da je promenjena.
/// </summary>
[AttributeUsage(AttributeTargets.Property)] public sealed class SecretAttribute : Attribute { }

public abstract class Entity
{
    public int Id { get; set; }
    /// <summary>
    /// Redni broj izmene zapisa: 1 pri dodavanju, raste pri svakoj izmeni. Klijent ga vraća uz izmenu;
    /// ako se u međuvremenu promenio, izmena se odbija umesto da pregazi tuđu.
    /// </summary>
    public int Version { get; set; }
}

// ---------- Master podaci (Funkcionalni opis 3.2) ----------
[Flags] public enum CompanyType { None = 0, Supplier = 1, Carrier = 2, Customer = 4, Receiver = 8, Internal = 16 }
public class CompanyLocation { public string Name { get; set; } = ""; public string Address { get; set; } = ""; }
public class Company : Entity
{
    public string Name { get; set; } = "";
    public CompanyType Types { get; set; }
    /// <summary>Prioritet u redu čekanja: 1 (najviši) do 3; null = bez prioriteta.</summary>
    public int? Priority { get; set; }
    /// <summary>Broj kod nadležnog organa za akcizu.</summary>
    public string? ExciseNumber { get; set; }
    public string? ExternalId { get; set; }
    public List<CompanyLocation> Locations { get; set; } = new();
}

public enum MaterialKind { Liquid, Gas, Solid }
public enum MaterialGroup { Diesel, Gasoline, Additive, Biocomponent, Marker, JetFuel, HeatingOil }
public enum MasterState { Created, Valid, Cancelled, Deleted }

public class Material : Entity
{
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public int OwnerId { get; set; }
    public string Uom { get; set; } = "L15";
    public string DensityUom { get; set; } = "kg/m3";
    public decimal Density15 { get; set; }
    public MaterialKind Kind { get; set; }
    public MaterialGroup Group { get; set; }
    /// <summary>Koje je biogorivo u ovoj robi i koliki mu je udeo u %; za bilans mase.</summary>
    public BioKind BioKind { get; set; }
    public decimal BioPercent { get; set; }
    public MasterState State { get; set; } = MasterState.Valid;
}

public class ProductComponent
{
    public int MaterialId { get; set; }
    /// <summary>Udeo u proizvodu u %. Za aditive se ne računa u zbir od 100 %.</summary>
    public decimal Percent { get; set; }
    public bool IsAdditive { get; set; }
    /// <summary>Doziranje aditiva u ml po m3 proizvoda (samo za aditive i markere).</summary>
    public decimal DosageMlPerM3 { get; set; }
}
public class Product : Entity
{
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public int OwnerId { get; set; }
    public decimal Density15 { get; set; }
    public string Uom { get; set; } = "L15";
    public MaterialKind Kind { get; set; }
    /// <summary>Broj recepta koji se šalje računaru protoka.</summary>
    public int RecipeNumber { get; set; }
    public MasterState State { get; set; } = MasterState.Valid;
    public List<ProductComponent> Components { get; set; } = new();
}

public enum PersonType { TruckDriver, TrainOperator, ShipOperator, TerminalOperator }
public class Person : Entity
{
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public int CarrierId { get; set; }
    public PersonType Type { get; set; }
    public DateTime? AdrValidUntil { get; set; }
    /// <summary>Heš PIN-a (isti postupak kao za lozinke). Sam PIN se ne čuva i ne može se pročitati, samo zameniti ili ukloniti.</summary>
    [Secret] public string? PinHash { get; set; }
    public bool HasPin => !string.IsNullOrEmpty(PinHash);
    /// <summary>Uzastopni pogrešni unosi PIN-a u čekaonici; posle dozvoljenog broja unos se blokira do <see cref="PinLockedUntilUtc"/>.</summary>
    [SystemMaintained] public int PinFailedAttempts { get; set; }
    [SystemMaintained] public DateTime? PinLockedUntilUtc { get; set; }
    public bool Blocked { get; set; }
    public string FullName => $"{FirstName} {LastName}";
}

public enum TransportUnitKind { Truck, Trailer, SemiTrailer, Locomotive, Wagon }
public class Compartment { public int Number { get; set; } public decimal CapacityL { get; set; } public decimal MinQuantityL { get; set; } }
public class TransportUnit : Entity
{
    public string Name { get; set; } = "";
    public int CarrierId { get; set; }
    public string RegistrationNumber { get; set; } = "";
    public TransportUnitKind Kind { get; set; }
    public decimal TareKg { get; set; }
    public decimal GrossKg { get; set; }
    public string MassUom { get; set; } = "kg";
    public bool TopLoading { get; set; }
    public bool BottomLoading { get; set; }
    public MaterialKind ProductKind { get; set; }
    public DateTime? AdrValidUntil { get; set; }
    public bool Blocked { get; set; }
    public string? BlockReason { get; set; }
    /// <summary>Serijski broj identifikacione (RFID) oznake.</summary>
    public string? TagSerial { get; set; }
    public List<Compartment> Compartments { get; set; } = new();
}
/// <summary>Železnička kompozicija: lokomotiva i vagoni po rednom broju (3.2.8).</summary>
public class ConsistWagon { public int Sequence { get; set; } public int UnitId { get; set; } }
public class Consist : Entity
{
    public string Name { get; set; } = "";
    public int CarrierId { get; set; }
    public int LocomotiveId { get; set; }
    public List<ConsistWagon> Wagons { get; set; } = new();
}
public class Vehicle : Entity
{
    public int CarrierId { get; set; }
    public int TruckId { get; set; }
    public int? TrailerId { get; set; }
    public int? SemiTrailerId { get; set; }
}

// ---------- Oprema (3.5) ----------
public class Tank : Entity
{
    public string Name { get; set; } = "";
    public int MaterialId { get; set; }
    public int OwnerId { get; set; }
    public decimal CapacityL { get; set; }
    public bool InService { get; set; } = true;
    /// <summary>Utovar iz rezervoara je dozvoljen tek kada laboratorija pusti robu, i ponovo posle svakog prijema.</summary>
    public bool RequiresRelease { get; set; }
    /// <summary>Zajednički rezervoar: u njemu sme da bude roba više vlasnika. Inače prima samo robu svog vlasnika.</summary>
    public bool Commingled { get; set; }
}
public enum BayKind { TruckLoading, TruckUnloading, RailLoading, RailUnloading }
public class Bay : Entity
{
    public string Name { get; set; } = "";
    public string Station { get; set; } = "";
    public BayKind Kind { get; set; }
    public bool QueueEnabled { get; set; } = true;
    public int MaxVehicles { get; set; } = 1;
}
public enum FillType { Bottom, Top, Hose }
public class TankAssignment { public int MaterialId { get; set; } public int TankId { get; set; } }
public class Arm : Entity
{
    public string Name { get; set; } = "";
    public int BayId { get; set; }
    public FillType Fill { get; set; }
    public string MeteringSystem { get; set; } = "";
    /// <summary>Proizvod koji ruka toči (utovar). Null kod istovarnih mesta.</summary>
    public int? ProductId { get; set; }
    /// <summary>Materijal koji istovarno mesto prima. Null = bilo koji.</summary>
    public int? MaterialId { get; set; }
    public bool Active { get; set; } = true;
    public bool ControllerActive { get; set; } = true;
    public bool RecipeActive { get; set; } = true;
    /// <summary>Dodela aktivnog rezervoara po komponenti (3.11.6). Bez dodele utovar nije dozvoljen.</summary>
    public List<TankAssignment> Tanks { get; set; } = new();
}

// ---------- Porudžbine (3.3) ----------
public enum OrderType { Sales, Purchase }
public enum TransportMode { Truck, Rail, Ship, Pipeline }
public enum OrderStatus { Created, InProgress, Loaded, Cancelled }
public class Order : Entity
{
    public OrderType Type { get; set; }
    public TransportMode SubType { get; set; } = TransportMode.Truck;
    public string? ExternalId { get; set; }
    /// <summary>Kupac (prodaja) ili dobavljač (kupovina).</summary>
    public int PartnerId { get; set; }
    public int? ReceiverId { get; set; }
    /// <summary>Čija je roba: kod prodaje iz čije zalihe se izdaje, kod nabavke kome se knjiži prijem. Prazno = vlasnik rezervoara.</summary>
    public int? StockOwnerId { get; set; }
    public string? DeliveryAddress { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public decimal Quantity { get; set; }
    public string Uom { get; set; } = "L15";
    /// <summary>Ugovorna porudžbina: količina nije ograničena, proverava se samo period važenja.</summary>
    public bool Contract { get; set; }
    /// <summary>VIP / ambasada / avansni nalog: utovarena količina mora biti tačno naručena.</summary>
    public bool ExactQuantity { get; set; }
    /// <summary>Interna nabavka: prijem se knjiži u ERP.</summary>
    public bool InternalProcurement { get; set; }
    /// <summary>Roba ide u odloženom plaćanju akcize, pa uz nju mora prateći dokument.</summary>
    public bool DutySuspended { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public OrderStatus Status { get; set; }
    public decimal ProcessedQuantity { get; set; }
    /// <summary>Cena za 1000 L na 15 °C, u valuti terminala; koristi se za proveru kredita. Prazno = nije poznata.</summary>
    public decimal? UnitPrice { get; set; }
    public string? Note { get; set; }
}

// ---------- Nalozi (3.4) ----------
public enum ShipmentType { TruckLoading, TruckReceipt, Return, RailLoading, RailReceipt }
public enum ClaimKind { None, Theft, Supplier }
public enum WeighingKind { Tare, Gross }
public enum ShipmentStatus { Created, InProgress, PartiallyLoaded, Loaded, Processed, Error, Cancelled }
public enum SegmentStatus { Pending, Active, Partial, Done }
public enum ReturnCase { None, Calibration, LoadedGoods }
public enum PostingMode { NotPosted, Declared, Claim }

public class TankMeasurement
{
    public DateTime AtUtc { get; set; }
    public decimal LevelMm { get; set; }
    public decimal TemperatureC { get; set; }
    public decimal Density15 { get; set; }
    public decimal VolumeL { get; set; }
}

public class Segment
{
    public int Number { get; set; }
    public string? ExternalId { get; set; }
    public int CompartmentNo { get; set; }
    public int? OrderId { get; set; }
    public int PartnerId { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public decimal OrderedQuantity { get; set; }
    public decimal LoadedQuantity { get; set; }
    public decimal LoadedGrossL { get; set; }
    public decimal LoadedMassKg { get; set; }
    public bool ExactQuantity { get; set; }
    public SegmentStatus Status { get; set; }
    /// <summary>Kontrolni segment (Dodatak A 5.1): zbir svih naloga za istu komoru; jedino se on toči.</summary>
    public bool IsControl { get; set; }
    /// <summary>Broj kontrolnog segmenta kome ovaj originalni segment pripada.</summary>
    public int? ControlNumber { get; set; }
    public int? TankId { get; set; }
    public int? ArmId { get; set; }
    public string? CustomsReference { get; set; }
    // Deklarisani podaci (prijem)
    public decimal? DeclaredMassKg { get; set; }
    public decimal? DeclaredDensity { get; set; }
    // Železnica: jedan segment je jedan vagon
    public int? WagonId { get; set; }
    public int? Track { get; set; }
    public int? Place { get; set; }
    public decimal? DeclaredGrossKg { get; set; }
    public decimal? DeclaredTareKg { get; set; }
    public decimal? WeighedGrossKg { get; set; }
    public decimal? WeighedTareKg { get; set; }
    public ClaimKind Claim { get; set; }
    public string? ClaimComment { get; set; }
    /// <summary>Količina koja se knjiži (kod železnice po vagi; kod reklamacije je unosi VSPO).</summary>
    public decimal? BookedMassKg { get; set; }
    public decimal? BookedVolumeL15 { get; set; }
}

public class Shipment : Entity
{
    public string Number { get; set; } = "";
    public ShipmentType Type { get; set; }
    public ShipmentStatus Status { get; set; }
    public string? ExternalId { get; set; }
    public int? CarrierId { get; set; }
    public int? VehicleId { get; set; }
    public int? ConsistId { get; set; }
    /// <summary>Gustina na 15 °C iz laboratorije (unosi se ručno); ako je nema, koristi se deklarisana.</summary>
    public decimal? LabDensity15 { get; set; }
    public int? MeasuredTankId { get; set; }
    public int? DriverId { get; set; }
    /// <summary>Slobodan opis vozila kada nije u master podacima (npr. baždarna cisterna).</summary>
    public string? VehicleText { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? PlannedStart { get; set; }
    public DateTime? PlannedEnd { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public string? ErrorText { get; set; }
    public List<Segment> Segments { get; set; } = new();
    /// <summary>Porudžbine na koje se nalog odnosi (izvedeno iz segmenata, da se nalozi jedne porudžbine nađu bez čitanja svih naloga).</summary>
    public List<int> OrderIds { get; set; } = new();

    // Prijem i povraćaj
    public string? InternalNumber { get; set; }
    public string? SupplierDocumentNumber { get; set; }
    public DateTime? SupplierDocumentDate { get; set; }
    public ReturnCase ReturnCase { get; set; }
    public int? OriginalShipmentId { get; set; }
    public TankMeasurement? StartMeasurement { get; set; }
    public TankMeasurement? EndMeasurement { get; set; }
    public decimal? GrossWeighedKg { get; set; }
    public decimal? TareWeighedKg { get; set; }
    public PostingMode Posting { get; set; }
    public decimal? BookedVolumeL15 { get; set; }
    public decimal? BookedMassKg { get; set; }
    public bool StockReversed { get; set; }
    public string? ShiftLeader { get; set; }

    /// <summary>Segmenti koji se fizički toče: kontrolni i oni koji nisu pod kontrolnim.</summary>
    public IEnumerable<Segment> Loadable() => Segments.Where(s => s.IsControl || s.ControlNumber is null);
    /// <summary>Originalni segmenti (bez kontrolnih); po njima se prave izveštaji.</summary>
    public IEnumerable<Segment> Originals() => Segments.Where(s => !s.IsControl);
}

public enum TransactionDirection { Dispatch, Receipt }
/// <summary>Količina skinuta sa jednog sublot-a. ForOwnerId je vlasnik goriva za koje je skinuta: kod aditiva to može biti neko drugi, a ne vlasnik aditiva.</summary>
public class SublotDraw { public int SublotId { get; set; } public int MaterialId { get; set; } public int TankId { get; set; } public decimal Quantity { get; set; } public int? ForOwnerId { get; set; } }
public class Transaction : Entity
{
    public string Reference { get; set; } = "";
    public int ShipmentId { get; set; }
    public int SegmentNumber { get; set; }
    public TransactionDirection Direction { get; set; }
    public int? ArmId { get; set; }
    public int? TankId { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public decimal PresetQuantity { get; set; }
    public decimal GrossVolumeL { get; set; }
    public decimal NetVolumeL15 { get; set; }
    public decimal MassKg { get; set; }
    public decimal DensityKgM3 { get; set; }
    public decimal TemperatureC { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
    public bool CompletedNormally { get; set; }
    public bool MeasurementValid { get; set; } = true;
    public bool Manual { get; set; }
    public bool Reversed { get; set; }
    public string? FaultText { get; set; }
    /// <summary>Iz kojih sublot-ova je roba uzeta (sledljivost, 3.8).</summary>
    public List<SublotDraw> Draws { get; set; } = new();
    /// <summary>Komponente za koje nije nađen sublot sa dovoljnom količinom (čeka ručnu dodelu).</summary>
    public List<SublotDraw> Unassigned { get; set; } = new();
    /// <summary>Ima količinu koja čeka ručnu dodelu sublot-a (izvedeno iz liste iznad, radi brzog upita).</summary>
    public bool PendingAssignment { get; set; }
    public int? CreatedSublotId { get; set; }
}

// ---------- Zalihe (3.8) ----------
public class Sublot : Entity
{
    public string Number { get; set; } = "";
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public int OwnerId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public decimal RemainingQuantity { get; set; }
    public bool Active { get; set; } = true;
    public bool Closed { get; set; }
    public int? SourceTransactionId { get; set; }
    public string? Origin { get; set; }
    public SublotKind Kind { get; set; }
    public int? ShipmentId { get; set; }
    /// <summary>Pretovar po kome je roba stigla, kada nije stigla po nalogu (brod, cevovod).</summary>
    public string? Reference { get; set; }
}
public enum AdjustmentKind { ReconciliationLoss, ReconciliationGain, SublotClosing }
public class StockAdjustment : Entity
{
    public AdjustmentKind Kind { get; set; }
    public DateTime AtUtc { get; set; }
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public int? SublotId { get; set; }
    public int? PartnerId { get; set; }
    public int? ProductId { get; set; }
    public decimal Quantity { get; set; }
    public string? Note { get; set; }
    public string? Operator { get; set; }
}

// ---------- Red čekanja (3.9) ----------
public enum QueueStatus { Waiting, Called, Entered, AtBay, Loading, Loaded, DocumentsIssued, Completed, Removed, TimedOut }
public enum NextCallSignal { ShipmentLoaded, DocumentDeskCardRead, ExitGateCardRead }
public class ArmPlan { public int SegmentNumber { get; set; } public int CompartmentNo { get; set; } public int ArmId { get; set; } public int Sequence { get; set; } }
public class QueueEntry : Entity
{
    public int ShipmentId { get; set; }
    public int QueueNumber { get; set; }
    public DateTime EnteredUtc { get; set; }
    public double Rank { get; set; }
    public int Priority { get; set; } = 9;
    public QueueStatus Status { get; set; }
    public int? BayId { get; set; }
    public DateTime? CalledUtc { get; set; }
    public bool SlotReleased { get; set; }
    public string? WaitingReason { get; set; }
    public List<ArmPlan> Plan { get; set; } = new();
    public bool IsOpen => Status is not (QueueStatus.Completed or QueueStatus.Removed or QueueStatus.TimedOut);
}
public class QueueSettings : Entity
{
    public bool Running { get; set; } = true;
    /// <summary>Procenat utovarenosti tekućeg naloga pri kom se poziva sledeće vozilo; 0 = prema izabranom signalu.</summary>
    public int ThresholdPercent { get; set; }
    /// <summary>Minuta koje pozvani vozač ima da se javi na ulaznoj rampi; 0 = bez provere.</summary>
    public int CallTimeoutMinutes { get; set; }
    public bool PriorityEnabled { get; set; } = true;
    public NextCallSignal NextCallSignal { get; set; } = NextCallSignal.DocumentDeskCardRead;
    public string? DisplayMessage { get; set; }
    [SystemMaintained] public int LastQueueNumber { get; set; }
}

// ---------- Dnevnik, dokumenti, ERP ----------
public enum LogCategory { Operator, Workflow, Queue, Stock, Erp, Device, Override, System }
public class LogEntry : Entity
{
    public DateTime AtUtc { get; set; }
    public LogCategory Category { get; set; }
    public string Message { get; set; } = "";
    public string? Operator { get; set; }
    public int? ShipmentId { get; set; }
}
public enum DocumentType { LoadingPlan, DeliveryNote, AdditiveStatement, MarkingReport, ReceiptReport, ReturnReport, RailReport, AdditiveReceiptReport, QualityCertificate, VesselReport, BatchReport, ExciseDocument, BioCertificate }
public class Document : Entity
{
    public DocumentType Type { get; set; }
    public int ShipmentId { get; set; }
    public int? SegmentNumber { get; set; }
    public string Title { get; set; } = "";
    public string Html { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public bool Printed { get; set; }
    public int? AdditiveReceiptId { get; set; }
    /// <summary>Dokument je priložen fajl (npr. PDF izveštaj laboratorije), a ne strana koju je napravio TMS.</summary>
    public int? AttachmentId { get; set; }
}

// ---------- Prijem aditiva iz IBC kontejnera (procedura Aditiviranje, koraci 01-02) ----------
public class AdditiveReceipt : Entity
{
    public string Number { get; set; } = "";
    /// <summary>Čiji je aditiv: kupac koji donosi svoj za uslužno aditiviranje. Prazno = vlasnik rezervoara.</summary>
    public int? OwnerId { get; set; }
    public string? ExternalId { get; set; }
    public TransferStatus Status { get; set; }
    public int MaterialId { get; set; }
    public int TankId { get; set; }
    public decimal DeclaredVolumeL { get; set; }
    public decimal? DeclaredMassKg { get; set; }
    public string? SupplierDocumentNumber { get; set; }
    public DateTime? SupplierDocumentDate { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public TankMeasurement? Start { get; set; }
    public TankMeasurement? End { get; set; }
    public decimal? ReceivedVolumeL { get; set; }
    public int? CreatedSublotId { get; set; }
    public int? DocumentId { get; set; }
    public string? Operator { get; set; }
}
public enum ErpPostingStatus { Pending, Sent, Failed }
public class ErpPosting : Entity
{
    public string Kind { get; set; } = "";
    /// <summary>Nalog na koji se poruka odnosi; prazno za poruke bez naloga (obračun usluga).</summary>
    public int? ShipmentId { get; set; }
    public string Payload { get; set; } = "";
    public ErpPostingStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    /// <summary>Kada je poruka na redu za (ponovno) slanje.</summary>
    public DateTime NextAttemptUtc { get; set; }
}

/// <summary>Odobrenje poslato računaru protoka; zatvara se kada stigne merni listić.</summary>
public class MeterAuthorization : Entity
{
    public string Reference { get; set; } = "";
    public int ShipmentId { get; set; }
    public int SegmentNumber { get; set; }
    public int ArmId { get; set; }
    public TransactionDirection Direction { get; set; }
    public int? TankId { get; set; }
    public List<int> TankIds { get; set; } = new();
    public decimal PresetQuantity { get; set; }
    public DateTime StartedUtc { get; set; }
    public bool Open { get; set; } = true;
}

// ---------- Korisnici i role (3.11.4, 3.11.5) ----------
public class Role : Entity
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<string> Permissions { get; set; } = new();
}
public class User : Entity
{
    public string Username { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public int RoleId { get; set; }
    /// <summary>Spoljni korisnik (kupac ili prevoznik): vidi samo portal i samo podatke svoje kompanije, ma koju ulogu imao.</summary>
    public int? CompanyId { get; set; }
    [Secret] public string PasswordHash { get; set; } = "";
    /// <summary>Lozinku je postavio neko drugi (nov nalog, reset): korisnik mora da je promeni pre nego što nastavi rad.</summary>
    public bool MustChangePassword { get; set; }
    /// <summary>Kada je lozinka poslednji put postavljena; od tada teče rok važenja.</summary>
    [SystemMaintained] public DateTime? PasswordChangedUtc { get; set; }
    /// <summary>Heševi prethodnih lozinki, najnovija prva; nova lozinka ne sme biti nijedna od njih.</summary>
    [Secret] public List<string> PasswordHistory { get; set; } = new();
    /// <summary>Serijski broj kartice za prijavu na ekrane; uz karticu se po pravilu traži i PIN.</summary>
    public string? CardSerial { get; set; }
    [Secret] public string? PinHash { get; set; }
    public bool HasPin => !string.IsNullOrEmpty(PinHash);
    public bool Active { get; set; } = true;
    [SystemMaintained] public DateTime? LastLoginUtc { get; set; }
    public string FullName => $"{FirstName} {LastName}";
}

// ---------- Transfer iz rezervoara u rezervoar (3.3.3) ----------
public enum TransferStatus { Created, InProgress, Completed, Cancelled }
public enum ReferenceTank { Source, Destination }
public class TankTransfer : Entity
{
    public string Number { get; set; } = "";
    public TransferStatus Status { get; set; }
    public int OwnerId { get; set; }
    public int MaterialId { get; set; }
    public decimal OrderedQuantity { get; set; }
    public int SourceTankId { get; set; }
    public int SourceSublotId { get; set; }
    public int DestinationTankId { get; set; }
    /// <summary>Po merenju kog rezervoara se knjiži preneta količina (merenja izvora i odredišta se mogu razlikovati).</summary>
    public ReferenceTank Reference { get; set; } = ReferenceTank.Destination;
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public TankMeasurement? SourceStart { get; set; }
    public TankMeasurement? SourceEnd { get; set; }
    public TankMeasurement? DestinationStart { get; set; }
    public TankMeasurement? DestinationEnd { get; set; }
    public decimal? TransferredQuantity { get; set; }
    public bool Manual { get; set; }
    public int? CreatedSublotId { get; set; }
    public string? Operator { get; set; }
}

// ---------- Istorija izmena (3.11.1 Evidencija aktivnosti) ----------
public enum AuditAction { Created, Updated, Deleted }
public class AuditChange { public string Field { get; set; } = ""; public string? Old { get; set; } public string? New { get; set; } }
/// <summary>Jedna izmena koju je napravio korisnik: ko, kada, na kom zapisu i koja polja (staro i novo).</summary>
public class AuditEntry : Entity
{
    public DateTime AtUtc { get; set; }
    public int? UserId { get; set; }
    public string? Operator { get; set; }
    /// <summary>Vrsta zapisa (naziv entiteta, npr. Product).</summary>
    public string EntityType { get; set; } = "";
    public int EntityId { get; set; }
    /// <summary>Čitljiva oznaka zapisa u trenutku izmene (naziv, registracija, broj naloga).</summary>
    public string? Label { get; set; }
    public AuditAction Action { get; set; }
    public List<AuditChange> Changes { get; set; } = new();
}

// ---------- Merenja rezervoara kroz vreme ----------
public enum TankSnapshotSource { Periodic, Operation, Manual }
/// <summary>Izmereno i knjiženo stanje rezervoara u jednom trenutku.</summary>
public class TankSnapshot : Entity
{
    public int TankId { get; set; }
    public DateTime AtUtc { get; set; }
    public TankSnapshotSource Source { get; set; }
    public decimal LevelMm { get; set; }
    public decimal TemperatureC { get; set; }
    public decimal Density15 { get; set; }
    public decimal VolumeL { get; set; }
    /// <summary>Knjiženo stanje (zbir otvorenih sublot-ova) u trenutku merenja.</summary>
    public decimal BookedL { get; set; }
    /// <summary>Otpremljena količina koja još nije skinuta ni sa jednog sublot-a.</summary>
    public decimal UnassignedL { get; set; }
    /// <summary>Povod merenja kod operacija i ručnog snimanja (npr. početak istovara, broj naloga).</summary>
    public string? Note { get; set; }
    public string? Operator { get; set; }
}

// ---------- Prijave i odjave ----------
public enum SignInEventKind { SignedIn, SignedOut, Failed, LockedOut }
/// <summary>Jedna prijava, odjava ili neuspeo pokušaj prijave: ko, kada i odakle.</summary>
public class SignInEvent : Entity
{
    public DateTime AtUtc { get; set; }
    public SignInEventKind Kind { get; set; }
    /// <summary>Korisnik, kada je poznat (kod neuspelog pokušaja sa nepostojećim imenom ga nema).</summary>
    public int? UserId { get; set; }
    /// <summary>Korisničko ime kako je uneto, malim slovima i skraćeno na 64 znaka.</summary>
    public string Username { get; set; } = "";
    /// <summary>Adresa sa koje je zahtev stigao.</summary>
    public string? ClientAddress { get; set; }
    /// <summary>Pregledač ili program iz kog je zahtev stigao.</summary>
    public string? ClientAgent { get; set; }
    /// <summary>Kod neuspelog pokušaja i zaključavanja: razlog.</summary>
    public string? Reason { get; set; }
}
