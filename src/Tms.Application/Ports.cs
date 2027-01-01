using Tms.Domain;

namespace Tms.Application;

// =====================================================================================
// PORTOVI: sve tačke na kojima servis dodiruje spoljni svet. Svaki port ima dve
// implementacije u Tms.Infrastructure: simulaciju i produkcioni adapter.
// =====================================================================================

/// <summary>
/// Skladište podataka. Agregati (nalog sa segmentima, proizvod sa komponentama...) čuvaju se celi.
/// Ugovor koji obe implementacije poštuju:
///  - Add odmah dodeljuje Id;
///  - učitan zapis je "živ": izmena njegovih polja se čuva bez posebnog poziva;
///  - Set vidi i ono što je u istoj operaciji dodato ili izmenjeno;
///  - Update prepisuje sačuvani zapis vrednostima iz prosleđenog; prosleđeni objekat posle toga više ne treba menjati.
///    Ako prosleđeni nosi verziju (Version) različitu od sačuvane, izmena se odbija (409); verzija 0 se ne proverava;
///  - svaki zapis ima Version: 1 pri dodavanju, a skladište ga uvećava kad god se zapis promeni, najkasnije u SaveChangesAsync.
/// </summary>
public interface ITmsStore
{
    IQueryable<T> Set<T>() where T : Entity;
    T? Find<T>(int id) where T : Entity;
    T Add<T>(T entity) where T : Entity;
    void Update<T>(T entity) where T : Entity;
    void Remove<T>(T entity) where T : Entity;
    /// <summary>Briše sve zapise koji zadovoljavaju uslov, bez učitavanja; vraća broj obrisanih. Za čišćenje starih podataka.</summary>
    int RemoveWhere<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : Entity;
    Task SaveChangesAsync(CancellationToken ct = default);

    /// <summary>Početak poslovne operacije. Nad bazom otvara transakciju.</summary>
    Task BeginAsync(CancellationToken ct = default);
    /// <summary>Potvrda operacije: sve izmene postaju trajne.</summary>
    Task CommitAsync(CancellationToken ct = default);
    /// <summary>Odustajanje: nad bazom se sve izmene iz operacije poništavaju. Memorijsko skladište to ne ume.</summary>
    Task RollbackAsync(CancellationToken ct = default);
}

/// <summary>Priprema skladišta pri pokretanju servisa (npr. migracije baze).</summary>
public interface IStoreBootstrap
{
    Task InitializeAsync(CancellationToken ct = default);
    /// <summary>Zapisivanje na disk pri gašenju (ima smisla samo za memorijsko skladište).</summary>
    void Flush();
}

/// <summary>Redosled izvršavanja: jedna poslovna operacija u jednom trenutku (zamenjuje transakciju baze u memorijskom skladištu).</summary>
public interface IOperationGate { Task<IDisposable> EnterAsync(CancellationToken ct = default); }

public record TankShare(int TankId, decimal Fraction);

/// <summary>Odobrenje za točenje koje se šalje računaru protoka.</summary>
public record LoadAuthorization(
    string Reference, int ArmId, string ArmName, int RecipeNumber, TransactionDirection Direction,
    decimal PresetQuantityL15, decimal NominalQuantityL15, decimal Density15, IReadOnlyList<TankShare> Tanks, IReadOnlyList<int>? VesselIds = null);

/// <summary>Merni listić koji računar protoka vraća po završetku ili prekidu točenja.</summary>
public record MeterTicket(
    string Reference, int ArmId, decimal GrossVolumeL, decimal NetVolumeL15, decimal MassKg, decimal DensityKgM3, decimal TemperatureC,
    DateTime StartedUtc, DateTime EndedUtc, bool CompletedNormally, bool MeasurementValid, string? FaultText);

public record ArmLiveStatus(int ArmId, string Reference, decimal PresetQuantity, decimal LoadedQuantity, bool Running);

/// <summary>Računari protoka (preset kontroleri) na utakačkim rukama i istovarnim mestima.</summary>
public interface IPresetController
{
    Task AuthorizeAsync(LoadAuthorization authorization, CancellationToken ct = default);
    Task AbortAsync(int armId, string reason, CancellationToken ct = default);
    Task<IReadOnlyList<ArmLiveStatus>> GetLiveStatusAsync(CancellationToken ct = default);
}

/// <summary>Ulaz za događaje sa opreme. Adapter (simulacija ili OPC UA) poziva ove metode.</summary>
public interface IFieldEvents
{
    Task OnMeterTicketAsync(MeterTicket ticket, CancellationToken ct = default);
    Task OnTickAsync(CancellationToken ct = default);
}

public record TankReading(decimal LevelMm, decimal TemperatureC, decimal Density15, decimal VolumeL, DateTime AtUtc);

/// <summary>Sistem za merenje nivoa u rezervoarima (TIS/TGS).</summary>
public interface ITankGauging { Task<TankReading> ReadAsync(Tank tank, CancellationToken ct = default); }

public record ErpResult(bool Success, string? Error);

/// <summary>Izlazni interfejs prema ERP-u (SAP): knjiženje otpreme i prijema.</summary>
/// <remarks>messageId je stalan za jednu poruku; ERP po njemu prepoznaje ponovljenu isporuku.</remarks>
public interface IErpGateway { Task<ErpResult> SendAsync(string kind, string payloadJson, string messageId, CancellationToken ct = default); }

public enum CardReader { EntryBarrier, Island, DocumentDesk, ExitGate }
public enum LightPosition { Entry, Exit }
public enum LightColor { Red, Green }
public record DisplayRow(int QueueNumber, string Registration, string? Bay, string Status, string? Arms, int ProgressPercent);
public record DisplayContent(IReadOnlyList<DisplayRow> Rows, string? Message);

/// <summary>Rampe, semafori na ostrvima i LCD displej za vozače.</summary>
public interface IFieldDevices
{
    Task OpenBarrierAsync(CardReader gate, string reason, CancellationToken ct = default);
    Task SetTrafficLightAsync(Bay bay, LightPosition position, LightColor color, CancellationToken ct = default);
    Task UpdateDriverDisplayAsync(DisplayContent content, CancellationToken ct = default);
}

/// <summary>Železnička vaga: vraća masu vagona koji je trenutno na vagi, u kg.</summary>
public interface IRailScale { Task<decimal> ReadAsync(TransportUnit wagon, CancellationToken ct = default); }

/// <summary>
/// Kuka samo za simulaciju: javlja simuliranom postrojenju da je stigao pun vagon.
/// U produkciji je implementacija prazna, jer stvarni vagon ne treba nikome javljati.
/// </summary>
public interface ISimulationHooks
{
    void LoadedWagonArrived(int wagonId, decimal contentKg);
    /// <summary>Brod ili cevovod: u stvarnosti pumpe vodi automatika, ovde ih pomera takt simulacije.</summary>
    void PumpStarted(int? sourceTankId, int? destinationTankId, decimal quantity, string label);
    void PumpStopped(string label);
}
public class NoSimulationHooks : ISimulationHooks
{
    public void LoadedWagonArrived(int wagonId, decimal contentKg) { }
    public void PumpStarted(int? sourceTankId, int? destinationTankId, decimal quantity, string label) { }
    public void PumpStopped(string label) { }
}

/// <summary>Štampa dokumenata (otpremnica, izveštaji) na štampač sa zadatom adresom. Neuspeh je izuzetak, pa se štampa ponavlja.</summary>
public interface IDocumentPrinter { Task PrintAsync(string address, string title, int copies, byte[] pdf, CancellationToken ct = default); }

/// <summary>Sistem nadležnog organa za akcizu: predaje dokument i vraća njegovu oznaku.</summary>
public interface IExciseGateway { Task<string> SubmitAsync(ExciseDocument document, Domain.Rules.CountryPack pack, CancellationToken ct = default); }
/// <summary>Slanje događaja drugom programu. Neuspeh je izuzetak, pa se slanje ponavlja.</summary>
public interface IWebhookSender { Task SendAsync(OutboundJob job, CancellationToken ct = default); }
/// <summary>Slanje e-pošte sa dokumentima u prilogu.</summary>
public interface IEmailSender { Task SendAsync(OutboundJob job, IReadOnlyList<(string Name, byte[] Pdf)> files, CancellationToken ct = default); }

/// <summary>Ko izvršava operaciju (za dnevnik). API ga puni iz zaglavlja zahteva.</summary>
public interface IOperatorContext
{
    string? Name { get; set; }
    int? UserId { get; set; }
    /// <summary>Kompanija spoljnog korisnika (kupac, prevoznik); prazno za zaposlene na terminalu i za uređaje.</summary>
    int? CompanyId { get; set; }
    /// <summary>Adresa i program sa kog je zahtev stigao (za zapis o prijavama); prazno za unutrašnje operacije.</summary>
    string? ClientAddress { get; set; }
    string? ClientAgent { get; set; }
    ISet<string> Permissions { get; }
    bool Has(string permission);
}
public class OperatorContext : IOperatorContext
{
    public string? Name { get; set; }
    public int? UserId { get; set; }
    public int? CompanyId { get; set; }
    public string? ClientAddress { get; set; }
    public string? ClientAgent { get; set; }
    public ISet<string> Permissions { get; } = new HashSet<string>();
    public bool Has(string permission) => Permissions.Contains(permission);
}

public class TmsOptions
{
    /// <summary>Dodatak na deklarisanu količinu pri istovaru AC, u % (procedura istovara, korak 03.2).</summary>
    public decimal ReceiptAllowancePercent { get; set; } = 10m;
    /// <summary>Dodatak pri povraćaju robe, u % (procedura povraćaja: 10 %).</summary>
    public decimal ReturnAllowancePercent { get; set; } = 10m;
    /// <summary>Dodatak na zbir vagona pri istovaru kompozicije, u % (uputstvo za vagon pretakalište: inicijalno 10 %).</summary>
    public decimal RailReceiptAllowancePercent { get; set; } = 10m;
    /// <summary>Broj mesta po koloseku na vagon pretakalištu (uputstvo: kolosek 1 ima 5, kolosek 2 ima 7 mesta).</summary>
    public int[] RailTrackPlaces { get; set; } = { 5, 7 };
    /// <summary>Dozvoljeno odstupanje izmerene od deklarisane količine pri prijemu, u % (primer izveštaja u proceduri istovara VC: 0,15 %).</summary>
    public decimal AllowedDeviationPercent { get; set; } = 0.15m;
    /// <summary>Dozvoljena razlika pri pretovaru broda, u %: obala prema tovarnom listu i brod prema obali.</summary>
    public decimal BulkDeviationPercent { get; set; } = 0.3m;
    /// <summary>Koliko sme da nedostaje do zadate količine da bi se stavka smatrala završenom, u litrima.</summary>
    public decimal CompletionToleranceL { get; set; } = 5m;
    /// <summary>Na koliko minuta se snimaju merenja svih rezervoara; 0 = bez periodičnog snimanja.</summary>
    public int TankSnapshotIntervalMinutes { get; set; } = 15;
    /// <summary>Koliko dana se čuvaju periodična merenja rezervoara; 0 = trajno. Merenja uz operacije i ručna se ne brišu.</summary>
    public int TankSnapshotRetentionDays { get; set; } = 0;
    /// <summary>Merač daje zapreminu na temperaturi robe, a ne na 15 °C; tada je dnevni bilans svodi sam, približno, samo za potrebe analize.</summary>
    public bool TankVolumeObserved { get; set; } = false;
}
