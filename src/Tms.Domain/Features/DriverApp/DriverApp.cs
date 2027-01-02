namespace Tms.Domain;

// ---------- Vozač na telefonu ----------
/// <summary>
/// Veza kojom vozač na svom telefonu otvara stranu o svojoj vožnji. Sam token se ne čuva: u bazi je samo njegov otisak, a token se vidi jednom, pri pravljenju.
/// Važi samo za vozača i vozilo za koje je napravljena: kada se na nalogu promene, prestaje da radi.
/// </summary>
public class DriverLink : Entity
{
    public int? ShipmentId { get; set; }
    public int? AppointmentId { get; set; }
    public int? DriverId { get; set; }
    public int? VehicleId { get; set; }
    [Secret] public string TokenHash { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    [SystemMaintained] public DateTime? LastUsedUtc { get; set; }
}

/// <summary>Podešavanja strane za vozača (jedan red).</summary>
public class DriverAppSettings : Entity
{
    /// <summary>Adresa na kojoj vozač otvara stranu, npr. https://terminal.example. Bez nje se na dokumente ne stavlja QR kod.</summary>
    public string? PublicUrl { get; set; }
    /// <summary>Koliko sati veza važi posle termina, odnosno od pravljenja kada termina nema.</summary>
    public int LinkHours { get; set; } = 24;
    /// <summary>Vozač sme da uđe u red sa telefona. Isključeno: prijavljuje se karticom u čekaonici, gde se vidi da je stigao.</summary>
    public bool CheckInFromPhone { get; set; }
    public string? SafetyText { get; set; }
    public string? SafetyTextEn { get; set; }
    /// <summary>Raste kada se tekst promeni, pa ranija potvrda više ne važi.</summary>
    [SystemMaintained] public int SafetyVersion { get; set; }
}

/// <summary>Vozač je potvrdio da je pročitao bezbednosno obaveštenje.</summary>
public class SafetyAcknowledgement : Entity
{
    public int ShipmentId { get; set; }
    public int? DriverId { get; set; }
    public int SafetyVersion { get; set; }
    /// <summary>Otisak prikazanog teksta (SHA-256).</summary>
    public string TextHash { get; set; } = "";
    public string Language { get; set; } = "";
    public DateTime AtUtc { get; set; }
}

// ---------- Dokument: pečat za proveru i potpis na ekranu ----------
/// <summary>Zapis uz izdat dokument: oznaka iz QR koda i otisak sadržaja u trenutku izdavanja.</summary>
public class DocumentSeal : Entity
{
    public string Code { get; set; } = "";
    public int DocumentId { get; set; }
    public int ShipmentId { get; set; }
    public string ContentHash { get; set; } = "";
    public DateTime IssuedUtc { get; set; }
}
/// <summary>Potpis prstom na ekranu. Nije kvalifikovani elektronski potpis.</summary>
public class DocumentSignature : Entity
{
    public int DocumentId { get; set; }
    public int ShipmentId { get; set; }
    public string DocumentTitle { get; set; } = "";
    public string SignerName { get; set; } = "";
    public int? SignerId { get; set; }
    /// <summary>Crtež potpisa: SVG putanja (samo M i L) u polju 600 × 200.</summary>
    public string Drawing { get; set; } = "";
    /// <summary>Otisak sadržaja koji je potpisan (SHA-256).</summary>
    public string ContentHash { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public bool PinChecked { get; set; }
}

// ---------- Raspored robe po komorama ----------
/// <summary>Mesto komore na vozilu, za osovinsko opterećenje.</summary>
public class CompartmentPosition { public int CompartmentNo { get; set; } public decimal CenterM { get; set; } }
/// <summary>
/// Granice punjenja i mase za jednu transportnu jedinicu. Sve unosi korisnik iz papira vozila; prazno polje znači da se to ne proverava.
/// Položaji se mere od iste tačke (npr. od prednjeg oslonca), u metrima.
/// </summary>
public class TankerLoadLimit : Entity
{
    public int UnitId { get; set; }
    public decimal? MaxFillPercent { get; set; }
    /// <summary>Opseg u kome komora ne sme da bude delimično puna.</summary>
    public decimal? NoFillFromPercent { get; set; }
    public decimal? NoFillToPercent { get; set; }
    /// <summary>Temperatura robe po kojoj se računa zauzeta zapremina.</summary>
    public decimal? LoadTemperatureC { get; set; }
    public decimal? FrontPositionM { get; set; }
    public decimal? RearPositionM { get; set; }
    public decimal? FrontEmptyKg { get; set; }
    public decimal? RearEmptyKg { get; set; }
    public decimal? FrontMaxKg { get; set; }
    public decimal? RearMaxKg { get; set; }
    public List<CompartmentPosition> Positions { get; set; } = new();
    public string? Note { get; set; }
}
public enum CargoBanKind { AfterInCompartment, SameVehicle }
/// <summary>Zabrana mešanja robe. Unosi je korisnik iz pravila svog terminala.</summary>
public class CargoMixBan : Entity
{
    public CargoBanKind Kind { get; set; }
    public int FirstProductId { get; set; }
    public int SecondProductId { get; set; }
    /// <summary>Za istu komoru: dozvoljeno je ako je komora u međuvremenu oprana.</summary>
    public bool AllowedAfterCleaning { get; set; } = true;
    public string? Reason { get; set; }
}

// ---------- Rad bez posade ----------
/// <summary>Kada terminal radi bez operatera i šta tada sme. Nov plan je isključen dok ga neko ne uključi.</summary>
public class UnattendedPlan : Entity
{
    public string Name { get; set; } = "";
    public bool Active { get; set; }
    public List<DayOfWeek> Days { get; set; } = new();
    /// <summary>Minuti od ponoći, po vremenu terminala. Kraj pre početka znači da rad prelazi u naredni dan.</summary>
    public int StartMinute { get; set; } = 22 * 60;
    public int EndMinute { get; set; } = 6 * 60;
    /// <summary>Koliko minuta pre kraja prestaju nova odobravanja.</summary>
    public int StopBeforeEndMinutes { get; set; } = 30;
    /// <summary>Dozvoljeni proizvodi i prevoznici; prazno: nijedan, pa bez izbora nema rada bez posade.</summary>
    public List<int> ProductIds { get; set; } = new();
    public List<int> CarrierIds { get; set; } = new();
    public decimal MaxQuantityL15 { get; set; }
    public bool RequireAppointment { get; set; } = true;
    public bool RequirePin { get; set; } = true;
    public bool RequireSafety { get; set; } = true;
    public bool RequireTruckCheck { get; set; } = true;
    public string DutyName { get; set; } = "";
    public string DutyPhone { get; set; } = "";
    public string? EscalationName { get; set; }
    public string? EscalationPhone { get; set; }
    /// <summary>Koliko minuta dežurni ima da preuzme upozorenje pre nego što ono ide dalje.</summary>
    public int EscalateAfterMinutes { get; set; } = 15;
    /// <summary>Posle koliko minuta vozilo na ostrvu bez završenog utovara traži dežurnog.</summary>
    public int StuckMinutes { get; set; } = 60;
    /// <summary>Ručna obustava: nova odobravanja stoje dok se ne skine.</summary>
    [SystemMaintained] public DateTime? StoppedUtc { get; set; }
    [SystemMaintained] public string? StopReason { get; set; }
    /// <summary>Operater je na terminalu do ovog trenutka, pa pravila za rad bez posade ne važe.</summary>
    [SystemMaintained] public DateTime? CrewUntilUtc { get; set; }
}
/// <summary>Upozorenje dok terminal radi bez posade: prvo dežurnom, a ako ga ne preuzme, dalje.</summary>
public class UnattendedAlert : Entity
{
    public int PlanId { get; set; }
    public int? ShipmentId { get; set; }
    public string Code { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime RaisedUtc { get; set; }
    public DateTime? EscalatedUtc { get; set; }
    public DateTime? TakenUtc { get; set; }
    public string? TakenBy { get; set; }
}
