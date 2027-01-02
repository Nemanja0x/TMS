namespace Tms.Domain;

/// <summary>Događaji o kojima servis može da obavesti nekoga van sebe.</summary>
public enum NotificationKind { ShipmentCompleted, ShipmentCancelled, VehicleCalled, StatementIssued, StatementCancelled, BalanceExceeded, MeterDue, TankAlarm, ErpFailed, BulkCompleted, DeadlineDue, DailyReport }

public enum OutboundChannel { Webhook, Email, Print }
public enum OutboundStatus { Pending, Sent, Failed, GivenUp }

/// <summary>Ko, kako i o čemu dobija obaveštenja.</summary>
public class NotificationRule : Entity
{
    public string Name { get; set; } = "";
    public OutboundChannel Channel { get; set; }
    /// <summary>Adresa na koju se šalje: URL ili jedna ili više adresa e-pošte odvojenih zarezom.</summary>
    public string Target { get; set; } = "";
    public List<NotificationKind> Kinds { get; set; } = new();
    /// <summary>Samo ono što se tiče ove kompanije, i samo njen deo naloga. Prazno: sve (za zaposlene na terminalu i njihove sisteme).</summary>
    public int? CompanyId { get; set; }
    /// <summary>Uz poruku o završenom nalogu idu i njegovi dokumenti u PDF-u (samo e-pošta).</summary>
    public bool AttachDocuments { get; set; }
    public string Language { get; set; } = "sr";
    public bool Active { get; set; } = true;
    /// <summary>Ključ kojim se potpisuje webhook; primalac po njemu zna da je poruka stigla odavde.</summary>
    [Secret] public string? Secret { get; set; }
    public bool HasSecret => !string.IsNullOrEmpty(Secret);
}

/// <summary>Štampač i vrste dokumenata koje sam dobija.</summary>
public class PrinterDevice : Entity
{
    public string Name { get; set; } = "";
    /// <summary>ipp://štampač/ipp/print ili tcp://štampač:9100 (štampač koji sam čita PDF).</summary>
    public string Address { get; set; } = "";
    /// <summary>Koje dokumente servis šalje sam; prazno: sve.</summary>
    public List<DocumentType> Types { get; set; } = new();
    public int Copies { get; set; } = 1;
    public bool Active { get; set; } = true;
}

/// <summary>Poruka ili štampa koja čeka slanje. Zapisuje se u istoj transakciji sa onim što ju je izazvalo.</summary>
public class OutboundMessage : Entity
{
    public OutboundChannel Channel { get; set; }
    public string Target { get; set; } = "";
    public int? RuleId { get; set; }
    public int? PrinterId { get; set; }
    public NotificationKind? Kind { get; set; }
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public List<int> DocumentIds { get; set; } = new();
    public int Copies { get; set; } = 1;
    public int? ShipmentId { get; set; }
    /// <summary>Oznaka po kojoj se isto upozorenje ne šalje dvaput (npr. rok jednog merila).</summary>
    public string? Once { get; set; }
    public OutboundStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public DateTime? SentUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
}
