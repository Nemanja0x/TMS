namespace Tms.Domain;

// ---------- AI pomoćnik ----------
/// <summary>Šta se traži od pomoćnika: odgovor, čitanje papira ili tekst iz činjenica koje je servis sam izračunao.</summary>
public enum AiKind { Question, Order, PaperTicket, Certificate, Credential, Event, Shift, Loss, Daily, Reply, Registers, SetupList }
public enum AiTaskStatus { Queued, Running, Done, Failed }

/// <summary>Podaci iz kojih je odgovor nastao; čovek ih otvara pored odgovora.</summary>
public class AiSource
{
    public string Title { get; set; } = "";
    /// <summary>Ekran na kome se isti podaci vide.</summary>
    public string? Route { get; set; }
    /// <summary>Tabela (zaglavlje i redovi) kao JSON.</summary>
    public string Table { get; set; } = "";
}

/// <summary>Jedan zadatak pomoćniku. Radi se u pozadini, da odgovor spoljnog servisa ne zadržava rad terminala.</summary>
public class AiTask : Entity
{
    public AiKind Kind { get; set; }
    public AiTaskStatus Status { get; set; }
    /// <summary>Ko je tražio; prazno za zadatke koje pokreće sam servis, i njih vide svi sa pravom na pomoćnika.</summary>
    public int? UserId { get; set; }
    public string? RequestedBy { get; set; }
    /// <summary>Prava u trenutku zahteva: pomoćnik ne vidi ništa što ne bi video onaj ko pita.</summary>
    public List<string> Permissions { get; set; } = new();
    public string Language { get; set; } = "sr";
    public string Text { get; set; } = "";
    public int? FileId { get; set; }
    public int? SubjectId { get; set; }
    public int? CompanyId { get; set; }
    /// <summary>Prethodno pitanje u istom razgovoru.</summary>
    public int? ParentId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string? Answer { get; set; }
    public string? Error { get; set; }
    /// <summary>Odgovor je sastavljen po pravilima, bez AI modela.</summary>
    public bool ByRules { get; set; }
    public string? Model { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public List<AiSource> Sources { get; set; } = new();
    /// <summary>Šta čovek treba da proveri, npr. broj kog nema u podacima.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Papir koji je dat na čitanje. Stoji odvojeno, da spisak zadataka ne vuče sadržaj fajlova.</summary>
public class AiFile : Entity
{
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

public enum AiProposalKind { Order, LateEntry, QualityTest, Credential, Note, BlockUnit, QueueOrder, LossReview, DevicePoints, SetupImport }
public enum AiProposalStatus { Open, Accepted, Rejected, Expired }

/// <summary>
/// Predlog koji čeka čoveka. Dok ga neko sa pravom na tu radnju ne prihvati, ništa se ne menja; prihvaćen predlog prolazi kroz
/// iste provere kao da je čovek sam popunio formu.
/// </summary>
public class AiProposal : Entity
{
    public int? TaskId { get; set; }
    public AiProposalKind Kind { get; set; }
    public AiProposalStatus Status { get; set; }
    public string Title { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>Predložena polja, kao JSON; posle prihvatanja ono što je stvarno upisano.</summary>
    public string Payload { get; set; } = "";
    public List<string> Findings { get; set; } = new();
    /// <summary>Čovek je pre prihvatanja nešto ispravio; iz toga se vidi koliko je pomoćnik tačan.</summary>
    public bool Edited { get; set; }
    public bool ByRules { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? Note { get; set; }
    public string? ResultType { get; set; }
    public int? ResultId { get; set; }
}

/// <summary>Primopredaja smene: tekst potpisuje onaj ko predaje, a onaj ko prima potvrđuje da ga je pročitao.</summary>
public class ShiftHandover : Entity
{
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public string Text { get; set; } = "";
    public string? GivenBy { get; set; }
    public DateTime GivenUtc { get; set; }
    public string? TakenBy { get; set; }
    public DateTime? TakenUtc { get; set; }
    public string? TakenNote { get; set; }
}
