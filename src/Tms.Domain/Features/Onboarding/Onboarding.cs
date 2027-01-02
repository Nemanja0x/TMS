namespace Tms.Domain;

// ---------- Postavljanje terminala ----------
/// <summary>Stavka postavljanja za koju je čovek rekao da se na ovom terminalu ne koristi. Ne računa se kao urađena, nego kao preskočena.</summary>
public class SetupSkip : Entity
{
    /// <summary>Oznaka stavke, npr. port:RailScale.</summary>
    public string Key { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? By { get; set; }
    public DateTime AtUtc { get; set; }
}

// ---------- Uporedni rad i prelazak ----------
/// <summary>Jedan red prometa iz starog sistema, uvezen iz tabele. Služi samo za poređenje; ne menja zalihe ni naloge.</summary>
public class LegacyMovement : Entity
{
    public DateOnly Day { get; set; }
    /// <summary>Broj naloga ili porudžbine, kako piše u starom sistemu.</summary>
    public string Number { get; set; } = "";
    public string? Document { get; set; }
    public TransactionDirection Direction { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public decimal QuantityL { get; set; }
    public DateTime ImportedUtc { get; set; }
}

/// <summary>Potvrda jednog uslova za prelazak na TMS. Uslov koji sam terminal dodaje ima i svoj naslov.</summary>
public class CutoverConfirmation : Entity
{
    public string Key { get; set; } = "";
    /// <summary>Popunjeno samo za uslov koji je dodao čovek.</summary>
    public string? Title { get; set; }
    public bool Confirmed { get; set; }
    public string? By { get; set; }
    public DateTime? AtUtc { get; set; }
    public string? Note { get; set; }
}

// ---------- Obuka ----------
public enum TrainingStatus { Running, Passed, Failed, Abandoned }
public class TrainingStepResult
{
    public string Key { get; set; } = "";
    public bool Done { get; set; }
    public DateTime? DoneUtc { get; set; }
    public bool HintUsed { get; set; }
}
/// <summary>Ko je radio koju vežbu i sa kojim ishodom. Podaci same vežbe (nalozi, zalihe) ne stižu u ovo skladište.</summary>
public class TrainingRun : Entity
{
    public string Exercise { get; set; } = "";
    public int UserId { get; set; }
    public string Person { get; set; } = "";
    public TrainingStatus Status { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public int Score { get; set; }
    public List<TrainingStepResult> Steps { get; set; } = new();
    /// <summary>Oznake grešaka napravljenih u vežbi.</summary>
    public List<string> Mistakes { get; set; } = new();
}
