namespace Tms.Domain;

// ---------- Oprema za održavanje ----------
/// <summary>Prvih pet vrsta upućuje na zapis koji u programu već postoji; ostale se upisuju slobodno.</summary>
public enum AssetKind { Tank, Arm, Bay, Meter, Device, Pump, Filter, Hose, Compressor, Other }
/// <summary>Mesto koje program može da zatvori za nova točenja.</summary>
public enum PlaceKind { Tank, Arm, Bay }
public class WorkPlace { public PlaceKind Kind { get; set; } public int PlaceId { get; set; } }

/// <summary>Komad opreme koji se održava: postojeći rezervoar, ruka, ostrvo, merilo ili uređaj, ili stvar koje nema drugde u programu.</summary>
public class MaintenanceAsset : Entity
{
    public string Name { get; set; } = "";
    public AssetKind Kind { get; set; }
    /// <summary>Zapis na koji se odnosi; prazno za slobodno unetu opremu.</summary>
    public int? TargetId { get; set; }
    /// <summary>Gde stoji, rečima.</summary>
    public string? Location { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public DateOnly? InstalledOn { get; set; }
    /// <summary>Šta ne može da radi bez ove opreme. Za rezervoar, ruku, ostrvo, merilo i uređaj se zna samo; ovde se bira za pumpu, filter i slično.</summary>
    public List<WorkPlace> Affects { get; set; } = new();
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Redovan pregled. Rok dolazi po prvom uslovu koji se ispuni: vreme, količina ili broj točenja; 0 = taj uslov ne važi.</summary>
public class MaintenancePlan : Entity
{
    public int AssetId { get; set; }
    public string Name { get; set; } = "";
    public int EveryDays { get; set; }
    public decimal EveryVolumeL { get; set; }
    public int EveryLoads { get; set; }
    /// <summary>Koliko dana pre roka se upozorava. Za količinu i broj točenja upozorenje ide na poslednjoj desetini.</summary>
    public int WarnDays { get; set; } = 14;
    /// <summary>Oprema je van rada dok pregled traje.</summary>
    public bool NeedsShutdown { get; set; }
    public List<string> Checklist { get; set; } = new();
    public DateTime LastDoneUtc { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}

// ---------- Radni nalozi ----------
public enum WorkOrderKind { Fault, Inspection, Repair }
public enum WorkOrderStatus { Open, InProgress, Waiting, Closed, Cancelled }
public class WorkPart { public int PartId { get; set; } public string Name { get; set; } = ""; public decimal Quantity { get; set; } public decimal UnitPrice { get; set; } }
public class WorkEntry { public DateTime AtUtc { get; set; } public string? By { get; set; } public decimal Hours { get; set; } public string? Note { get; set; } }
/// <summary>Stavka kontrolne liste; <see cref="Ok"/> je prazno dok niko nije odgovorio.</summary>
public class WorkCheck { public string Text { get; set; } = ""; public bool? Ok { get; set; } public string? Note { get; set; } }

/// <summary>Radni nalog: od prijave kvara ili roka za pregled do nalaza. Bez nalaza se ne zatvara.</summary>
public class WorkOrder : Entity
{
    public string Number { get; set; } = "";
    public WorkOrderKind Kind { get; set; }
    public WorkOrderStatus Status { get; set; }
    public int AssetId { get; set; }
    public int? PlanId { get; set; }
    /// <summary>Rok plana u trenutku kada je nalog otvoren, da se vidi da li je pregled kasnio.</summary>
    public DateOnly? PlanDueOn { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string? ReportedBy { get; set; }
    public DateTime ReportedUtc { get; set; }
    public string? AssignedTo { get; set; }
    public DateOnly? DueOn { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
    public string? ClosedBy { get; set; }
    /// <summary>Oprema je zbog ovog naloga van rada i vraća se tek kada se on zatvori.</summary>
    public bool OutOfService { get; set; }
    public DateTime? DownFromUtc { get; set; }
    public DateTime? DownToUtc { get; set; }
    public string? WaitingFor { get; set; }
    /// <summary>Šta je nađeno i urađeno; kod otkazanog naloga razlog.</summary>
    public string? Finding { get; set; }
    public List<WorkEntry> Entries { get; set; } = new();
    public List<WorkPart> Parts { get; set; } = new();
    public decimal OtherCost { get; set; }
    /// <summary>Cena sata u trenutku zatvaranja, da kasnija promena cene ne menja stare troškove.</summary>
    public decimal HourlyRate { get; set; }
    public List<WorkCheck> Checks { get; set; } = new();
    /// <summary>Upozorenje iz kog je nalog nastao i dokaz koji je tada važio.</summary>
    public string? SignalKey { get; set; }
    public List<string> Evidence { get; set; } = new();

    public bool IsOpen => Status is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.Waiting;
    public decimal Hours => Entries.Sum(e => e.Hours);
    public decimal Cost(decimal rate) => Parts.Sum(p => p.Quantity * p.UnitPrice) + Hours * (IsOpen ? rate : HourlyRate) + OtherCost;
}

/// <summary>Rezervni deo na polici. Stanje se menja samo utroškom na nalogu, prijemom ili ispravkom.</summary>
public class SparePart : Entity
{
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public string Unit { get; set; } = "";
    public decimal Stock { get; set; }
    public decimal Minimum { get; set; }
    public decimal UnitPrice { get; set; }
    public string? Shelf { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}

// ---------- Zatvaranje opreme ----------
public enum ClosureSource { WorkOrder, Permit }
/// <summary>
/// Jedno mesto zatvoreno za nova točenja, zbog jednog naloga ili jedne dozvole. Isto mesto može biti zatvoreno iz više razloga;
/// vraća se kada nestane poslednji, i to u stanje u kom je bilo pre prvog.
/// </summary>
public class EquipmentClosure : Entity
{
    public PlaceKind Kind { get; set; }
    public int PlaceId { get; set; }
    public ClosureSource Source { get; set; }
    public int SourceId { get; set; }
    public string SourceNumber { get; set; } = "";
    /// <summary>Da li je mesto bilo u radu pre prvog zatvaranja.</summary>
    public bool WasOn { get; set; }
    public DateTime ClosedUtc { get; set; }
    public DateTime? ReleasedUtc { get; set; }
}

// ---------- Upozorenja da oprema slabi ----------
/// <summary>Šta je čovek odlučio o upozorenju. Odbijeno upozorenje miruje do zadatog dana.</summary>
public class WeaknessDecision : Entity
{
    public string SignalKey { get; set; } = "";
    public bool Accepted { get; set; }
    public int? WorkOrderId { get; set; }
    public string? Reason { get; set; }
    public DateTime? QuietUntilUtc { get; set; }
    public DateTime AtUtc { get; set; }
    public string? DecidedBy { get; set; }
}

/// <summary>Cena sata i pragovi upozorenja. Pragovi su podešavanje programa, a ne granice iz standarda.</summary>
public class MaintenanceSettings : Entity
{
    public decimal HourlyRate { get; set; }
    /// <summary>Za koliko % protok mora da padne da bi se upozorilo.</summary>
    public decimal FlowDropPercent { get; set; } = 15m;
    /// <summary>Koliko poslednjih točenja se poredi sa ranijim.</summary>
    public int FlowLoads { get; set; } = 8;
    /// <summary>Koliko prekida za 30 dana je razlog za upozorenje.</summary>
    public int Interruptions { get; set; } = 3;
    /// <summary>Koliko dana sa prevelikom razlikom u 14 dana je razlog za upozorenje.</summary>
    public int BalanceDays { get; set; } = 3;
    /// <summary>Koliko kvarova iste opreme za 90 dana je razlog za upozorenje.</summary>
    public int RepeatedFaults { get; set; } = 3;
}
