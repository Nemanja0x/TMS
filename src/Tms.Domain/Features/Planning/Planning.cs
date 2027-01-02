namespace Tms.Domain;

// ---------- Planiranje unapred ----------
/// <summary>Pretpostavke na kojima plan počiva. Početne vrednosti su primeri; svaki terminal upisuje svoje.</summary>
public class PlanningSettings : Entity
{
    /// <summary>Koliko dana unapred se računa.</summary>
    public int HorizonDays { get; set; } = 21;
    /// <summary>Koliko dana istorije otpreme ulazi u prognozu.</summary>
    public int HistoryDays { get; set; } = 365;
    public int RecalculateMinutes { get; set; } = 60;
    /// <summary>Sigurnosna zaliha u danima prosečne otpreme, za robu kojoj količina nije posebno zadata.</summary>
    public int SafetyDays { get; set; } = 3;
    /// <summary>Koliko dana otpreme treba da pokrije predložena porudžbina.</summary>
    public int CoverDays { get; set; } = 14;
    /// <summary>Koliko minuta vozilo zauzima ostrvo.</summary>
    public int ServiceMinutes { get; set; } = 45;
    /// <summary>Koliko sati traje pretakanje kompozicije kada na nalogu nema planiranog kraja.</summary>
    public decimal RailHours { get; set; } = 8;
    /// <summary>Protok pri prepumpavanju iz rezervoara u rezervoar, m3/h.</summary>
    public decimal TransferM3h { get; set; } = 200;
    /// <summary>Koliko ljudi radi na pretakalištu u jednom danu; bez toga nema saveta o broju ljudi.</summary>
    public int? PeoplePerDay { get; set; }
    /// <summary>Koliko vozila jedan čovek opsluži za dan.</summary>
    public int? VehiclesPerPerson { get; set; }
}

/// <summary>Kako se jedna roba nabavlja. Rok isporuke unosi korisnik; bez njega se ne računa do kada treba naručiti.</summary>
public class PlanningSupplyRule : Entity
{
    public int MaterialId { get; set; }
    public int? LeadDays { get; set; }
    /// <summary>Najmanja količina koja uvek treba da ostane; prazno: dani iz podešavanja puta prosečna otprema.</summary>
    public decimal? SafetyStockL { get; set; }
    /// <summary>Količina se naručuje u umnošku ove (npr. jedna kompozicija).</summary>
    public decimal? LotL { get; set; }
    public string? Note { get; set; }
}

public class PlanningDemandLine { public int MaterialId { get; set; } public decimal QuantityL { get; set; } }
/// <summary>Otprema kamionima i vagonima za jedan dan, po robi. Čuva se zbir, da prognoza ne čita godinu dana transakcija pri svakom računu.</summary>
public class PlanningDemandDay : Entity
{
    public DateOnly Day { get; set; }
    public int Vehicles { get; set; }
    public List<PlanningDemandLine> Lines { get; set; } = new();
    /// <summary>Dan nije izračunat iz transakcija ovog servisa (probni podaci ili istorija iz starog sistema), pa se ne prepisuje.</summary>
    public bool External { get; set; }
}

public class PlanningForecastMade
{
    public DateOnly MadeOn { get; set; }
    public decimal ExpectedL { get; set; }
    public decimal LowL { get; set; }
    public decimal HighL { get; set; }
    /// <summary>Proba unazad: prognoza nije napravljena tog dana, nego naknadno, samo iz podataka koji su tada postojali.</summary>
    public bool Trial { get; set; }
}
/// <summary>Sve prognoze za jednu robu i jedan dan, i ono što je zaista otpremljeno.</summary>
public class PlanningForecastDay : Entity
{
    public int MaterialId { get; set; }
    public DateOnly Day { get; set; }
    public decimal? ActualL { get; set; }
    public List<PlanningForecastMade> Made { get; set; } = new();
}

/// <summary>Poslednji izračunat plan. Ekran čita ovaj zapis i ništa ne računa.</summary>
public class PlanningRun : Entity
{
    public DateTime ComputedUtc { get; set; }
    public DateOnly Day { get; set; }
    public string Payload { get; set; } = "";
}

public enum PlanTaskKind { Transfer, Appointment, BatchOrder, People, Purchase, Advice }
public enum PlanTaskStatus { Open, Accepted, Rejected }
/// <summary>Jedna stavka plana dana. Šta se menja određuju polja ispod teksta, ne sam tekst.</summary>
public class PlanTask
{
    /// <summary>Po čemu se stavka prepoznaje kada se plan ponovo izračuna.</summary>
    public string Key { get; set; } = "";
    public PlanTaskKind Kind { get; set; }
    public PlanTaskStatus Status { get; set; }
    /// <summary>Do kada radnja ima smisla.</summary>
    public DateTime DueUtc { get; set; }
    public string Text { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Saving { get; set; } = "";
    public string Route { get; set; } = "";
    public int? FromTankId { get; set; }
    public int? ToTankId { get; set; }
    public int? SublotId { get; set; }
    public decimal? QuantityL { get; set; }
    public int? AppointmentId { get; set; }
    public int? ScheduleId { get; set; }
    public DateTime? SlotUtc { get; set; }
    public int? BatchId { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? Note { get; set; }
    /// <summary>Broj zapisa koji je prihvatanjem nastao (transfer, termin).</summary>
    public string? Result { get; set; }
}
public class PlanningDayPlan : Entity
{
    public DateOnly Day { get; set; }
    public DateTime ComputedUtc { get; set; }
    public List<PlanTask> Tasks { get; set; } = new();
}
