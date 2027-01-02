namespace Tms.Domain;

// ---------- Elektronske otpremnice ----------
/// <summary>Dokle je otpremnica stigla. Kod ulazne otpremnice „Sent“ znači da je stigla od pošiljaoca.</summary>
public enum DeliveryNoteStatus { Draft, Sending, Sent, Received, Accepted, Partial, Rejected, Error, Paper, Cancelled }
/// <summary>Način otpreme, redom kojim ga označava tehničko uputstvo portala (1 do 5).</summary>
public enum DeliveryTransport { Own = 1, Carrier = 2, ReceiverTransport = 3, PersonalPickup = 4, PersonalDelivery = 5 }
/// <summary>Poruka koju TMS šalje portalu.</summary>
public enum DeliveryMessageKind { Note, Cancel, PhysicalReceipt, Receipt, ReceiptAccepted, ReceiptRejected, TransportStart }
public enum DeliveryMessageStatus { Queued, Submitted, Accepted, Refused }

/// <summary>Podaci firme onako kako idu u otpremnicu.</summary>
public class DeliveryPartyData
{
    public string Name { get; set; } = "";
    public string? TaxId { get; set; }
    public string? RegistrationNumber { get; set; }
    /// <summary>Jedinstveni broj korisnika javnih sredstava; prazno za privatnu firmu.</summary>
    public string? PublicSectorId { get; set; }
    public string? Street { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public string Country { get; set; } = "RS";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DeliveryPartyData Copy() => (DeliveryPartyData)MemberwiseClone();
}
/// <summary>Podaci firme za otpremnice, jednom uneti. Bez kompanije su to podaci terminala, to jest pošiljaoca.</summary>
public class DeliveryParty : Entity
{
    public int? CompanyId { get; set; }
    public DeliveryPartyData Data { get; set; } = new();
}
/// <summary>Podaci za prevoz opasne robe. Unosi ih i potvrđuje terminal; program ih ne zaključuje iz naziva robe.</summary>
public class DeliveryHazardData
{
    /// <summary>Da li je roba opasna za prevoz; prazno dok to neko ne kaže.</summary>
    public bool? Hazardous { get; set; }
    /// <summary>Četiri cifre, bez oznake UN.</summary>
    public string? UnNumber { get; set; }
    public string? ShippingName { get; set; }
    public string? HazardClass { get; set; }
    /// <summary>I, II ili III; crta kada je roba nema.</summary>
    public string? PackingGroup { get; set; }
    /// <summary>Kod ograničenja za tunele; crta kada ga nema. Uputstvo portala ga ne opisuje, pa se ne šalje.</summary>
    public string? TunnelCode { get; set; }
    /// <summary>Broj opasnosti sa table na vozilu. Nije obavezan.</summary>
    public string? HazardNumber { get; set; }
    /// <summary>Čovek je proverio podatke. Nepotvrđeni se ne šalju.</summary>
    public bool Confirmed { get; set; }
    public DeliveryHazardData Copy() => (DeliveryHazardData)MemberwiseClone();
}
/// <summary>Opasna roba po proizvodu ili materijalu, jednom uneta za sve otpremnice.</summary>
public class DeliveryHazard : Entity
{
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public DeliveryHazardData Data { get; set; } = new();
    /// <summary>Odakle je podatak, npr. bezbednosni list proizvođača.</summary>
    public string? Source { get; set; }
    /// <summary>Primer iz probnih podataka. Čim čovek sačuva svoje, oznaka nestaje.</summary>
    public bool Example { get; set; }
    public string? ConfirmedBy { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
}
public class DeliveryPlace
{
    public string? Street { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public string Country { get; set; } = "RS";
    /// <summary>Opis mesta iz porudžbine, kada ulica i mesto nisu razdvojeni.</summary>
    public string? Note { get; set; }
    public DeliveryPlace Copy() => (DeliveryPlace)MemberwiseClone();
}
public class DeliveryNoteLine
{
    public int Number { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    /// <summary>Litara na 15 °C.</summary>
    public decimal Quantity { get; set; }
    public decimal MassKg { get; set; }
    public decimal? Density15 { get; set; }
    /// <summary>Akcizna roba: uz stavku ide kategorija i gustina.</summary>
    public bool Excise { get; set; } = true;
    /// <summary>Podaci o opasnoj robi kakvi su bili pri slanju; prazno dok za robu niko ništa nije rekao.</summary>
    public DeliveryHazardData? Hazard { get; set; }
    /// <summary>Iz prijemnice: koliko je stiglo i koliko je od toga odbijeno.</summary>
    public decimal? Received { get; set; }
    public decimal? Rejected { get; set; }
    public string? Remark { get; set; }
}
/// <summary>Jedan korak u životu otpremnice.</summary>
public class DeliveryNoteStep
{
    public DateTime AtUtc { get; set; }
    public string? By { get; set; }
    public DeliveryNoteStatus Status { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Oznaka promene sa portala, da se ista promena ne obradi dva puta.</summary>
    public string? EventId { get; set; }
}

/// <summary>Elektronska otpremnica: izlazna nastaje iz utovara, ulazna stiže od dobavljača.</summary>
public class DeliveryNote : Entity
{
    public string Number { get; set; } = "";
    public TransactionDirection Direction { get; set; }
    public TransportMode Mode { get; set; }
    public int? ShipmentId { get; set; }
    /// <summary>Druga strana: primalac kod izlazne, pošiljalac kod ulazne.</summary>
    public int? PartnerId { get; set; }
    public int? CarrierId { get; set; }
    public DeliveryNoteStatus Status { get; set; }
    public DeliveryPartyData Sender { get; set; } = new();
    public DeliveryPartyData Receiver { get; set; } = new();
    public DeliveryPartyData? Carrier { get; set; }
    public DeliveryPlace From { get; set; } = new();
    public DeliveryPlace To { get; set; } = new();
    public DeliveryTransport Transport { get; set; } = DeliveryTransport.Carrier;
    /// <summary>Registracija kamiona, odnosno brojevi vagona.</summary>
    public string? Vehicle { get; set; }
    public string? DriverFirstName { get; set; }
    public string? DriverLastName { get; set; }
    public string? OrderReference { get; set; }
    public string? Remark { get; set; }
    public List<DeliveryNoteLine> Lines { get; set; } = new();
    /// <summary>Šta je na ulaznoj otpremnici sa portala pisalo o opasnoj robi.</summary>
    public string? HazardText { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? PlannedStartUtc { get; set; }
    public DateTime? PlannedEndUtc { get; set; }
    /// <summary>Dan izdavanja, po kome je portal vodi.</summary>
    public DateOnly? IssuedOn { get; set; }
    public DateTime? SentUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    /// <summary>Kod ulazne: kada je roba počela da se prima. Od tada teče rok za potvrdu.</summary>
    public DateTime? ReceiptStartedUtc { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
    public string? ReceiptNumber { get; set; }
    public string? ReceiptOfficialId { get; set; }
    public DateOnly? ReceiptIssuedOn { get; set; }
    public DateTime? ReceiptUtc { get; set; }
    /// <summary>Prijemnicu je napravio portal, jer primalac nije odgovorio u roku.</summary>
    public bool ReceiptAutomatic { get; set; }
    /// <summary>Odgovor pošiljaoca na prijemnicu: prihvaćena ili odbijena.</summary>
    public bool? ReceiptAnswer { get; set; }
    /// <summary>Oznaka koju je dodelio portal.</summary>
    public string? OfficialId { get; set; }
    /// <summary>Broj naloga je dala simulacija, a ne portal.</summary>
    public bool Simulated { get; set; }
    public string? PaperNumber { get; set; }
    public string? PaperReason { get; set; }
    public DateTime? PaperUtc { get; set; }
    public DateTime? PaperEnteredUtc { get; set; }
    /// <summary>Spoljni prikaz sa portala, sačuvan uz nalog.</summary>
    public int? ViewAttachmentId { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorText { get; set; }
    /// <summary>Radnja koju portal nije prihvatio. Samo neprihvaćena otpremnica prelazi u grešku; posle ostalih radnji stanje ostaje kakvo je bilo.</summary>
    public DeliveryMessageKind? ErrorIn { get; set; }
    public List<DeliveryNoteStep> History { get; set; } = new();

    public bool Outgoing => Direction == TransactionDirection.Dispatch;
    /// <summary>Roba sme na put: otpremnica je na portalu ili je izdata papirna.</summary>
    public bool Issued => Status is DeliveryNoteStatus.Sent or DeliveryNoteStatus.Received or DeliveryNoteStatus.Accepted or DeliveryNoteStatus.Partial or DeliveryNoteStatus.Rejected || PaperUtc is not null && Status != DeliveryNoteStatus.Cancelled;
}

/// <summary>Poruka ka portalu. Sadržaj i oznaka zahteva se ne menjaju pri ponovnom slanju, pa se ista poruka ne može uneti dva puta.</summary>
public class DeliveryMessage : Entity
{
    public int NoteId { get; set; }
    public DeliveryMessageKind Kind { get; set; }
    public string RequestId { get; set; } = "";
    public string Xml { get; set; } = "";
    public DeliveryMessageStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? FirstSentUtc { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
}

/// <summary>Podešavanja otpremnica. Rokovi su početne vrednosti iz zakona kako ga je pročitao autor; terminal ih proverava i menja.</summary>
public class DeliveryNoteSettings : Entity
{
    /// <summary>Otpremnice nastaju same iz završenog utovara.</summary>
    public bool Enabled { get; set; }
    public DateTime? EnabledUtc { get; set; }
    /// <summary>Potpuna otpremnica se šalje čim nastane, bez čekanja čoveka.</summary>
    public bool AutoSend { get; set; }
    /// <summary>Izlazna rampa se ne otvara dok otpremnica nije poslata.</summary>
    public bool ExitWaits { get; set; }
    public int ConfirmWorkingDays { get; set; } = 3;
    public int ReceiptDays { get; set; } = 8;
    public int AnswerDays { get; set; } = 30;
    public int PaperWorkingDays { get; set; } = 1;
    /// <summary>Koliko dana otpremnica važi bez potvrde prijema.</summary>
    public int ValidityDays { get; set; } = 30;
    /// <summary>Koliko dana pre isteka roka počinje upozorenje.</summary>
    public int WarnDays { get; set; } = 1;
    /// <summary>Koliko posle slanja vozilo polazi, kada vreme polaska nije upisano.</summary>
    public int StartMinutes { get; set; } = 15;
    public int TravelHours { get; set; } = 4;
}
/// <summary>Do kog dana su promene sa portala pročitane.</summary>
public class DeliverySync : Entity
{
    public DateOnly ReadTo { get; set; }
    public DateTime ReadUtc { get; set; }
    public string? Error { get; set; }
}

// ---------- EMCS ----------
public enum EmcsKind { Ie815, Ie818 }
public class EmcsTrader
{
    public string? ExciseNumber { get; set; }
    public string Name { get; set; } = "";
    public string? Street { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
}
/// <summary>
/// Podaci za EMCS poruku uz akcizni dokument: nacrt dokumenta koji prati robu (IE815) ili izveštaj o prijemu (IE818).
/// Šifre iz evropskih spiskova unosi terminal; TMS ih ne pogađa.
/// </summary>
public class EmcsDraft : Entity
{
    public EmcsKind Kind { get; set; }
    public int ExciseDocumentId { get; set; }
    public int? ProductId { get; set; }
    public string Reference { get; set; } = "";
    public EmcsTrader Consignor { get; set; } = new();
    public EmcsTrader Consignee { get; set; } = new();
    public string Language { get; set; } = "en";
    public string? SenderCountry { get; set; }
    public string? DispatchWarehouse { get; set; }
    public string? DispatchOffice { get; set; }
    public string? DestinationOffice { get; set; }
    public string? DestinationType { get; set; }
    public string? GuarantorType { get; set; }
    public string? OriginType { get; set; }
    public string? TransportArrangement { get; set; }
    public string? TransportMode { get; set; }
    public string? TransportUnit { get; set; }
    public string? JourneyTime { get; set; }
    public string? PackageKind { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? ExciseProductCode { get; set; }
    public string? CnCode { get; set; }
    public string Goods { get; set; } = "";
    public string? Vehicle { get; set; }
    public decimal Quantity { get; set; }
    public decimal NetMassKg { get; set; }
    public decimal GrossMassKg { get; set; }
    public decimal? Density15 { get; set; }
    public DateTime? DispatchUtc { get; set; }
    // Izveštaj o prijemu
    public string? Arc { get; set; }
    public int Sequence { get; set; } = 1;
    public DateOnly? ArrivedOn { get; set; }
    /// <summary>1 primljeno, 2 primljeno sa primedbom, 3 odbijeno, 4 delimično odbijeno.</summary>
    public int Conclusion { get; set; } = 1;
    public decimal? Received { get; set; }
    public decimal? Refused { get; set; }
    public string? ReasonCode { get; set; }
    public string? ReasonText { get; set; }
    public DateTime CreatedUtc { get; set; }
}
