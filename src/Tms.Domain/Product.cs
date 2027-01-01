namespace Tms.Domain;

// ---------- Terminal: podešavanja koja razlikuju jedan terminal od drugog ----------
/// <summary>Ono što je na svakom terminalu drugačije, a ranije je bilo u kodu: naziv, vremenska zona, valuta, jezik dokumenata, pravila za termine.</summary>
public class TerminalSettings : Entity
{
    public string Name { get; set; } = "Terminal";
    public string? Address { get; set; }
    /// <summary>IANA naziv vremenske zone (npr. Europe/Belgrade); po njoj se računaju dani, meseci i termini. Prazno = zona servera.</summary>
    public string? TimeZone { get; set; }
    public string Currency { get; set; } = "EUR";
    /// <summary>Jezik dokumenata koje terminal izdaje (en, sr).</summary>
    public string DocumentLanguage { get; set; } = "en";
    /// <summary>Vozilo bez zakazanog termina ne može u red čekanja.</summary>
    public bool AppointmentRequired { get; set; }
    /// <summary>Koliko minuta pre početka termina vozač sme da se prijavi.</summary>
    public int EarlyMinutes { get; set; } = 60;
    /// <summary>Koliko minuta posle kraja termina prijava još važi.</summary>
    public int LateMinutes { get; set; } = 30;
    /// <summary>Paket pravila po zemlji (oznake dokumenata, jedinica prijave, rokovi).</summary>
    public string CountryPack { get; set; } = "GEN";
    /// <summary>Broj terminala kod nadležnog organa za akcizu.</summary>
    public string? ExciseNumber { get; set; }
    /// <summary>Pretakanje ne počinje bez urađenog pregleda cisterne.</summary>
    public bool TruckCheckRequired { get; set; }
}

// ---------- Kvalitet robe ----------
/// <summary>Granica jednog svojstva (npr. gustina na 15 °C, sadržaj sumpora). Prazna granica se ne proverava.</summary>
public class QualityLimit
{
    public string Property { get; set; } = "";
    public string? Unit { get; set; }
    /// <summary>Metoda ispitivanja, kako je navodi laboratorija.</summary>
    public string? Method { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public bool Required { get; set; } = true;
}
/// <summary>Zahtevi kvaliteta za jedan materijal. Vrednosti unosi korisnik iz standarda koji za njega važi.</summary>
public class QualitySpec : Entity
{
    public string Name { get; set; } = "";
    public int MaterialId { get; set; }
    public bool Active { get; set; } = true;
    public List<QualityLimit> Limits { get; set; } = new();
}
public enum QualityVerdict { Pending, Released, Rejected }
public class QualityResult
{
    public string Property { get; set; } = "";
    public decimal? Value { get; set; }
}
/// <summary>Ispitivanje uzorka iz rezervoara. Dok uzorak nije pušten, iz rezervoara koji traži puštanje nema utovara.</summary>
public class QualityTest : Entity
{
    public string Number { get; set; } = "";
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public int? SublotId { get; set; }
    public DateTime SampledUtc { get; set; }
    public string? Laboratory { get; set; }
    /// <summary>Broj izveštaja laboratorije.</summary>
    public string? CertificateNumber { get; set; }
    public List<QualityResult> Results { get; set; } = new();
    public QualityVerdict Verdict { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? DecidedBy { get; set; }
    /// <summary>Do kada puštanje važi; prazno = dok u rezervoar ne stigne nova roba.</summary>
    public DateTime? ValidUntilUtc { get; set; }
    /// <summary>Roba je puštena iako rezultat nije u granicama ili nije potpun: ko je to odobrio stoji u DecidedBy, a zašto ovde.</summary>
    public string? DeviationReason { get; set; }
    public string? Note { get; set; }
}

// ---------- Fajlovi uz zapise (izveštaji laboratorije, bezbednosni listovi) ----------
public enum AttachmentKind { QualityCertificate, SafetyDataSheet, Other }
public class Attachment : Entity
{
    /// <summary>Uz šta stoji: Tank, Sublot, QualityTest, Material, Shipment.</summary>
    public string EntityType { get; set; } = "";
    public int EntityId { get; set; }
    public AttachmentKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Štampa se uz otpremnicu robe iz tog rezervoara ili sublot-a.</summary>
    public bool WithDelivery { get; set; }
    public DateTime UploadedUtc { get; set; }
    public string? UploadedBy { get; set; }
}
/// <summary>Sadržaj fajla, odvojen da se spiskovi ne bi čitali zajedno sa fajlovima.</summary>
public class AttachmentContent : Entity
{
    public int AttachmentId { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

// ---------- Kvote i kredit ----------
public enum QuotaPeriod { Day, Week, Month, Total }
/// <summary>Koliko kupac sme da preuzme u periodu. Bez proizvoda kvota važi za zbir svih proizvoda.</summary>
public class Quota : Entity
{
    public int CustomerId { get; set; }
    public int? ProductId { get; set; }
    public decimal QuantityL15 { get; set; }
    public QuotaPeriod Period { get; set; } = QuotaPeriod.Month;
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    /// <summary>Prekoračenje zaustavlja nalog; inače se samo upozorava.</summary>
    public bool Blocking { get; set; } = true;
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}
/// <summary>Kredit kupca. Dugovanje stiže iz poslovnog sistema ili se unosi ručno; terminal mu dodaje vrednost otvorenih naloga.</summary>
public class CreditAccount : Entity
{
    public int CustomerId { get; set; }
    public decimal Limit { get; set; }
    public decimal Exposure { get; set; }
    public DateTime? ExposureAtUtc { get; set; }
    /// <summary>Kupcu je zaustavljena isporuka, bez obzira na raspoloživ iznos.</summary>
    public bool OnHold { get; set; }
    public string? HoldReason { get; set; }
}
/// <summary>Odobren izuzetak: nalog sme u red iako je preko kvote ili kredita.</summary>
public class LiftingWaiver : Entity
{
    public int ShipmentId { get; set; }
    public string Reason { get; set; } = "";
    public string? ApprovedBy { get; set; }
    public DateTime ApprovedUtc { get; set; }
    /// <summary>Šta je bilo prekoračeno kada je odobreno.</summary>
    public List<string> Findings { get; set; } = new();
    /// <summary>Oznake i iznosi prekoračenja u trenutku odobrenja. Ako kasnije nešto postane gore ili se pojavi novo, izuzetak ne važi.</summary>
    public List<string> Covered { get; set; } = new();
}

// ---------- Termini ----------
/// <summary>Radno vreme pretakališta podeljeno na termine jednake dužine, sa brojem vozila po terminu.</summary>
public class SlotSchedule : Entity
{
    public string Name { get; set; } = "";
    public List<DayOfWeek> Days { get; set; } = new();
    /// <summary>Minuti od ponoći, po vremenu terminala.</summary>
    public int StartMinute { get; set; } = 6 * 60;
    public int EndMinute { get; set; } = 22 * 60;
    public int SlotMinutes { get; set; } = 60;
    public int Capacity { get; set; } = 4;
    public bool Active { get; set; } = true;
}
/// <summary>Čuvaju se Booked, Arrived i Cancelled; Completed i Missed se izvode iz naloga i vremena pri čitanju.</summary>
public enum AppointmentStatus { Booked, Arrived, Completed, Missed, Cancelled }
public class Appointment : Entity
{
    public string Number { get; set; } = "";
    public int ScheduleId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public int CarrierId { get; set; }
    public int? VehicleId { get; set; }
    public int? ShipmentId { get; set; }
    public AppointmentStatus Status { get; set; }
    public DateTime? ArrivedUtc { get; set; }
    public string? Note { get; set; }
}
