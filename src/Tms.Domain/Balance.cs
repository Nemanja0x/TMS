namespace Tms.Domain;

// ---------- Merila ----------
/// <summary>Merilo protoka na utakačkoj ruci ili istovarnom mestu, sa faktorom i rokom baždarenja.</summary>
public class Meter : Entity
{
    public string Name { get; set; } = "";
    public int? ArmId { get; set; }
    public string? Manufacturer { get; set; }
    public string? SerialNumber { get; set; }
    /// <summary>Faktor upisan u računar protoka: stvarna količina = pokazana × faktor.</summary>
    public decimal AppliedFactor { get; set; } = 1m;
    /// <summary>Dozvoljena greška merila, u %. Baždarenje sa većom greškom se beleži kao neuspelo.</summary>
    public decimal AllowedErrorPercent { get; set; } = 0.3m;
    /// <summary>Najveća dozvoljena razlika između probnih točenja, u %.</summary>
    public decimal AllowedSpreadPercent { get; set; } = 0.1m;
    /// <summary>Na koliko meseci se merilo baždari; 0 = bez roka.</summary>
    public int IntervalMonths { get; set; } = 12;
    /// <summary>Posle koliko litara se merilo ponovo proverava; 0 = bez ograničenja.</summary>
    public decimal IntervalVolumeL { get; set; }
    /// <summary>Koliko dana pre roka se upozorava.</summary>
    public int WarnDays { get; set; } = 30;
    /// <summary>Bez važećeg baždarenja točenje preko ovog merila nije dozvoljeno.</summary>
    public bool BlockWhenExpired { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
}
public enum CalibrationKind { Proving, Verification }
/// <summary>Jedno probno točenje: šta je pokazalo merilo, a šta etalon.</summary>
public class CalibrationRun { public decimal IndicatedL { get; set; } public decimal ReferenceL { get; set; } public decimal? FlowLpm { get; set; } public decimal? TemperatureC { get; set; } }
/// <summary>Baždarenje merila: probna točenja, izračunat faktor i rok do kog važi.</summary>
public class MeterCalibration : Entity
{
    public int MeterId { get; set; }
    public CalibrationKind Kind { get; set; }
    public DateTime AtUtc { get; set; }
    public List<CalibrationRun> Runs { get; set; } = new();
    /// <summary>Faktor upisan u računar protoka dok su probna točenja rađena.</summary>
    public decimal FactorBefore { get; set; } = 1m;
    /// <summary>Stvarna količina prema pokazanoj u probnim točenjima (1 = merilo pokazuje tačno).</summary>
    public decimal Ratio { get; set; } = 1m;
    /// <summary>Greška zatečenog merila u %: plus znači da pokazuje više nego što je prošlo.</summary>
    public decimal ErrorPercent { get; set; }
    public decimal SpreadPercent { get; set; }
    public bool Passed { get; set; }
    /// <summary>Faktor koji posle baždarenja važi u računaru protoka.</summary>
    public decimal FactorAfter { get; set; } = 1m;
    public DateOnly? ValidUntil { get; set; }
    public string? CertificateNumber { get; set; }
    public string? PerformedBy { get; set; }
    public string? Note { get; set; }
    /// <summary>Koliko je robe prošlo od prethodnog baždarenja i kolika je greška na toj količini ako je cela prošla sa zatečenom greškom.</summary>
    public decimal VolumeSinceL { get; set; }
    public decimal EffectL { get; set; }
    public string? Operator { get; set; }
}

// ---------- Dnevni bilans ----------
/// <summary>Dozvoljena dnevna razlika i očekivani gubitak. Najuže pravilo važi: za rezervoar, pa za materijal, pa opšte.</summary>
public class BalanceRule : Entity
{
    public int? TankId { get; set; }
    public int? MaterialId { get; set; }
    /// <summary>Stalni deo dozvoljene razlike, u litrima (tačnost merača nivoa).</summary>
    public decimal AllowanceL { get; set; } = 300m;
    /// <summary>Deo koji raste sa prometom, u % od količine koja je kroz rezervoar prošla tog dana.</summary>
    public decimal AllowancePercent { get; set; } = 0.2m;
    /// <summary>Očekivano isparenje mirne robe, u ‰ od stanja mesečno.</summary>
    public decimal StandingLossPermille { get; set; }
    /// <summary>Očekivano isparenje pri punjenju rezervoara, u ‰ od primljene količine.</summary>
    public decimal FillingLossPermille { get; set; }
    public string? Note { get; set; }
}
public enum LossCause
{
    /// <summary>Merilo je na poslednjem baždarenju pokazivalo drugačije nego što je prošlo.</summary>
    Meter,
    /// <summary>Pri prijemu se merilo i rezervoar nisu složili.</summary>
    Receipt,
    /// <summary>Pri prepumpavanju su izvor i odredište izmerili različito.</summary>
    Transfer,
    /// <summary>Roba je prošla, a još nije proknjižena (ili je proknjižena kasnije).</summary>
    Unposted,
    /// <summary>Očekivano isparenje.</summary>
    Evaporation,
    /// <summary>Zapremina izmerena na temperaturi robe, pa svedena na 15 °C.</summary>
    Temperature,
    /// <summary>Ostatak za koji nema objašnjenja u podacima.</summary>
    Unexplained
}
public class LossPart
{
    public LossCause Cause { get; set; }
    /// <summary>Sa predznakom razlike: minus je manjak u rezervoaru.</summary>
    public decimal Quantity { get; set; }
    /// <summary>Na šta se odnosi: merilo, nalog ili transfer.</summary>
    public string? Reference { get; set; }
}
public enum BalanceStatus { Ok, Exceeded, Reviewed, NoMeasurement }
/// <summary>
/// Zaključen dan jednog rezervoara: izmereno na početku i kraju, šta je u međuvremenu ušlo i izašlo, i kolika je razlika.
/// Dan zaključuje servis posle ponoći; posle pregleda se brojevi ne menjaju.
/// </summary>
public class DailyBalance : Entity
{
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public DateOnly Day { get; set; }
    public DateTime? OpeningUtc { get; set; }
    public DateTime? ClosingUtc { get; set; }
    public decimal? OpeningL { get; set; }
    public decimal Receipts { get; set; }
    public decimal Returns { get; set; }
    public decimal TransferIn { get; set; }
    public decimal Dispatches { get; set; }
    public decimal TransferOut { get; set; }
    public decimal? ClosingL { get; set; }
    /// <summary>Izmereno na kraju manje ono što bi po prometu trebalo da bude; minus je manjak.</summary>
    public decimal? Difference { get; set; }
    public decimal Allowed { get; set; }
    /// <summary>Knjiženo stanje na kraju dana i ukupna razlika izmerenog prema knjiženom.</summary>
    public decimal BookedL { get; set; }
    public decimal? BookDifference { get; set; }
    public decimal? OpeningTemperatureC { get; set; }
    public decimal? ClosingTemperatureC { get; set; }
    public List<LossPart> Parts { get; set; } = new();
    public BalanceStatus Status { get; set; }
    public LossCause? ReviewCause { get; set; }
    public string? ReviewNote { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedUtc { get; set; }
}
