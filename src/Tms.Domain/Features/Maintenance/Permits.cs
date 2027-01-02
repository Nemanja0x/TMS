namespace Tms.Domain;

// ---------- Dozvole za rad ----------
public enum WorkPermitKind { General, HotWork, ConfinedSpace, Height, Isolation, Excavation }
/// <summary>Suspended: rad je prekinut, a mesto ostaje zatvoreno dok se ne nastavi ili dozvola ne zatvori.</summary>
public enum WorkPermitStatus { Requested, Approved, Active, Suspended, Closed, Rejected, Cancelled }

/// <summary>Granica za jedan gas. Unosi je terminal po svojim propisima; program ne zna nijednu unapred.</summary>
public class GasLimit { public string Gas { get; set; } = ""; public string Unit { get; set; } = ""; public decimal? Min { get; set; } public decimal? Max { get; set; } }

/// <summary>Vrsta dozvole: mere koje moraju biti potvrđene, merenje gasa i isključenja.</summary>
public class WorkPermitType : Entity
{
    public string Name { get; set; } = "";
    public WorkPermitKind Kind { get; set; }
    public List<string> Measures { get; set; } = new();
    public bool GasRequired { get; set; }
    public List<GasLimit> GasLimits { get; set; } = new();
    /// <summary>Posle koliko minuta merenje mora da se ponovi; 0 = dovoljno je jedno pre početka.</summary>
    public int GasRepeatMinutes { get; set; }
    public bool IsolationRequired { get; set; }
    /// <summary>Najduže trajanje dozvole u satima, sa produženjima; 0 = bez ograničenja.</summary>
    public int MaxHours { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}

public class PermitMeasure { public string Text { get; set; } = ""; public DateTime? DoneUtc { get; set; } public string? DoneBy { get; set; } }
/// <summary>Jedna izmerena vrednost. Granica se prepisuje iz vrste dozvole, da se kasnije vidi po čemu je ocenjena.</summary>
public class GasReading
{
    public DateTime AtUtc { get; set; }
    public string Gas { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Value { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public bool Ok { get; set; }
    public string? Instrument { get; set; }
    public string? By { get; set; }
}
/// <summary>Tačka isključenja energije: šta je isključeno, kako i čijim katancem, i ko je potvrdio da je vraćeno.</summary>
public class IsolationPoint
{
    public string Point { get; set; } = "";
    public string? Method { get; set; }
    public string? LockNumber { get; set; }
    public DateTime? IsolatedUtc { get; set; }
    public string? IsolatedBy { get; set; }
    public DateTime? RestoredUtc { get; set; }
    public string? RestoredBy { get; set; }
}
/// <summary>Šta se sa dozvolom desilo: odobrenje, početak, prekid, produženje, zatvaranje.</summary>
public class PermitEvent { public DateTime AtUtc { get; set; } public WorkPermitStatus Status { get; set; } public string? By { get; set; } public string? Note { get; set; } public DateTime? ValidToUtc { get; set; } }

/// <summary>
/// Dozvola za rad. Beleži ko je šta tražio, odobrio, izmerio i isključio. Ona ne zamenjuje zaštitu u automatici i ne komanduje opremom:
/// program samo ne odobrava nova točenja na mestima koja su dozvolom zatvorena.
/// </summary>
public class WorkPermit : Entity
{
    public string Number { get; set; } = "";
    public int TypeId { get; set; }
    public WorkPermitStatus Status { get; set; }
    public int? WorkOrderId { get; set; }
    public string Work { get; set; } = "";
    /// <summary>Gde se radi, rečima.</summary>
    public string Location { get; set; } = "";
    /// <summary>Mesta koja su zatvorena za nova točenja dok dozvola traje.</summary>
    public List<WorkPlace> Places { get; set; } = new();
    /// <summary>Ko izvodi radove i ko je od izvođača odgovoran na licu mesta.</summary>
    public string? Contractor { get; set; }
    public string? Responsible { get; set; }
    public DateTime ValidFromUtc { get; set; }
    public DateTime ValidToUtc { get; set; }
    public int? RequestedByUserId { get; set; }
    public string? RequestedBy { get; set; }
    public DateTime RequestedUtc { get; set; }
    /// <summary>Ko je poslednji menjao zahtev: ni on ne sme da ga odobri.</summary>
    public int? EditedByUserId { get; set; }
    public string? EditedBy { get; set; }
    public int? ApprovedByUserId { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    /// <summary>Zašto je dozvola odobrena iako se na istom mestu radi još nešto.</summary>
    public string? ConflictNote { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
    public List<PermitMeasure> Measures { get; set; } = new();
    public List<GasReading> Gas { get; set; } = new();
    public List<IsolationPoint> Isolations { get; set; } = new();
    public List<PermitEvent> Events { get; set; } = new();
    public string? Note { get; set; }

    public bool IsOpen => Status is WorkPermitStatus.Requested or WorkPermitStatus.Approved or WorkPermitStatus.Active or WorkPermitStatus.Suspended;
}
