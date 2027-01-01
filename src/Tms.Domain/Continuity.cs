namespace Tms.Domain;

/// <summary>Naknadno unet utovar koji je obavljen dok servis ili automatika nisu radili, po papirnom listiću.</summary>
public class LateEntry : Entity
{
    public int ShipmentId { get; set; }
    public string PaperNumber { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
    public decimal QuantityL15 { get; set; }
    public DateTime EnteredUtc { get; set; }
    public string? EnteredBy { get; set; }
    /// <summary>Šta bi servis tada zaustavio: dozvola, kvalitet robe i slično. Roba je već otišla, pa se samo beleži.</summary>
    public List<string> Findings { get; set; } = new();
}

/// <summary>Na terminalu: poruka koja čeka da je centar preuzme. Briše se tek posle njegove potvrde i isteka roka čuvanja.</summary>
public class CenterMessage : Entity
{
    /// <summary>Jedinstvena oznaka; po njoj centar prepoznaje poruku koju je već primio.</summary>
    public string Key { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}
/// <summary>Na terminalu: nalog primljen iz centra i šta je od njega bilo, da se isti ne uvozi dvaput.</summary>
public class CenterInbox : Entity
{
    public string OrderKey { get; set; } = "";
    public bool Ok { get; set; }
    public string? Result { get; set; }
    public DateTime AtUtc { get; set; }
    public bool Reported { get; set; }
}

public class CenterTank { public string Name { get; set; } = ""; public string? Material { get; set; } public decimal VolumeL { get; set; } public decimal CapacityL { get; set; } }
/// <summary>U centru: terminal i njegovo poslednje javljeno stanje.</summary>
public class CenterSite : Entity
{
    /// <summary>Oznaka terminala; ista kao naziv ključa kojim se javlja.</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime? LastSeenUtc { get; set; }
    public int OpenShipments { get; set; }
    public int InQueue { get; set; }
    public int LoadsToday { get; set; }
    public decimal LoadedTodayL15 { get; set; }
    public List<CenterTank> Tanks { get; set; } = new();
}
/// <summary>U centru: jedna stavka otpreme ili prijema sa terminala.</summary>
public class CenterLoad : Entity
{
    public string MessageKey { get; set; } = "";
    public string Site { get; set; } = "";
    public string Shipment { get; set; } = "";
    public string? ExternalId { get; set; }
    public TransactionDirection Direction { get; set; }
    public string? Vehicle { get; set; }
    public string? Partner { get; set; }
    public string? Goods { get; set; }
    public decimal QuantityL15 { get; set; }
    public decimal MassKg { get; set; }
    public DateTime CompletedUtc { get; set; }
}
public enum CenterOrderStatus { Waiting, Accepted, Refused }
/// <summary>U centru: nalog za utovar namenjen terminalu; čeka dok se terminal ne javi i ne potvrdi ga.</summary>
public class CenterOrder : Entity
{
    public string Key { get; set; } = "";
    public string Site { get; set; } = "";
    public string ShipmentNumber { get; set; } = "";
    public string Payload { get; set; } = "";
    public CenterOrderStatus Status { get; set; }
    public string? Result { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? AnsweredUtc { get; set; }
}
