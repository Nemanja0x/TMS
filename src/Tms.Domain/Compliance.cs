namespace Tms.Domain;

// ---------- Dozvole, obuke i ispravnost ----------
public enum CredentialSubject { Driver, TransportUnit, Carrier }
/// <summary>Šta terminal traži od vozača, vozila ili prevoznika: obuka, dozvola, pregled, osiguranje. Spisak unosi terminal po propisima svoje zemlje.</summary>
public class CredentialType : Entity
{
    public string Name { get; set; } = "";
    public CredentialSubject Subject { get; set; }
    /// <summary>Za koje vrste vozila važi; prazno: za sve.</summary>
    public List<TransportUnitKind> UnitKinds { get; set; } = new();
    /// <summary>Traži se samo kada je na nalogu ova roba; prazno: uvek.</summary>
    public List<MaterialGroup> Groups { get; set; } = new();
    /// <summary>Bez važećeg zapisa nema ulaska; inače je samo upozorenje.</summary>
    public bool Blocking { get; set; } = true;
    public int WarnDays { get; set; } = 30;
    /// <summary>Uobičajeno trajanje u mesecima; 0 = rok se unosi svaki put.</summary>
    public int ValidMonths { get; set; }
    public bool Active { get; set; } = true;
}
public class Credential : Entity
{
    public int TypeId { get; set; }
    public int SubjectId { get; set; }
    public string? Number { get; set; }
    public string? IssuedBy { get; set; }
    public DateOnly? IssuedOn { get; set; }
    /// <summary>Prazno: ne ističe.</summary>
    public DateOnly? ValidUntil { get; set; }
    public bool Revoked { get; set; }
    public string? Note { get; set; }
}
/// <summary>Pregled cisterne pre pretakanja, po kontrolnoj listi terminala.</summary>
public class TruckCheck : Entity
{
    public int ShipmentId { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public List<ChecklistItem> Items { get; set; } = new();
}

// ---------- Akciza ----------
public enum ExciseStatus { Draft, Accepted, Received, Cancelled }
/// <summary>Dokument koji prati robu u odloženom plaćanju akcize. Oznaku daje nadležni organ.</summary>
public class ExciseDocument : Entity
{
    public string Number { get; set; } = "";
    public TransactionDirection Direction { get; set; }
    public int ShipmentId { get; set; }
    public int PartnerId { get; set; }
    public int? ProductId { get; set; }
    public int? MaterialId { get; set; }
    public decimal QuantityL15 { get; set; }
    public decimal MassKg { get; set; }
    public string? FiscalCode { get; set; }
    public string? ConsignorNumber { get; set; }
    public string? ConsigneeNumber { get; set; }
    /// <summary>Oznaka koju je dodelio nadležni organ (npr. ARC).</summary>
    public string? OfficialNumber { get; set; }
    public ExciseStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    /// <summary>Kod prijema: do kada se šalje izveštaj o prijemu.</summary>
    public DateOnly? ReportDue { get; set; }
    public DateTime? ReportedUtc { get; set; }
    public decimal? ReceivedL15 { get; set; }
    public string? Note { get; set; }
}
/// <summary>Poreska oznaka i stopa za proizvod od zadatog dana. Stope unosi terminal.</summary>
public class ExciseRate : Entity
{
    public int ProductId { get; set; }
    public string FiscalCode { get; set; } = "";
    /// <summary>Iznos za 1000 jedinica (jedinicu određuje paket zemlje).</summary>
    public decimal RatePer1000 { get; set; }
    public DateOnly ValidFrom { get; set; }
}

// ---------- Poreklo biogoriva ----------
public enum BioKind { None, Fame, Hvo, Ethanol, Etbe, Other }
/// <summary>Primljena potvrda o održivosti: koliko biogoriva pokriva, od čega je i sa kolikom emisijom.</summary>
public class BioLot : Entity
{
    public string Number { get; set; } = "";
    public DateOnly ReceivedOn { get; set; }
    public BioKind Kind { get; set; }
    public int OwnerId { get; set; }
    public int? SupplierId { get; set; }
    public string Feedstock { get; set; } = "";
    public string? Country { get; set; }
    public string? Scheme { get; set; }
    public decimal QuantityL15 { get; set; }
    public decimal MjPerL { get; set; }
    public decimal GhgGPerMj { get; set; }
    /// <summary>Sirovina koja se pri obračunu udela računa dvostruko.</summary>
    public bool DoubleCounting { get; set; }
    public bool Revoked { get; set; }
    public string? Note { get; set; }
}
public class BioClaimPart { public int LotId { get; set; } public decimal QuantityL15 { get; set; } }
/// <summary>Izdata potvrda kupcu: koliko biogoriva u isporukama pokrivaju koje primljene potvrde.</summary>
public class BioClaim : Entity
{
    public string Number { get; set; } = "";
    public DateOnly Day { get; set; }
    public BioKind Kind { get; set; }
    public int OwnerId { get; set; }
    public int PartnerId { get; set; }
    public decimal QuantityL15 { get; set; }
    public List<BioClaimPart> Parts { get; set; } = new();
    public decimal GhgGPerMj { get; set; }
    public decimal EnergyMj { get; set; }
    public bool Cancelled { get; set; }
    public int? DocumentId { get; set; }
    public string? Note { get; set; }
}
