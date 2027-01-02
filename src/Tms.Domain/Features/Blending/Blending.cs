namespace Tms.Domain;

// ---------- Podešavanja i pravila koja unosi terminal ----------
/// <summary>Podešavanja mešanja i robe. Nijedna granica nije upisana unapred; prazno znači da se ne ocenjuje.</summary>
public class BlendSettings : Entity
{
    /// <summary>Nalog i promenu kvaliteta odobrava neko drugi, a ne onaj ko ih je napravio.</summary>
    public bool SeparateApprover { get; set; }
    /// <summary>Utovar u komoru traži poznat prethodni teret i spojivost sa novom robom.</summary>
    public bool PreviousCargoCheck { get; set; }
    /// <summary>Mešanje na liniji: dozvoljeno odstupanje udela sastojka, u procentnim poenima.</summary>
    public decimal? LineShareTolerance { get; set; }
    /// <summary>Mešanje na liniji: dozvoljeno odstupanje aditiva, u % zadate količine.</summary>
    public decimal? AdditiveTolerancePercent { get; set; }
}

/// <summary>Kako se osobina računa u mešavini. Približno znači da račun služi samo za orijentaciju i ne ulazi u proveru granica.</summary>
public enum BlendRuleKind { Volume, Mass, Index, Approximate }
public class BlendIndexPoint { public decimal Value { get; set; } public decimal Index { get; set; } }
/// <summary>Pravilo mešanja za jednu osobinu. Indeks je tabela koju unosi korisnik: indeksi se mešaju po zapremini, a vrednost se iz tabele čita nazad.</summary>
public class BlendPropertyRule : Entity
{
    public string Property { get; set; } = "";
    public BlendRuleKind Kind { get; set; }
    public List<BlendIndexPoint> Points { get; set; } = new();
    /// <summary>Odakle je pravilo ili tabela.</summary>
    public string? Source { get; set; }
}

public class BlendFormulaPart { public int MaterialId { get; set; } public decimal? MinPercent { get; set; } public decimal? MaxPercent { get; set; } }
/// <summary>Šta sme da uđe u neku robu i u kom udelu. Ista roba sme uvek.</summary>
public class BlendFormula : Entity
{
    public int MaterialId { get; set; }
    public List<BlendFormulaPart> Parts { get; set; } = new();
    public string? Note { get; set; }
}

// ---------- Nalog za mešanje ----------
public enum BlendStatus { Draft, Approved, InProgress, Mixing, AwaitingSample, Released, Cancelled }
public class BlendComponent
{
    public int Line { get; set; }
    public int SourceTankId { get; set; }
    public int MaterialId { get; set; }
    /// <summary>Čija se roba uzima; vlasništvo se prenosi u mešavinu.</summary>
    public int OwnerId { get; set; }
    public decimal PlannedL15 { get; set; }
    public decimal? ActualL15 { get; set; }
    public DateTime? BookedUtc { get; set; }
    public string? BookedBy { get; set; }
    /// <summary>Transferi kojima je količina proknjižena, po jedan za svaki sublot.</summary>
    public List<int> TransferIds { get; set; } = new();
}
/// <summary>Izračunata osobina u trenutku odobrenja. Nije rezultat laboratorije.</summary>
public class BlendEstimate { public string Property { get; set; } = ""; public decimal? Value { get; set; } public bool Approximate { get; set; } }
public class BlendOrder : Entity
{
    public string Number { get; set; } = "";
    public BlendStatus Status { get; set; }
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public List<BlendComponent> Components { get; set; } = new();
    /// <summary>Koliko mešanje treba da traje, u minutima; unosi terminal.</summary>
    public int MixingMinutes { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? ApprovedBy { get; set; }
    /// <summary>Zašto je odobreno iako provera ima primedbe.</summary>
    public string? ApprovalReason { get; set; }
    public List<BlendEstimate> Estimates { get; set; } = new();
    public DateTime? StartedUtc { get; set; }
    public DateTime? PumpedUtc { get; set; }
    public DateTime? MixedUtc { get; set; }
    public DateTime? ReleasedUtc { get; set; }
    public int? TestId { get; set; }
    public decimal? MeasuredStartL { get; set; }
    public decimal? MeasuredEndL { get; set; }
    public DateTime? CancelledUtc { get; set; }
    public string? CancelReason { get; set; }
}

// ---------- Promena kvaliteta i povratak u preradu ----------
/// <summary>Downgrade: roba se od sada vodi kao drugi materijal. Rework: neispravna roba ide u drugi rezervoar na doradu.</summary>
public enum ConversionKind { Downgrade, Rework }
public enum ConversionStatus { Requested, Booked, Rejected, Reversed }
public class GoodsConversion : Entity
{
    public string Number { get; set; } = "";
    public ConversionKind Kind { get; set; }
    public ConversionStatus Status { get; set; }
    public int SourceTankId { get; set; }
    public int SourceMaterialId { get; set; }
    /// <summary>Isti rezervoar: ceo sadržaj menja vrstu robe na mestu.</summary>
    public int TargetTankId { get; set; }
    public int TargetMaterialId { get; set; }
    /// <summary>Čija roba; prazno samo kada ceo rezervoar menja vrstu.</summary>
    public int? OwnerId { get; set; }
    public decimal QuantityL15 { get; set; }
    public string Reason { get; set; } = "";
    public int? TestId { get; set; }
    /// <summary>Iz odredišnog rezervoara se ne toči dok nov uzorak ne bude pušten.</summary>
    public bool SampleRequired { get; set; } = true;
    public DateTime RequestedUtc { get; set; }
    public string? RequestedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }
    public List<int> TransferIds { get; set; } = new();
    /// <summary>Ruke sa kojih je rezervoar skinut jer je promenio robu.</summary>
    public List<int> ReleasedArmIds { get; set; } = new();
}

// ---------- Promena robe u rezervoaru i prethodni teret cisterne ----------
public enum CompatibilityVerdict { Allowed, AfterCleaning, Forbidden }
public enum CompatibilityScope { Both, Tank, Compartment }
/// <summary>Šta sme posle čega. Matricu unosi terminal; par koji nije upisan nije dozvoljen sam po sebi.</summary>
public class CompatibilityRule : Entity
{
    public int PreviousMaterialId { get; set; }
    public int NextMaterialId { get; set; }
    public CompatibilityScope Scope { get; set; }
    public CompatibilityVerdict Verdict { get; set; }
    public List<string> Steps { get; set; } = new();
    public string? Note { get; set; }
}
public enum ChangeoverStatus { Open, Done, Cancelled }
public class ChangeoverStep { public string Text { get; set; } = ""; public DateTime? DoneUtc { get; set; } public string? DoneBy { get; set; } }
public class TankChangeover : Entity
{
    public string Number { get; set; } = "";
    public ChangeoverStatus Status { get; set; }
    public int TankId { get; set; }
    public int FromMaterialId { get; set; }
    public int ToMaterialId { get; set; }
    public CompatibilityVerdict? Verdict { get; set; }
    public bool WasInService { get; set; }
    public List<ChangeoverStep> Steps { get; set; } = new();
    public string? CertificateNumber { get; set; }
    public string? CertificateBy { get; set; }
    public DateOnly? CertificateDate { get; set; }
    public string? Reason { get; set; }
    public DateTime StartedUtc { get; set; }
    public string? StartedBy { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string? FinishedBy { get; set; }
}
/// <summary>Izjava o prethodnom teretu ili čišćenju jedne komore, kada to terminal ne zna iz svojih naloga.</summary>
public class CargoDeclaration : Entity
{
    public int UnitId { get; set; }
    public int CompartmentNo { get; set; }
    public int? MaterialId { get; set; }
    /// <summary>Naziv tereta koji nije u matičnim podacima.</summary>
    public string? Cargo { get; set; }
    public DateTime? UnloadedUtc { get; set; }
    public string? CleaningCertificate { get; set; }
    public DateTime? CleanedUtc { get; set; }
    public DateTime AtUtc { get; set; }
    public string? DeclaredBy { get; set; }
}

// ---------- Osobine robe i stanje rezervoara ----------
/// <summary>Osobine robe za hemikalije i tečni gas. Sve vrednosti unosi terminal iz bezbednosnog lista i svojih uputstava.</summary>
public class GoodsProfile : Entity
{
    public int MaterialId { get; set; }
    public string? UnNumber { get; set; }
    public string? HazardClass { get; set; }
    public string? PackingGroup { get; set; }
    public decimal? MinTemperatureC { get; set; }
    public decimal? MaxTemperatureC { get; set; }
    public bool HeatingRequired { get; set; }
    public bool NitrogenRequired { get; set; }
    public decimal? MinPressureBar { get; set; }
    public decimal? MaxPressureBar { get; set; }
    /// <summary>Najveće zauzeće rezervoara u %; kod tečnog gasa mora ostati prostor za širenje.</summary>
    public decimal? MaxFillPercent { get; set; }
    /// <summary>Cena za 1000 L na 15 °C za poređenje mešavina; nije prodajna cena.</summary>
    public decimal? PricePer1000 { get; set; }
    /// <summary>U koju robu se ova spušta kada ne može da se popravi.</summary>
    public int? DowngradeToMaterialId { get; set; }
    public string? Note { get; set; }
}
/// <summary>Zapis o stanju rezervoara koji merač ne šalje: pritisak, azot, grejanje. Samo podatak; ništa se iz njega ne preračunava u količinu.</summary>
public class TankConditionReading : Entity
{
    public int TankId { get; set; }
    public DateTime AtUtc { get; set; }
    public decimal? PressureBar { get; set; }
    public decimal? TemperatureC { get; set; }
    public decimal? FillPercent { get; set; }
    public bool? NitrogenOn { get; set; }
    public bool? HeatingOn { get; set; }
    public string? Operator { get; set; }
    public string? Note { get; set; }
}

// ---------- Mešanje na liniji ----------
public class LinePart { public int MaterialId { get; set; } public decimal MeasuredL { get; set; } }
/// <summary>Količine po sastojku za jedno točenje, prepisane sa računara protoka. Merni listić koji stiže sam nosi samo zbir.</summary>
public class LineReading : Entity
{
    public int TransactionId { get; set; }
    public List<LinePart> Parts { get; set; } = new();
    public DateTime AtUtc { get; set; }
    public string? EnteredBy { get; set; }
    public string? Note { get; set; }
}

// ---------- Isparenja ----------
/// <summary>Koeficijenti za procenu isparenja jedne robe. Unosi ih terminal i navodi odakle su.</summary>
public class VapourFactor : Entity
{
    public int MaterialId { get; set; }
    public decimal LoadingGPerM3 { get; set; }
    public decimal ReceiptGPerM3 { get; set; }
    /// <summary>Stajanje, grama na dan po rezervoaru sa tom robom.</summary>
    public decimal StandingGPerDay { get; set; }
    /// <summary>Koliki deo para pri pretakanju vrati jedinica kada radi, %.</summary>
    public decimal RecoveryPercent { get; set; }
    public string Source { get; set; } = "";
}
public enum VapourUnitState { Running, Stopped, Fault }
/// <summary>Rad jedinice za vraćanje para u jednom razmaku vremena.</summary>
public class VapourRun : Entity
{
    public string Unit { get; set; } = "";
    public VapourUnitState State { get; set; }
    public DateTime FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    /// <summary>Vraćena tečnost u litrima, ako se meri. Ne knjiži se na zalihe.</summary>
    public decimal? RecoveredL { get; set; }
    public string? Note { get; set; }
    public string? Operator { get; set; }
}
