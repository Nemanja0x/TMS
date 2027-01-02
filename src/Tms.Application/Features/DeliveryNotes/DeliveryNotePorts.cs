using Tms.Domain;

namespace Tms.Application;

public enum DeliveryRequestState { Pending, Done, Failed }
/// <param name="DocumentId">Oznaka dokumenta koju je dodelio portal.</param>
public record DeliveryRequestResult(DeliveryRequestState State, string? DocumentId, string? Code, string? Text);
public enum DeliveryEventKind { Other, Created, Cancelled, Started, Confirmed, ReceiptCreated, ReceiptAccepted, ReceiptRejected, ReceiptCancelled }
/// <summary>Promena objavljena na portalu, za dokumente firme čijim se ključem čita.</summary>
public record DeliveryEvent(string Id, DeliveryEventKind Kind, DateTime AtUtc, string? NoteId, string? NoteNumber, string? ReceiptId, string? ReceiptNumber, bool Automatic);

/// <summary>Portal je poruku odbio i ponavljanje iste poruke ne pomaže.</summary>
public class DeliveryRefusedException : Exception { public string Code { get; } public DeliveryRefusedException(string code, string text) : base(text) => Code = code; }

/// <summary>Portal elektronskih otpremnica. Pozivi idu mrežom, pa se zovu iz pozadine, van zaključavanja terminala.</summary>
public interface IDeliveryNoteGateway
{
    /// <summary>Odgovori su izmišljeni: ništa ne ide portalu.</summary>
    bool Simulated { get; }
    /// <summary>Zašto slanje nije moguće; prazno kada je veza podešena.</summary>
    string? Problem { get; }
    /// <summary>Baca grešku 501 dok veza nije podešena.</summary>
    void EnsureReady();
    Task SubmitAsync(string requestId, string xml, CancellationToken ct = default);
    /// <summary>Ishod poslate poruke; prazno ako portal za nju još ne zna.</summary>
    Task<DeliveryRequestResult?> ResultAsync(string requestId, DateOnly day, CancellationToken ct = default);
    Task<List<DeliveryEvent>> EventsAsync(bool outgoing, DateOnly day, CancellationToken ct = default);
    Task<string> XmlAsync(bool outgoing, bool receipt, string documentId, CancellationToken ct = default);
    /// <summary>Spoljni prikaz otpremnice (PDF) koji vozač pokazuje; prazno ako ga nema.</summary>
    Task<byte[]?> ViewAsync(string documentId, CancellationToken ct = default);
}
/// <summary>Slanje EMCS poruke nacionalnom sistemu. Nije napisano: pristup se razlikuje po zemljama.</summary>
public interface IEmcsGateway { void EnsureReady(); Task SendAsync(EmcsDraft draft, string xml, CancellationToken ct = default); }
/// <summary>Uloga primaoca u probi; postoji samo u simulaciji.</summary>
public interface IDeliveryNoteTrial
{
    void Confirm(DeliveryNote note); void Receipt(DeliveryNote note, List<DeliveryNoteLine> lines); void Incoming(DeliveryNote note);
}
