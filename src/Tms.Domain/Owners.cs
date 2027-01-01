namespace Tms.Domain;

// ---------- Roba više vlasnika ----------
/// <summary>Kako je sublot nastao; po tome se promet razvrstava u prijem, povraćaj, prenos i poravnanje.</summary>
public enum SublotKind { Opening, Receipt, Return, Transfer, Ownership, Gain }

/// <summary>Prenos vlasništva nad robom koja ostaje u istom rezervoaru: prodaja na terminalu, pozajmica ili njeno vraćanje.</summary>
public class OwnershipTransfer : Entity
{
    public string Number { get; set; } = "";
    public int FromOwnerId { get; set; }
    public int ToOwnerId { get; set; }
    public int TankId { get; set; }
    public int MaterialId { get; set; }
    public decimal Quantity { get; set; }
    public DateTime AtUtc { get; set; }
    /// <summary>Broj ugovora ili naloga vlasnika po kome se prenos radi.</summary>
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public string? Operator { get; set; }
    /// <summary>Sa kojih sublot-ova je roba skinuta.</summary>
    public List<SublotDraw> Draws { get; set; } = new();
    public int? CreatedSublotId { get; set; }
}

// ---------- Naplata usluga ----------
/// <summary>Usluga koju terminal naplaćuje vlasniku robe. Jedinica cene zavisi od usluge.</summary>
public enum ServiceKind
{
    /// <summary>Otprema, po m3 na 15 °C.</summary>
    Throughput,
    /// <summary>Prijem, po m3 na 15 °C.</summary>
    Receipt,
    /// <summary>Skladištenje, po m3 i danu, prema stanju na kraju dana.</summary>
    Storage,
    /// <summary>Aditiviranje, po m3 goriva u koje je dodat aditiv ili marker.</summary>
    AdditiveDosing,
    /// <summary>Aditiv terminala utrošen u robu vlasnika, po litru.</summary>
    AdditiveSupply,
    /// <summary>Zadržavanje vozila od poziva do kraja utovara, po satu preko slobodnog vremena.</summary>
    Waiting,
    /// <summary>Prenos vlasništva, po prenosu; plaća onaj ko robu predaje.</summary>
    OwnershipTransfer,
    /// <summary>Stalna mesečna naknada.</summary>
    MonthlyFee,
    /// <summary>Ugovoreni najmanji mesečni promet: razlika do njega, po m3.</summary>
    MinimumThroughput,
    /// <summary>Zauzeće veza od vezivanja do isplovljenja, po satu preko slobodnog vremena.</summary>
    BerthTime
}
/// <summary>Od koje količine u periodu važi druga cena. Cena važi samo za količinu iznad praga.</summary>
public class PriceTier { public decimal From { get; set; } public decimal Price { get; set; } }
public class ServicePrice
{
    public ServiceKind Service { get; set; }
    /// <summary>Prazno: svi materijali (kod skladištenja i prometa bez aditiva i markera).</summary>
    public int? MaterialId { get; set; }
    public decimal Price { get; set; }
    /// <summary>Zadržavanje: slobodni sati po vozilu. Najmanji promet: ugovoreni m3 mesečno. Kod ostalih usluga se ne koristi.</summary>
    public decimal Allowance { get; set; }
    public List<PriceTier> Tiers { get; set; } = new();
}
/// <summary>Ugovor sa vlasnikom robe i cene usluga.</summary>
public class ServiceContract : Entity
{
    public string Number { get; set; } = "";
    public int CustomerId { get; set; }
    /// <summary>Prvi i poslednji dan važenja, po satu terminala.</summary>
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public decimal TaxPercent { get; set; }
    public bool Active { get; set; } = true;
    public string? Note { get; set; }
    public List<ServicePrice> Prices { get; set; } = new();
}
public enum StatementStatus { Issued, Cancelled }
public class StatementLine
{
    public ServiceKind Service { get; set; }
    public int? MaterialId { get; set; }
    /// <summary>Količina u jedinici usluge.</summary>
    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Od koje količine važi ova cena, kada ugovor ima više cena po količini.</summary>
    public decimal? TierFrom { get; set; }
}
/// <summary>Jedna promena stanja robe na koju se obračun oslanja; čuva se uz obračun da prilog ostane isti i kada se zapisi kasnije isprave.</summary>
public class StatementDetail
{
    public ServiceKind Service { get; set; }
    public DateTime AtUtc { get; set; }
    public int? MaterialId { get; set; }
    public string Reference { get; set; } = "";
    public decimal Quantity { get; set; }
}
/// <summary>Izdat mesečni obračun usluga, prilog uz fakturu. Posle izdavanja se ne menja, samo se poništava.</summary>
public class ServiceStatement : Entity
{
    public string Number { get; set; } = "";
    public int ContractId { get; set; }
    public string ContractNumber { get; set; } = "";
    public int CustomerId { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public string Currency { get; set; } = "";
    public StatementStatus Status { get; set; }
    public List<StatementLine> Lines { get; set; } = new();
    public List<StatementDetail> Details { get; set; } = new();
    public decimal Net { get; set; }
    public decimal TaxPercent { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public DateTime IssuedUtc { get; set; }
    public string? IssuedBy { get; set; }
    public DateTime? CancelledUtc { get; set; }
    public string? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
}

// ---------- Portal ----------
public enum LoadRequestStatus { Submitted, Accepted, Rejected, Withdrawn }
/// <summary>Zahtev kupca za utovar, poslat preko portala. Prihvaćen zahtev postaje prodajna porudžbina.</summary>
public class LoadRequest : Entity
{
    public string Number { get; set; } = "";
    public int CompanyId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public DateOnly WantedDay { get; set; }
    public string? DeliveryAddress { get; set; }
    /// <summary>Roba se uzima iz zalihe koju kupac već drži na terminalu.</summary>
    public bool FromOwnStock { get; set; }
    /// <summary>Broj porudžbine u sistemu kupca.</summary>
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public LoadRequestStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? DecidedBy { get; set; }
    public string? Reason { get; set; }
    public int? OrderId { get; set; }
}
