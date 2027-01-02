using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record DriverLinkView(int Id, int Version, int? ShipmentId, int? AppointmentId, DateTime CreatedUtc, string? CreatedBy, DateTime ExpiresUtc, DateTime? LastUsedUtc);
/// <summary>Jedan red za dispečera: nalog ili termin, i veza ako postoji.</summary>
public record DriverTripRow(int? ShipmentId, int? AppointmentId, string? Number, string? Type, string Vehicle, string Carrier, string? Driver, string? Status, DateTime? StartUtc, DriverLinkView? Link, bool SafetyConfirmed, string Check);
/// <summary>Otvorena veza: nalog i termin na koje se odnosi.</summary>
public record DriverTrip(DriverLink Link, Shipment? Shipment, Appointment? Appointment);

/// <summary>Veze za vozače: pravljenje, opoziv i otvaranje. Token se ne upisuje ni u bazu ni u dnevnik.</summary>
public class DriverLinkService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly SignInThrottle _throttle; private readonly Audit _audit;
    public DriverLinkService(ITmsStore store, Journal journal, Directory dir, Records records, SignInThrottle throttle, Audit audit) { _store = store; _journal = journal; _dir = dir; _records = records; _throttle = throttle; _audit = audit; }

    public DriverAppSettings Settings() => _store.Set<DriverAppSettings>().OrderBy(s => s.Id).FirstOrDefault() ?? new DriverAppSettings();
    public DriverAppSettings Save(DriverAppSettings input)
    {
        input.PublicUrl = string.IsNullOrWhiteSpace(input.PublicUrl) ? null : input.PublicUrl.Trim().TrimEnd('/');
        if (input.PublicUrl is { } url && (url.Length > 120 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Query.Length > 0 || uri.Fragment.Length > 0)) throw new TmsException("Adresa strane za vozača mora biti oblika https://terminal.example, bez dodatka iza znaka ? ili #.");
        if (input.LinkHours is < 1 or > 720) throw new TmsException("Veza za vozača može važiti od 1 do 720 sati.");
        input.SafetyText = Text(input.SafetyText); input.SafetyTextEn = Text(input.SafetyTextEn);
        if (input.SafetyText is null && input.SafetyTextEn is not null) throw new TmsException("Unesite i osnovni tekst bezbednosnog obaveštenja.");
        var old = _store.Set<DriverAppSettings>().OrderBy(s => s.Id).FirstOrDefault(); input.Id = old?.Id ?? 0;
        input.SafetyVersion = input.SafetyText is null ? 0 : old is null || old.SafetyText != input.SafetyText || old.SafetyTextEn != input.SafetyTextEn ? Math.Max(old?.SafetyVersion ?? 0, _store.Set<SafetyAcknowledgement>().Select(a => (int?)a.SafetyVersion).Max() ?? 0) + 1 : old.SafetyVersion;
        return _records.Save(input);
        static string? Text(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim().Length > 4000 ? throw new TmsException("Bezbednosno obaveštenje može imati najviše 4000 znakova.") : t.Trim();
    }

    /// <summary>Nova veza opoziva raniju za isti nalog ili termin. Token se vraća samo ovde.</summary>
    public (DriverLink Link, string Token) Create(int? shipmentId, int? appointmentId, int? hours = null)
    {
        var s = shipmentId is { } sid ? _store.Get<Shipment>(sid) : null; var a = appointmentId is { } aid ? _store.Get<Appointment>(aid) : null;
        if (s is null && a is null) throw new TmsException("Veza za vozača se pravi za nalog ili za termin.");
        s ??= _store.Find<Shipment>(a!.ShipmentId);
        if (a is not null && s is not null && a.ShipmentId != s.Id) throw new TmsException("Termin i nalog nisu povezani.");
        if (a is { Status: AppointmentStatus.Cancelled }) throw TmsException.Conflict("Termin je otkazan, pa se veza za vozača ne pravi.");
        if (s is not null && (s.Type is not (ShipmentType.TruckLoading or ShipmentType.TruckReceipt) || s.Status is ShipmentStatus.Cancelled or ShipmentStatus.Processed)) throw TmsException.Conflict("Veza za vozača se pravi samo za otvoren nalog za kamion.");
        if (hours is < 1 or > 720) throw new TmsException("Veza za vozača može važiti od 1 do 720 sati.");
        a ??= AppointmentOf(s!.Id);
        foreach (var old in Live().Where(l => s is not null && l.ShipmentId == s.Id || a is not null && l.AppointmentId == a.Id).ToList()) old.RevokedUtc = _journal.Now;
        var from = a is not null && a.EndUtc > _journal.Now ? a.EndUtc : _journal.Now; var token = DriverSecrets.NewToken();
        var link = _store.Add(new DriverLink { ShipmentId = s?.Id, AppointmentId = a?.Id, DriverId = s?.DriverId, VehicleId = s?.VehicleId ?? a?.VehicleId, TokenHash = DriverSecrets.Hash(token), CreatedUtc = _journal.Now, CreatedBy = _journal.Operator, ExpiresUtc = from.AddHours(hours ?? Settings().LinkHours) });
        _audit.Created(link); _journal.Write(LogCategory.Operator, $"Napravljena veza za vozača: {s?.Number ?? a!.Number}.", s?.Id);
        return (link, token);
    }
    public void Revoke(int id, int version)
    {
        var l = _store.Get<DriverLink>(id); Concurrency.Check(l, version); if (l.RevokedUtc is not null) return;
        l.RevokedUtc = _journal.Now; _journal.Write(LogCategory.Operator, $"Opozvana veza za vozača: {_store.Find<Shipment>(l.ShipmentId)?.Number ?? _store.Find<Appointment>(l.AppointmentId)?.Number}.", l.ShipmentId);
    }
    private List<DriverLink> Live() { var now = _journal.Now; return _store.Set<DriverLink>().Where(l => l.RevokedUtc == null && l.ExpiresUtc > now).ToList(); }
    public Appointment? AppointmentOf(int shipmentId) => _store.Set<Appointment>().Where(a => a.ShipmentId == shipmentId && a.Status != AppointmentStatus.Cancelled).OrderByDescending(a => a.Id).FirstOrDefault();

    /// <summary>Otvara vezu po tokenu. Nepoznat token se broji po adresi; poruka je ista za nepoznat, istekao i opozvan.</summary>
    public DriverTrip Open(string? token, string? address)
    {
        var who = "vozac:" + address; _throttle.Check(who);
        var hash = string.IsNullOrWhiteSpace(token) || token.Length > 100 ? null : DriverSecrets.Hash(token.Trim()); var link = hash is null ? null : _store.Set<DriverLink>().FirstOrDefault(l => l.TokenHash == hash);
        if (link is null) { _throttle.Failed(who); throw Refused(); }
        if (link.RevokedUtc is not null || link.ExpiresUtc <= _journal.Now) throw Refused();
        var a = _store.Find<Appointment>(link.AppointmentId); var s = _store.Find<Shipment>(link.ShipmentId ?? a?.ShipmentId); a ??= s is null ? null : AppointmentOf(s.Id);
        // Drugi vozač ili drugo vozilo na nalogu: stara veza ne sme da pokaže tuđu vožnju.
        if (s is null && a is null || s is null && a!.Status == AppointmentStatus.Cancelled || s is not null && (link.ShipmentId is not null && s.DriverId != link.DriverId || s.VehicleId != link.VehicleId) || s is null && a!.VehicleId != link.VehicleId) throw Refused();
        if (link.LastUsedUtc is null || _journal.Now - link.LastUsedUtc > TimeSpan.FromMinutes(5)) link.LastUsedUtc = _journal.Now;
        return new(link, s, a);
        static TmsException Refused() => new("Veza nije važeća ili joj je istekao rok. Zatražite novu od dispečera.", 401);
    }

    public List<DriverTripRow> Rows()
    {
        var now = _journal.Now; var live = Live(); var version = Settings().SafetyVersion; var from = now.AddHours(-12); var rows = new List<DriverTripRow>();
        var open = _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.TruckReceipt) && s.Status != ShipmentStatus.Cancelled && s.Status != ShipmentStatus.Processed).OrderByDescending(s => s.Id).Take(300).ToList();
        var appointments = _store.Set<Appointment>().Where(a => a.Status != AppointmentStatus.Cancelled && a.EndUtc >= from).OrderBy(a => a.StartUtc).ToList(); var ids = open.Select(s => s.Id).ToList();
        var read = _store.Set<SafetyAcknowledgement>().Where(a => ids.Contains(a.ShipmentId)).ToList(); var checks = _store.Set<TruckCheck>().Where(c => ids.Contains(c.ShipmentId)).OrderByDescending(c => c.Id).ToList();
        foreach (var s in open)
        {
            var a = appointments.FirstOrDefault(x => x.ShipmentId == s.Id); var check = checks.FirstOrDefault(c => c.ShipmentId == s.Id);
            rows.Add(new(s.Id, a?.Id, s.Number, s.Type.ToString(), _dir.Registration(s), _dir.Name<Company>(s.CarrierId), _store.Find<Person>(s.DriverId)?.FullName, s.Status.ToString(), a?.StartUtc, View(live.FirstOrDefault(l => l.ShipmentId == s.Id || a is not null && l.AppointmentId == a.Id)),
                version > 0 && read.Any(r => r.ShipmentId == s.Id && r.SafetyVersion == version && r.DriverId == s.DriverId), check is null ? "None" : check.Items.All(i => i.Answer is CheckAnswer.Yes or CheckAnswer.NotApplicable) ? "Done" : "Open"));
        }
        rows.AddRange(appointments.Where(a => a.ShipmentId is null).Select(a => new DriverTripRow(null, a.Id, a.Number, null, string.Join(" / ", _dir.UnitsOf(a.VehicleId).Select(u => u.RegistrationNumber)), _dir.Name<Company>(a.CarrierId), null, null, a.StartUtc, View(live.FirstOrDefault(l => l.AppointmentId == a.Id)), false, "None")));
        return rows.OrderBy(r => r.StartUtc ?? DateTime.MaxValue).ToList();
        static DriverLinkView? View(DriverLink? l) => l is null ? null : new(l.Id, l.Version, l.ShipmentId, l.AppointmentId, l.CreatedUtc, l.CreatedBy, l.ExpiresUtc, l.LastUsedUtc);
    }
}

public record TripAppointment(string From, string To, string Status);
public record TripPermit(string Type, string Name, CredentialState State, DateOnly? ValidUntil, bool Blocking);
public record TripQueue(int Number, QueueStatus Status, int Ahead, int? WaitMinutes, string? Bay, string? Reason);
public record TripCargo(int Compartment, string Product, decimal QuantityL15, decimal LoadedL15, string Status, string Customer, string? Address);
public record TripSafety(int Version, string Text, string? ConfirmedAt);
public record TripQuestion(int No, string Text, CheckAnswer Answer, string? Note);
public record TripCheck(string Name, List<TripQuestion> Items);
public record TripFile(int Id, string Title, bool CanSign, string? SignedAt);
public record TripDuty(string Name, string Phone);
public record TripView(string Terminal, string? Number, string? Type, string? Status, string Vehicle, string Carrier, string? Driver, bool PinRequired, string LinkUntil, TripAppointment? Appointment, List<TripPermit> Permits, List<string> Problems,
    TripQueue? Queue, bool CanCheckIn, List<TripCargo> Cargo, TripSafety? Safety, TripCheck? Check, bool CheckAvailable, bool CheckRequired, List<TripFile> Documents, TripDuty? Duty);
public record TripAnswer(List<string> Lines);
public record SignRequest(string? Pin, string? ContentHash, List<List<int>>? Strokes);

/// <summary>Strana vozača: sve što vidi i radi odnosi se samo na vožnju iz njegove veze. Svaka radnja traži PIN, ako ga vozač ima.</summary>
public class DriverTripService
{
    public const int DrawingWidth = 600, DrawingHeight = 200;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly CredentialService _credentials;
    private readonly QueueService _queue; private readonly DriverLinkService _links; private readonly UnattendedService _unattended; private readonly IOperatorContext _operator;
    public DriverTripService(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, CredentialService credentials, QueueService queue, DriverLinkService links, UnattendedService unattended, IOperatorContext op)
    { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _credentials = credentials; _queue = queue; _links = links; _unattended = unattended; _operator = op; }

    private string Local(DateTime utc) => _terminal.ToLocal(utc).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
    private static bool Editable(Shipment s) => s.Status is not (ShipmentStatus.Processed or ShipmentStatus.Cancelled);
    private string? SafetyText(string language) { var s = _links.Settings(); return language == "en" ? s.SafetyTextEn ?? s.SafetyText : s.SafetyText; }
    private bool HasChecklist => _store.Set<ChecklistTemplate>().Where(t => t.Active).ToList().Any(t => t.Purpose == ChecklistPurpose.Truck);

    public TripView View(DriverTrip trip, string language)
    {
        var (link, s, a) = trip; var settings = _links.Settings(); var driver = _store.Find<Person>(s?.DriverId); var entry = s is null ? null : _queue.OpenEntryFor(s.Id);
        var confirmed = s is null || settings.SafetyVersion == 0 ? null : Confirmed(s, settings.SafetyVersion); var check = s is null ? null : _credentials.Check(s.Id);
        var mayEnter = s is { Type: ShipmentType.TruckLoading, Status: ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded } && entry is null;
        return new(_terminal.Current().Name, s?.Number ?? a?.Number, s?.Type.ToString(), s?.Status.ToString(), s is not null ? _dir.Registration(s) : string.Join(" / ", _dir.UnitsOf(a!.VehicleId).Select(u => u.RegistrationNumber)), _dir.Name<Company>(s?.CarrierId ?? a?.CarrierId), driver?.FullName, driver?.HasPin == true, Local(link.ExpiresUtc),
            a is null ? null : new(Local(a.StartUtc), Local(a.EndUtc), a.Status.ToString()), s is null ? new() : _credentials.For(s).OrderByDescending(v => v.State).Select(v => new TripPermit(v.Type, v.Name, v.State, v.ValidUntil, v.Blocking)).ToList(), s is null || !mayEnter ? new() : _credentials.Problems(s),
            entry is null ? null : Queue(entry), mayEnter && settings.CheckInFromPhone, s is null ? new() : Cargo(s), SafetyText(language) is { } text && s is not null ? new(settings.SafetyVersion, text, confirmed is null ? null : Local(confirmed.AtUtc)) : null,
            check is null ? null : new(check.Name, check.Items.Select(i => new TripQuestion(i.No, i.Text, i.Answer, i.Note)).ToList()), s is not null && Editable(s) && HasChecklist, _terminal.Current().TruckCheckRequired, s is null ? new() : Files(s),
            _unattended.Current() is { } u ? new(u.Plan.DutyName, u.Plan.DutyPhone) : null);
    }
    private SafetyAcknowledgement? Confirmed(Shipment s, int version) => _store.Set<SafetyAcknowledgement>().FirstOrDefault(x => x.ShipmentId == s.Id && x.SafetyVersion == version && x.DriverId == s.DriverId);
    private List<TripCargo> Cargo(Shipment s) => s.Originals().OrderBy(x => x.CompartmentNo).ThenBy(x => x.Number).Select(x => new TripCargo(x.CompartmentNo, x.ProductId is not null ? _dir.Name<Product>(x.ProductId) : _dir.Name<Material>(x.MaterialId), x.OrderedQuantity, x.LoadedQuantity,
        (x.ControlNumber is { } c ? s.Segments.FirstOrDefault(y => y.Number == c) ?? x : x).Status.ToString(), _dir.Name<Company>(x.PartnerId), _store.Find<Order>(x.OrderId)?.DeliveryAddress)).ToList();

    private TripQueue Queue(QueueEntry entry)
    {
        if (entry.Status != QueueStatus.Waiting) return new(entry.QueueNumber, entry.Status, 0, null, entry.BayId is null ? null : _dir.Name<Bay>(entry.BayId), null);
        var open = _queue.Open(); var waiting = open.Where(e => e.Status == QueueStatus.Waiting).OrderBy(e => e.Rank).ToList(); var arms = _store.Set<Arm>().ToList();
        // Procena bez modela: isti obračun kao za predlog redosleda, sa uobičajenim protokom i vremenom za prilaz i papire.
        double Minutes(Shipment s) => ProposalService.FixedMinutes + (double)(s.Loadable().Where(x => x.Status != SegmentStatus.Done).Sum(x => Math.Max(0, x.OrderedQuantity - x.LoadedQuantity)) / ProposalService.DefaultFlowLpm);
        var bays = _store.Set<Bay>().Where(b => b.QueueEnabled && b.Kind == BayKind.TruckLoading).OrderBy(b => b.Id).ToList(); var now = _journal.Now;
        var places = bays.Select(b =>
        {
            var busy = open.Where(e => e.BayId == b.Id && !e.SlotReleased && e.Status != QueueStatus.Waiting).Select(e => Math.Max(3, Minutes(_store.Get<Shipment>(e.ShipmentId)))).ToList();
            return new QueueBay(b.Id, busy.Concat(Enumerable.Repeat(0d, Math.Max(0, b.MaxVehicles - busy.Count))).ToList());
        }).ToList();
        var jobs = waiting.Select(e =>
        {
            var s = _store.Get<Shipment>(e.ShipmentId); var (top, bottom) = _queue.FillOptions(s);
            var can = bays.Where(b => QueueAllocator.Choose(s, new[] { new BayLoad(new Bay { Id = b.Id, Name = b.Name, Kind = b.Kind, QueueEnabled = true, MaxVehicles = int.MaxValue }, arms.Where(x => x.BayId == b.Id).ToList(), 0, 0) }, top, bottom, out _) is not null).Select(b => b.Id).ToList();
            return new QueueJob(e.Id, e.Priority, (now - e.EnteredUtc).TotalMinutes, Minutes(s), false, can);
        }).ToList();
        // Kada red ili pravila stoje, procena bi bila izmišljena.
        int? wait = !_queue.Settings().Running || _unattended.Refusal(_store.Get<Shipment>(entry.ShipmentId)) is not null ? null : QueuePlanner.Simulate(jobs, places).TryGetValue(entry.Id, out var m) ? (int)Math.Ceiling(m) : null;
        return new(entry.QueueNumber, entry.Status, waiting.FindIndex(e => e.Id == entry.Id), wait, null, entry.WaitingReason);
    }

    // ---------- Radnje ----------
    /// <summary>Provera PIN-a (sa istom blokadom kao u čekaonici) i potpis u dnevniku: radi vozač, a ne operater koji je možda prijavljen u istom pregledaču.</summary>
    private Shipment Act(DriverTrip trip, string? pin)
    {
        var s = trip.Shipment ?? throw TmsException.Conflict("Nalog još nije napravljen; radnje su moguće kada ga dispečer poveže sa terminom."); var driver = _store.Find<Person>(s.DriverId);
        _operator.Name = $"Vozač {driver?.FullName ?? "-"} (telefon)"; _operator.UserId = null; _operator.Permissions.Clear();
        if (driver is { HasPin: true }) _queue.CheckPin(driver, pin);
        return s;
    }
    public async Task CheckInAsync(DriverTrip trip, string? pin, CancellationToken ct = default)
    {
        if (!_links.Settings().CheckInFromPhone) throw TmsException.Conflict("Prijava sa telefona nije uključena; prijavite se karticom u čekaonici.");
        var s = Act(trip, pin); await _queue.ConfirmAsync(s.Id, pin, null, ct);
    }
    public void ConfirmSafety(DriverTrip trip, string? pin, int version, string language)
    {
        var s = Act(trip, pin); var settings = _links.Settings(); if (!Editable(s)) throw TmsException.Conflict("Vožnja je završena.");
        if (settings.SafetyVersion == 0 || version != settings.SafetyVersion) throw TmsException.Conflict("Bezbednosno obaveštenje je promenjeno; pročitajte ga ponovo.");
        if (Confirmed(s, version) is not null) return;
        _store.Add(new SafetyAcknowledgement { ShipmentId = s.Id, DriverId = s.DriverId, SafetyVersion = version, TextHash = DriverSecrets.Hash(SafetyText(language)!), Language = language, AtUtc = _journal.Now });
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: vozač je potvrdio bezbednosno obaveštenje (izdanje {version}).", s.Id);
    }
    public void StartCheck(DriverTrip trip, string? pin) { var s = Act(trip, pin); if (_credentials.Check(s.Id) is null) _credentials.StartCheck(s.Id, null); }
    public void AnswerCheck(DriverTrip trip, string? pin, int no, CheckAnswerInput input)
    {
        var s = Act(trip, pin); if (!Editable(s)) throw TmsException.Conflict("Vožnja je završena.");
        if (input.Note?.Length > 500) throw new TmsException("Napomena može imati najviše 500 znakova.");
        // Kada je operater upisao da nešto nije u redu, vozač to ne može sam da promeni.
        if (_credentials.Check(s.Id)?.Items.FirstOrDefault(i => i.No == no) is { Answer: CheckAnswer.No } item && item.By != _operator.Name) throw TmsException.Conflict("Operater je na ovo pitanje odgovorio sa 'ne'; samo on može da promeni odgovor.");
        _credentials.Answer(s.Id, no, input);
    }

    // ---------- Dokumenti ----------
    private List<TripFile> Files(Shipment s)
    {
        if (s.Status is not (ShipmentStatus.Loaded or ShipmentStatus.PartiallyLoaded or ShipmentStatus.Processed)) return new();
        var signed = _store.Set<DocumentSignature>().Where(x => x.ShipmentId == s.Id).ToList();
        return _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type != DocumentType.LoadingPlan).OrderBy(d => d.Id).ToList()
            .Select(d => new TripFile(d.Id, d.Title, d.AttachmentId is null, d.AttachmentId is null && signed.FirstOrDefault(x => x.DocumentId == d.Id && x.ContentHash == DriverSecrets.Hash(d.Html)) is { } x ? Local(x.AtUtc) : null)).ToList();
    }
    public Document File(DriverTrip trip, int id) => trip.Shipment is { } s && Files(s).Any(f => f.Id == id) ? _store.Get<Document>(id) : throw TmsException.NotFound("Dokument");
    public DocumentSignature Sign(DriverTrip trip, int id, SignRequest r)
    {
        var d = File(trip, id); if (d.AttachmentId is not null) throw new TmsException("Priložen fajl se ne potpisuje na ekranu.");
        var s = Act(trip, r.Pin); var driver = _store.Find<Person>(s.DriverId) ?? throw new TmsException("Na nalogu nema vozača, pa nema ni ko da potpiše."); var hash = DriverSecrets.Hash(d.Html);
        if (r.ContentHash != hash) throw TmsException.Conflict("Dokument je u međuvremenu promenjen; otvorite ga ponovo pre potpisa.");
        if (_store.Set<DocumentSignature>().Any(x => x.DocumentId == id && x.ContentHash == hash)) throw TmsException.Conflict("Dokument je već potpisan.");
        var x = _store.Add(new DocumentSignature { DocumentId = d.Id, ShipmentId = s.Id, DocumentTitle = d.Title, SignerName = driver.FullName, SignerId = driver.Id, Drawing = Drawing(r.Strokes), ContentHash = hash, AtUtc = _journal.Now, PinChecked = driver.HasPin });
        _journal.Write(LogCategory.Operator, $"Dokument {d.Title}: potpisan na ekranu telefona.", s.Id);
        return x;
    }
    /// <summary>Potezi prsta u SVG putanju. Prihvataju se samo brojevi u polju za potpis, pa u crtež ne može da uđe ništa drugo.</summary>
    public static string Drawing(List<List<int>>? strokes)
    {
        if (strokes is null || strokes.Sum(x => x?.Count ?? 0) < 12) throw new TmsException("Potpis je prazan ili prekratak.");
        if (strokes.Count > 200 || strokes.Sum(x => x.Count) > 8000 || strokes.Any(x => x is null || x.Count < 2 || x.Count % 2 != 0 || x.Where((v, i) => v < 0 || v > (i % 2 == 0 ? DrawingWidth : DrawingHeight)).Any())) throw new TmsException("Crtež potpisa nije ispravan.");
        return string.Concat(strokes.Select(x => string.Concat(x.Chunk(2).Select((p, i) => $"{(i == 0 ? 'M' : 'L')}{p[0]} {p[1]}"))));
    }

    // ---------- Pitanje vozača ----------
    private static readonly (string Topic, string[] Words)[] Topics =
    {
        ("duty", new[] { "dezurn", "telefon", "pozov", "pomoc", "phone", "call", "help", "hilfe", "anruf" }), ("check", new[] { "pregled", "kontroln", "inspect", "checklist", "check list", "prufung" }), ("safety", new[] { "bezbed", "safety", "sicher" }),
        ("files", new[] { "otpremnic", "potpis", "delivery note", "sign", "lieferschein" }), ("permits", new[] { "pones", "poneti", "dozvol", "papir", "dokument", "bring", "permit", "licen", "document", "mitbring", "papier" }),
        ("bay", new[] { "ostrv", "gde", "kuda", "where", " bay", "wohin", " wo " }), ("wait", new[] { "ceka", " red ", " redu", "na red", "wait", "queue", "how long", "wart" }),
        ("cargo", new[] { "kolicin", "komor", "robu", "roba", "litar", "litr", "tovar", "quantit", "compartment", "how much", "litre", "liter", "menge", "ladung", "kammer" }), ("time", new[] { "termin", "kada", " kad ", "vreme", "when", "appointment", "time", "wann" })
    };
    /// <summary>Odgovor po rečima iz pitanja (srpski, engleski i nemački), samo iz podataka o ovoj vožnji. Bez AI modela.</summary>
    public TripAnswer Ask(DriverTrip trip, string? question, string language)
    {
        Guard.Required(question, "Pitanje"); if (question!.Length > 500) throw new TmsException("Pitanje može imati najviše 500 znakova.");
        var q = " " + string.Concat(NameMatcher.Plain(question).Select(c => char.IsLetterOrDigit(c) ? c : ' ')) + " "; var v = View(trip, language); var lines = new List<string>();
        static string Day(string local) => DateTime.ParseExact(local, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture).ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
        switch (Topics.FirstOrDefault(t => t.Words.Any(w => q.Contains(w, StringComparison.Ordinal))).Topic)
        {
            case "duty": lines.Add(v.Duty is { } d ? $"Dežurni je {d.Name}, telefon {d.Phone}." : "Terminal sada radi sa posadom. Obratite se operateru."); break;
            case "check":
                if (v.Check is { } c) { var left = c.Items.Count(i => i.Answer is CheckAnswer.Open or CheckAnswer.No); lines.Add(left == 0 ? "Pregled cisterne je završen." : $"U pregledu cisterne ostalo je pitanja: {left}."); }
                else lines.Add(v.CheckRequired ? "Pregled cisterne je obavezan, a još nije počet." : "Pregled cisterne nije počet.");
                break;
            case "safety": lines.Add(v.Safety is null ? "Terminal nije objavio bezbednosno obaveštenje." : v.Safety.ConfirmedAt is { } at ? $"Bezbednosno obaveštenje ste potvrdili {Day(at)}." : "Bezbednosno obaveštenje još niste potvrdili."); break;
            case "files":
                if (v.Documents.Count == 0) lines.Add("Dokumenti još nisu izdati; pojaviće se posle utovara."); else lines.AddRange(v.Documents.Select(f => f.SignedAt is not null ? $"{f.Title}: potpisano." : $"{f.Title}: izdato."));
                break;
            case "permits":
                var permits = v.Permits.Where(p => p.State != CredentialState.Valid).ToList(); lines.Add(v.Permits.Count == 0 ? "Terminal za ovu vožnju nije upisao nijednu traženu dozvolu." : "Ponesite: " + string.Join(", ", v.Permits.Select(p => p.Type).Distinct()) + ".");
                lines.AddRange(permits.Select(p => CredentialService.Describe(new CredentialView(0, p.Type, CredentialSubject.Driver, 0, p.Name, null, p.State, p.Blocking, p.ValidUntil, null, null, null)))); break;
            case "bay": lines.Add(v.Queue is { Bay: { } bay } ? $"Pozvani ste na ostrvo {bay}." : "Ostrvo još nije dodeljeno. Sačekajte poziv."); break;
            case "wait":
                if (v.Queue is null) lines.Add("Niste u redu čekanja."); else if (v.Queue.Status != QueueStatus.Waiting) lines.Add(v.Queue.Bay is { } called ? $"Pozvani ste na ostrvo {called}." : "Više ne čekate u redu.");
                else { lines.Add($"Vaš broj je {v.Queue.Number}, a ispred vas je vozila: {v.Queue.Ahead}."); lines.Add(v.Queue.WaitMinutes is { } min ? $"Procena čekanja je oko {min} min." : "Čekanje se sada ne može proceniti."); }
                break;
            case "cargo": lines.AddRange(v.Cargo.Count == 0 ? new[] { "Roba još nije upisana na nalog." } : v.Cargo.Select(x => $"Komora {x.Compartment}: {x.Product}, {x.QuantityL15:0} L15.")); break;
            case "time": lines.Add(v.Appointment is { } t ? $"Termin je od {Day(t.From)} do {Day(t.To)}." : "Za ovu vožnju nema zakazanog termina."); break;
            default: lines.Add("Na ovo nemam odgovor u podacima o vašoj vožnji. Obratite se operateru."); break;
        }
        return new(lines);
    }
}
