namespace Tms.Domain;

// ---------- Kontrolne liste ----------
public enum ChecklistPurpose { Vessel, Truck }
/// <summary>Jedno pitanje. Sadržaj unosi terminal po propisu ili vodiču koji za njega važi; uz program ne stiže nijedan zaštićen tekst.</summary>
public class ChecklistQuestion
{
    public string Text { get; set; } = "";
    /// <summary>Na koliko sati se provera ponavlja dok radnja traje; 0 = samo pre početka.</summary>
    public int RepeatHours { get; set; }
}
public class ChecklistTemplate : Entity
{
    public string Name { get; set; } = "";
    public ChecklistPurpose Purpose { get; set; }
    public bool Active { get; set; } = true;
    public List<ChecklistQuestion> Questions { get; set; } = new();
}
public enum CheckAnswer { Open, Yes, No, NotApplicable }
public class ChecklistItem
{
    public int No { get; set; }
    public string Text { get; set; } = "";
    public int RepeatHours { get; set; }
    public CheckAnswer Answer { get; set; }
    public string? Note { get; set; }
    public string? By { get; set; }
    public DateTime? AtUtc { get; set; }
}

// ---------- Pretovar u većim količinama: brod i cevovod ----------
public enum BulkSource { Vessel, Pipeline }
public enum BulkStatus { InProgress, Completed, Reversed, Cancelled }
/// <summary>Po čemu se količina knjiži.</summary>
public enum BulkBasis { Tank, Meter, Manual }
/// <summary>Jedan neprekidan prijem ili otprema kroz jedan rezervoar, za brod ili cevovod. Promena rezervoara ili vlasnika je nov zapis.</summary>
public class BulkMovement : Entity
{
    public string Number { get; set; } = "";
    public BulkSource Source { get; set; }
    /// <summary>Pristajanje broda ili serija u cevovodu.</summary>
    public int SourceId { get; set; }
    /// <summary>Stavka tereta (brod); 0 kod cevovoda.</summary>
    public int Line { get; set; }
    public TransactionDirection Direction { get; set; }
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public int OwnerId { get; set; }
    /// <summary>Mešavina na granici dve serije: odlazi u drugi rezervoar i vodi se kao njegova roba.</summary>
    public bool Interface { get; set; }
    public BulkStatus Status { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public TankMeasurement? Start { get; set; }
    public TankMeasurement? End { get; set; }
    /// <summary>Promena u rezervoaru, umanjena za drugi promet kroz njega u istom vremenu.</summary>
    public decimal? TankL15 { get; set; }
    public decimal? MeterOpenL { get; set; }
    public decimal? MeterCloseL { get; set; }
    public decimal MeterFactor { get; set; } = 1m;
    public decimal? MeterL15 { get; set; }
    public string? TicketNumber { get; set; }
    public decimal? Density15 { get; set; }
    public BulkBasis Basis { get; set; }
    public decimal? BookedL15 { get; set; }
    public decimal? BookedKg { get; set; }
    public int? TransactionId { get; set; }
    public string? Note { get; set; }
    public string? Operator { get; set; }
}

// ---------- Pristan ----------
public class Berth : Entity
{
    public string Name { get; set; } = "";
    public decimal MaxLengthM { get; set; }
    public decimal MaxDraftM { get; set; }
    public decimal MaxDeadweightT { get; set; }
    /// <summary>Roba za koju vez ima ruke ili creva; prazno: sva.</summary>
    public List<int> MaterialIds { get; set; } = new();
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}
public enum VesselKind { Seagoing, Barge }
public class Vessel : Entity
{
    public string Name { get; set; } = "";
    /// <summary>IMO broj (morski brod) ili evropski broj (rečni).</summary>
    public string? RegistrationNumber { get; set; }
    public VesselKind Kind { get; set; }
    public string? Flag { get; set; }
    public decimal LengthM { get; set; }
    public decimal DraftM { get; set; }
    public decimal DeadweightT { get; set; }
    /// <summary>Do kada važi pregled broda koji terminal traži.</summary>
    public DateOnly? InspectionValidUntil { get; set; }
    public bool Blocked { get; set; }
    public string? BlockReason { get; set; }
}
public enum VesselCallStatus { Announced, Accepted, Berthed, Completed, Departed, Cancelled }
public class VesselCargo
{
    public int Line { get; set; }
    public TransactionDirection Direction { get; set; }
    public int MaterialId { get; set; }
    public int OwnerId { get; set; }
    public decimal NominatedL15 { get; set; }
    public string? BillOfLading { get; set; }
    public decimal? BillL15 { get; set; }
    public decimal? BillKg { get; set; }
    /// <summary>Količina na brodu pre i posle pretovara, po merama broda.</summary>
    public decimal? ShipBeforeL15 { get; set; }
    public decimal? ShipAfterL15 { get; set; }
    public bool Closed { get; set; }
}
public enum StoppageParty { Terminal, Vessel, Weather, Other }
public class Stoppage
{
    public DateTime FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public StoppageParty Party { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>Koliki deo zastoja ulazi u vreme stajanja (ugovor): 100 = sve, 50 = pola, 0 = ništa.</summary>
    public decimal CountsPercent { get; set; } = 100;
}
/// <summary>Jedno pristajanje broda, od najave do isplovljenja.</summary>
public class VesselCall : Entity
{
    public string Number { get; set; } = "";
    public int VesselId { get; set; }
    public int? BerthId { get; set; }
    public VesselCallStatus Status { get; set; }
    public string? Voyage { get; set; }
    public string? Agent { get; set; }
    public DateTime EtaUtc { get; set; }
    /// <summary>Koliko se očekuje da vez bude zauzet.</summary>
    public decimal PlannedHours { get; set; } = 24;
    public List<VesselCargo> Cargo { get; set; } = new();
    public List<ChecklistItem> Checklist { get; set; } = new();
    public List<Stoppage> Stoppages { get; set; } = new();
    /// <summary>Obaveštenje o spremnosti broda (NOR).</summary>
    public DateTime? ReadyUtc { get; set; }
    public DateTime? BerthedUtc { get; set; }
    public DateTime? HosesOnUtc { get; set; }
    public DateTime? HosesOffUtc { get; set; }
    public DateTime? DepartedUtc { get; set; }
    // Ugovoreno vreme stajanja
    public decimal AllowedHours { get; set; }
    /// <summary>Posle koliko sati od obaveštenja o spremnosti vreme počinje da teče, ako brod pre toga nije vezan.</summary>
    public decimal NoticeHours { get; set; } = 6;
    public decimal DemurragePerDay { get; set; }
    public decimal DespatchPerDay { get; set; }
    /// <summary>Kada ugovoreno vreme istekne, zastoji se više ne odbijaju, osim onih koje je napravio brod.</summary>
    public bool OnceOnDemurrage { get; set; } = true;
    public string? Note { get; set; }
}

// ---------- Cevovod ----------
public class Pipeline : Entity
{
    public string Name { get; set; } = "";
    public int? OperatorId { get; set; }
    /// <summary>Uobičajen protok, m3/h; iz njega se računa raspored.</summary>
    public decimal RateM3h { get; set; }
    /// <summary>Dozvoljena razlika između našeg merenja i listića prevoznika, u %.</summary>
    public decimal AllowedPercent { get; set; } = 0.2m;
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}
public enum BatchStatus { Planned, InProgress, Completed, Cancelled }
/// <summary>Serija: neprekidna količina iste robe istog vlasnika koja stiže ili odlazi cevovodom.</summary>
public class PipelineBatch : Entity
{
    public string Number { get; set; } = "";
    public int PipelineId { get; set; }
    /// <summary>Oznaka serije kod prevoznika.</summary>
    public string? CarrierNumber { get; set; }
    public int Sequence { get; set; }
    public TransactionDirection Direction { get; set; }
    public int MaterialId { get; set; }
    public int OwnerId { get; set; }
    public decimal NominatedL15 { get; set; }
    public int? TankId { get; set; }
    public DateTime PlannedUtc { get; set; }
    public BatchStatus Status { get; set; }
    /// <summary>Količina po listiću prevoznika.</summary>
    public decimal? CarrierL15 { get; set; }
    public string? CarrierTicket { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public string? Note { get; set; }
}
