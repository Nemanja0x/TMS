namespace Tms.Domain;

// ---------- Nadzor rezervoara i alarmi ----------
/// <summary>Šta alarm javlja. Granice nivoa idu od kritične naniže.</summary>
public enum TankAlarmKind { Critical, HighHigh, High, Low, LowLow, TempHigh, TempLow, RiseFast, FallFast, UnexpectedMove, MeasurementLost, MeasurementFrozen }
public enum AlarmPriority { Critical, High, Medium, Low }

/// <summary>
/// Granice jednog rezervoara. Unosi ih korisnik; servis ne predlaže vrednosti iz standarda. Prazna granica se ne prati.
/// Ove granice služe za upozorenje. Zaštita od prepunjavanja je u automatici.
/// </summary>
public class TankLimits : Entity
{
    public int TankId { get; set; }
    public decimal? LowLowL { get; set; }
    public decimal? LowL { get; set; }
    public decimal? HighL { get; set; }
    public decimal? HighHighL { get; set; }
    public decimal? CriticalL { get; set; }
    /// <summary>Kritičan nivo u milimetrima; važi uz kritičnu zapreminu ili umesto nje.</summary>
    public decimal? CriticalLevelMm { get; set; }
    public decimal? TempMinC { get; set; }
    public decimal? TempMaxC { get; set; }
    public decimal? MaxRiseLph { get; set; }
    public decimal? MaxFallLph { get; set; }
    /// <summary>Koliko količina mora da se vrati preko granice da bi alarm prestao.</summary>
    public decimal HysteresisL { get; set; }
    /// <summary>Koliko dugo stanje mora da traje pre nego što alarm nastane ili prestane. Kritična granica se javlja odmah.</summary>
    public int DelaySeconds { get; set; } = 30;
    /// <summary>Prag za neočekivano kretanje; prazno: opšti prag iz podešavanja.</summary>
    public decimal? IdleThresholdL { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}

public class AlarmPriorityRule { public TankAlarmKind Kind { get; set; } public AlarmPriority Priority { get; set; } }

/// <summary>Opšta podešavanja nadzora; jedan zapis.</summary>
public class TankWatchSettings : Entity
{
    /// <summary>Na koliko sekundi se čitaju merači.</summary>
    public int SampleSeconds { get; set; } = 15;
    /// <summary>Posle koliko minuta bez merenja nastaje alarm, a prikazana vrednost više ne važi.</summary>
    public int StaleMinutes { get; set; } = 5;
    /// <summary>Iz koliko poslednjih minuta se računa protok.</summary>
    public int FlowMinutes { get; set; } = 5;
    /// <summary>Protok ispod ovoga je šum merača; rezervoar se vodi kao miran.</summary>
    public decimal MinFlowLph { get; set; } = 1_000;
    /// <summary>Koliko litara sme da se promeni rezervoar koji miruje.</summary>
    public decimal IdleThresholdL { get; set; } = 1_000;
    /// <summary>U kom vremenu se ta promena sabira, u satima.</summary>
    public int IdleHours { get; set; } = 12;
    /// <summary>Koliko minuta posle operacije se čeka da se roba smiri.</summary>
    public int SettleMinutes { get; set; } = 15;
    /// <summary>Posle koliko minuta iste vrednosti tokom operacije se merenje smatra zamrznutim; 0 = ne proverava se.</summary>
    public int FrozenMinutes { get; set; } = 15;
    /// <summary>Isto za rezervoar koji miruje, u satima; 0 = ne proverava se (mnogi merači u miru zaista daju istu vrednost).</summary>
    public int FrozenIdleHours { get; set; }
    public int MaxShelveHours { get; set; } = 12;
    /// <summary>Više od ovoliko novih alarma u zadatom vremenu je poplava: šalje se jedno zbirno obaveštenje.</summary>
    public int FloodCount { get; set; } = 10;
    public int FloodMinutes { get; set; } = 10;
    /// <summary>Posle koliko minuta bez potvrde se šalje još jedno obaveštenje; 0 = ne šalje se.</summary>
    public int RemindMinutes { get; set; } = 15;
    /// <summary>Alarmi ovog prioriteta i viši šalju se kao obaveštenje.</summary>
    public AlarmPriority NotifyFrom { get; set; } = AlarmPriority.High;
    /// <summary>TMS ne odobrava nova točenja u rezervoar i iz rezervoara u kritičnom stanju. Ne zamenjuje zaštitu u automatici.</summary>
    public bool BlockCritical { get; set; }
    public int TestWarnDays { get; set; } = 30;
    /// <summary>Prioriteti koji se razlikuju od podrazumevanih.</summary>
    public List<AlarmPriorityRule> Priorities { get; set; } = new();
}

/// <summary>Jedan alarm, od nastanka do prestanka i potvrde. Ne briše se.</summary>
public class TankAlarm : Entity
{
    public int TankId { get; set; }
    public TankAlarmKind Kind { get; set; }
    public AlarmPriority Priority { get; set; }
    public DateTime RaisedUtc { get; set; }
    /// <summary>Vrednost pri nastanku i granica koju je prešla, u jedinici <see cref="Unit"/>.</summary>
    public decimal Value { get; set; }
    public decimal Limit { get; set; }
    public string Unit { get; set; } = "L";
    public DateTime? ClearedUtc { get; set; }
    public DateTime? AckUtc { get; set; }
    public string? AckBy { get; set; }
    public string? AckNote { get; set; }
    public DateTime? ShelvedUtc { get; set; }
    public DateTime? ShelvedUntilUtc { get; set; }
    public string? ShelvedBy { get; set; }
    public string? ShelveReason { get; set; }
    /// <summary>Koliko puta se vratio dok još nije bio potvrđen. Alarm koji treperi ostaje jedan zapis.</summary>
    public int Repeats { get; set; }
    /// <summary>Operacija koja je tada tekla kroz rezervoar, kada je ima.</summary>
    public string? Operation { get; set; }
    public TransactionDirection? OperationDirection { get; set; }
    /// <summary>Promena je nastala odjednom, između dva merenja.</summary>
    public bool Sudden { get; set; }
    /// <summary>Šta servis javlja kada merenja nema.</summary>
    public string? Detail { get; set; }
    public bool Active => ClearedUtc is null;
}

public enum OverfillTestResult { Passed, Failed }
/// <summary>Zapis o probi zaštite od prepunjavanja. Probu radi čovek na opremi; TMS čuva zapis i pamti rok.</summary>
public class OverfillTest : Entity
{
    public int TankId { get; set; }
    public DateOnly DoneOn { get; set; }
    public string DoneBy { get; set; } = "";
    public OverfillTestResult Result { get; set; }
    public DateOnly? NextDue { get; set; }
    /// <summary>Šta je probano (davač, ventil, sirena).</summary>
    public string? Device { get; set; }
    public string? Note { get; set; }
}
