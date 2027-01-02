using System.Text.RegularExpressions;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record DeliveryReceiptLine(int Number, decimal Received, decimal Rejected, string? Remark);
/// <param name="Manual">Radnja je već urađena na portalu; TMS je samo upisuje i ništa ne šalje.</param>
public record DeliveryAct(bool Manual = false, string? OfficialId = null, string? Note = null, DateTime? AtUtc = null, List<DeliveryReceiptLine>? Lines = null);
public record DeliveryPaper(string? Number, string? Reason, DateTime? AtUtc);
public record DeliveryNoteRow(int Id, string Number, TransactionDirection Direction, TransportMode Mode, DeliveryNoteStatus Status, string Partner, string Goods, decimal Quantity, string? Vehicle, int? ShipmentId, string? Shipment, DateTime CreatedUtc, string? OfficialId, bool Simulated, int Missing, DateOnly? DueOn, string? Due, bool Late, bool Waiting, bool Problem);
public record DeliveryNoteMeasured(int Line, decimal QuantityL15);
public record DeliveryNoteView(DeliveryNote Note, string? Shipment, List<DeliveryGap> Gaps, DeliveryDeadline? Deadline, bool Late, DeliveryExplanation? Explanation, string? Waiting, List<DeliveryNoteMeasured> Measured, List<string> Actions, List<string> Remarks);
public record DeliveryNoteState(bool Simulated, string? Problem, string? ReadError, DateTime? ReadUtc, DeliveryNoteSettings Settings);
/// <param name="Used">Roba je na nekoj otpremnici koja još nije poslata.</param>
public record DeliveryHazardView(DeliveryHazard Hazard, string Name, string? Code, bool Used);
public record DeliveryPartyView(int Id, int Version, int? CompanyId, DeliveryPartyData Data, bool Used);
/// <summary>Posao za pozadinu: pošalji poruku ili proveri njen ishod.</summary>
public record DeliveryJob(int Id, string RequestId, string Xml, bool Submitted, bool Retry, DateOnly FirstDay, DateOnly Today);
public record DeliveryJobResult(int Id, bool Submitted, DeliveryRequestResult? Result, string? RefusedCode, string? Error);

/// <summary>
/// Elektronske otpremnice: nastaju iz utovara, proveravaju se pre slanja i prate do prijemnice. Ulazne vode potvrdu prijema i prijemnicu.
/// Poruka se prvo upisuje, pa je šalje pozadina; ista poruka uvek nosi istu oznaku zahteva.
/// </summary>
public class DeliveryNoteService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly IDeliveryNoteGateway _gateway; private readonly AttachmentService _attachments; private readonly OutboundService _outbound; private readonly IEnumerable<IDeliveryNoteTrial> _trial;
    public DeliveryNoteService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, IDeliveryNoteGateway gateway, AttachmentService attachments, OutboundService outbound, IEnumerable<IDeliveryNoteTrial> trial)
    { _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; _gateway = gateway; _attachments = attachments; _outbound = outbound; _trial = trial; }

    private DateTime Now => _journal.Now;
    private DateOnly Day(DateTime utc) => DateOnly.FromDateTime(_terminal.ToLocal(utc));
    private DateTimeOffset Local(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), _terminal.Zone);
    private static string? Clean(string? s, int max = 300) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var x && x.Length > max ? x[..max] : s.Trim();

    // ----- Podešavanja i podaci firmi -----
    public DeliveryNoteSettings Settings() => _store.Set<DeliveryNoteSettings>().OrderBy(x => x.Id).FirstOrDefault() ?? new();
    public DeliveryNoteSettings Save(DeliveryNoteSettings input)
    {
        foreach (var (value, name, min, max) in new[] { (input.ConfirmWorkingDays, "Rok za potvrdu prijema", 1, 60), (input.ReceiptDays, "Rok za prijemnicu", 1, 90), (input.AnswerDays, "Rok za odgovor na delimičan prijem", 1, 365), (input.PaperWorkingDays, "Rok za unos papirne otpremnice", 1, 30), (input.ValidityDays, "Važenje otpremnice", 1, 365), (input.WarnDays, "Upozorenje pre isteka", 0, 30), (input.StartMinutes, "Polazak posle slanja", 1, 1440), (input.TravelHours, "Trajanje puta", 1, 240) })
            if (value < min || value > max) throw new TmsException($"Polje '{name}' mora biti od {min} do {max}.");
        var old = _store.Set<DeliveryNoteSettings>().OrderBy(x => x.Id).FirstOrDefault(); input.EnabledUtc = input.Enabled ? old is { Enabled: true } ? old.EnabledUtc : Now : null;
        if (old is null) { input.Id = 0; _store.Add(input); _audit.Created(input); }
        else { input.Id = old.Id; Concurrency.Check(old, input.Version); var changes = Audit.Diff(old, input); _store.Update(input); _audit.Updated(_store.Get<DeliveryNoteSettings>(old.Id), changes); }
        _journal.Write(LogCategory.Operator, "Izmenjena su podešavanja elektronskih otpremnica."); return Settings();
    }
    public DeliveryNoteState State() { var sync = _store.Set<DeliverySync>().FirstOrDefault(); return new(_gateway.Simulated, _gateway.Problem, sync?.Error, sync?.ReadUtc, Settings()); }

    private DeliveryParty? Party(int? companyId) => _store.Set<DeliveryParty>().FirstOrDefault(p => p.CompanyId == companyId);
    private DeliveryPartyData Data(int? companyId) => Party(companyId)?.Data.Copy() ?? new DeliveryPartyData { Name = companyId is null ? _terminal.Current().Name : _dir.Name<Company>(companyId) };
    /// <summary>Terminal i firme koje se pojavljuju na otpremnicama; prvo one kojima podaci nedostaju.</summary>
    public List<DeliveryPartyView> Parties()
    {
        var used = _store.Set<DeliveryNote>().Select(n => new { n.PartnerId, n.CarrierId }).ToList().SelectMany(n => new[] { n.PartnerId, n.CarrierId }).Where(x => x is not null).Distinct().ToHashSet(); var saved = _store.Set<DeliveryParty>().ToList();
        var ids = saved.Select(p => p.CompanyId).Concat(used).Append(null).Distinct();
        return ids.Select(id => { var p = saved.FirstOrDefault(x => x.CompanyId == id); return new DeliveryPartyView(p?.Id ?? 0, p?.Version ?? 0, id, p?.Data ?? Data(id), id is null || used.Contains(id)); }).OrderBy(p => p.CompanyId is null ? 0 : 1).ThenBy(p => p.Id == 0 ? 0 : 1).ThenBy(p => p.Data.Name, StringComparer.Ordinal).ToList();
    }
    private static void Tidy(DeliveryPartyData d)
    {
        d.Name = Clean(d.Name) ?? ""; d.TaxId = Clean(d.TaxId, 20); d.RegistrationNumber = Clean(d.RegistrationNumber, 20); d.PublicSectorId = Clean(d.PublicSectorId, 20); d.Street = Clean(d.Street); d.City = Clean(d.City); d.PostalCode = Clean(d.PostalCode, 20); d.Country = Clean(d.Country, 2)?.ToUpperInvariant() ?? "RS"; d.Phone = Clean(d.Phone, 60); d.Email = Clean(d.Email);
    }
    /// <summary>Čuva podatke firme i odmah ih upisuje u otpremnice koje još nisu poslate.</summary>
    public DeliveryParty Save(DeliveryParty input)
    {
        Tidy(input.Data); Guard.Required(input.Data.Name, "Naziv"); if (input.CompanyId is { } company) _store.Get<Company>(company);
        var old = Party(input.CompanyId); DeliveryParty saved;
        if (old is null) { input.Id = 0; saved = _store.Add(input); _audit.Created(saved); }
        else { Concurrency.Check(old, input.Version); var before = Audit.Copy(old); old.Data = input.Data.Copy(); saved = old; _audit.Updated(before, old); }
        foreach (var n in _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && (n.Status == DeliveryNoteStatus.Draft || n.Status == DeliveryNoteStatus.Error || n.Status == DeliveryNoteStatus.Paper)).ToList())
        {
            if (input.CompanyId is null) { n.Sender = saved.Data.Copy(); Fill(n.From, saved.Data); continue; }
            if (n.PartnerId == input.CompanyId) { n.Receiver = saved.Data.Copy(); Fill(n.To, saved.Data); }
            if (n.CarrierId == input.CompanyId) n.Carrier = saved.Data.Copy();
        }
        _journal.Write(LogCategory.Operator, $"Sačuvani su podaci za otpremnice: {saved.Data.Name}."); return saved;
    }

    // ----- Opasna roba -----
    private DeliveryHazard? Hazard(int? productId, int? materialId) => productId is not null ? _store.Set<DeliveryHazard>().FirstOrDefault(h => h.ProductId == productId) : materialId is null ? null : _store.Set<DeliveryHazard>().FirstOrDefault(h => h.ProductId == null && h.MaterialId == materialId);
    private List<DeliveryNote> Unsent() => _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && (n.Status == DeliveryNoteStatus.Draft || n.Status == DeliveryNoteStatus.Error || n.Status == DeliveryNoteStatus.Paper)).ToList();
    /// <summary>Roba koja može na otpremnicu, prvo ona za koju nije rečeno da li je opasna ili podaci nisu potvrđeni.</summary>
    public List<DeliveryHazardView> Hazards()
    {
        var used = Unsent().SelectMany(n => n.Lines).Select(l => (l.ProductId, MaterialId: l.ProductId is null ? l.MaterialId : null)).ToHashSet(); var saved = _store.Set<DeliveryHazard>().ToList();
        var goods = _store.Set<Product>().Where(p => p.State == MasterState.Valid).Select(p => p.Id).ToList().Select(id => (ProductId: (int?)id, MaterialId: (int?)null)).Concat(saved.Select(h => (h.ProductId, h.MaterialId))).Concat(used).Distinct().Where(k => k.ProductId is not null || k.MaterialId is not null);
        return goods.Select(k =>
        {
            var p = _store.Find<Product>(k.ProductId); return new DeliveryHazardView(saved.FirstOrDefault(h => h.ProductId == k.ProductId && h.MaterialId == k.MaterialId) ?? new DeliveryHazard { ProductId = k.ProductId, MaterialId = k.MaterialId }, p?.Name ?? _dir.Name<Material>(k.MaterialId), p?.Code, used.Contains(k));
        }).OrderBy(v => v.Hazard.Data is { Hazardous: not null, Confirmed: true } ? 1 : 0).ThenBy(v => v.Used ? 0 : 1).ThenBy(v => v.Name, StringComparer.Ordinal).ToList();
    }
    /// <summary>Čuva šta je terminal upisao i potvrdio, i to prenosi u otpremnice koje još nisu poslate. Poslate ostaju kakve su bile.</summary>
    public DeliveryHazard Save(DeliveryHazard input)
    {
        if (input.ProductId is { } product) { _store.Get<Product>(product); input.MaterialId = null; } else if (input.MaterialId is { } material) _store.Get<Material>(material); else throw new TmsException("Izaberite robu.");
        var d = input.Data; d.UnNumber = Clean(d.UnNumber, 20)?.Replace(" ", "").ToUpperInvariant(); if (d.UnNumber?.StartsWith("UN", StringComparison.Ordinal) == true) d.UnNumber = Clean(d.UnNumber[2..]); d.ShippingName = Clean(d.ShippingName); d.HazardClass = Clean(d.HazardClass, 20); d.PackingGroup = Clean(d.PackingGroup, 5); d.TunnelCode = Clean(d.TunnelCode, 20); d.HazardNumber = Clean(d.HazardNumber, 20);
        if (d.UnNumber is not null && !Regex.IsMatch(d.UnNumber, "^[0-9]{4}$")) throw new TmsException("UN broj ima 4 cifre."); if (d.PackingGroup is not (null or "I" or "II" or "III" or "-")) throw new TmsException("Ambalažna grupa je I, II, III ili crta.");
        if (d.Hazardous is null && d.Confirmed) throw new TmsException("Pre potvrde izaberite da li je roba opasna."); if (d.Hazardous is not true) { d.UnNumber = d.ShippingName = d.HazardClass = d.PackingGroup = d.TunnelCode = d.HazardNumber = null; }
        var old = Hazard(input.ProductId, input.MaterialId); DeliveryHazard saved; var at = d.Confirmed ? Now : (DateTime?)null; var by = d.Confirmed ? _journal.Operator : null;
        if (old is null) { saved = _store.Add(new DeliveryHazard { ProductId = input.ProductId, MaterialId = input.MaterialId, Data = d.Copy(), Source = Clean(input.Source, 500), ConfirmedUtc = at, ConfirmedBy = by }); _audit.Created(saved); }
        else { Concurrency.Check(old, input.Version); var before = Audit.Copy(old); old.Data = d.Copy(); old.Source = Clean(input.Source, 500); old.Example = false; old.ConfirmedUtc = at; old.ConfirmedBy = by; saved = old; _audit.Updated(before, old); }
        foreach (var l in Unsent().SelectMany(n => n.Lines).Where(l => input.ProductId is not null ? l.ProductId == input.ProductId : l.ProductId is null && l.MaterialId == input.MaterialId)) l.Hazard = saved.Data.Copy();
        _journal.Write(LogCategory.Operator, $"Sačuvani su podaci o opasnoj robi: {(input.ProductId is not null ? _dir.Name<Product>(input.ProductId) : _dir.Name<Material>(input.MaterialId))}."); return saved;
    }
    private static void Fill(DeliveryPlace p, DeliveryPartyData d) { if (!string.IsNullOrWhiteSpace(p.Street) && !string.IsNullOrWhiteSpace(p.City)) return; p.Street = d.Street; p.City = d.City; p.PostalCode = d.PostalCode; p.Country = d.Country; }

    // ----- Nastanak -----
    private DeliveryNoteStep Step(DeliveryNote n, string text, string? eventId = null)
    {
        var step = new DeliveryNoteStep { AtUtc = Now, By = _journal.Operator, Status = n.Status, Text = text, EventId = eventId }; n.History.Add(step);
        _journal.Write(LogCategory.Workflow, $"Otpremnica {n.Number}: {text}", n.ShipmentId); return step;
    }
    private string NextNumber() { var count = _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch).Count(); string number; do number = $"EO-{++count:000000}"; while (_store.Set<DeliveryNote>().Any(n => n.Number == number)); return number; }

    /// <summary>Za svakog primaoca i mesto isporuke iz naloga nastaje po jedna otpremnica. Stornirana ne smeta: posle nje nastaje nova.</summary>
    public List<DeliveryNote> Create(int shipmentId)
    {
        var s = _store.Get<Shipment>(shipmentId); if (s.Type is not (ShipmentType.TruckLoading or ShipmentType.RailLoading)) throw new TmsException("Izlazna otpremnica nastaje samo iz naloga za utovar.");
        if (s.Status is not (ShipmentStatus.Loaded or ShipmentStatus.Processed)) throw TmsException.Conflict($"Nalog {s.Number} još nije utovaren.");
        if (_store.Set<DeliveryNote>().Any(n => n.ShipmentId == s.Id && n.Direction == TransactionDirection.Dispatch && n.Status != DeliveryNoteStatus.Cancelled)) throw TmsException.Conflict("Za ovaj nalog već postoji otpremnica.");
        var rail = s.Type == ShipmentType.RailLoading; var driver = _store.Find<Person>(s.DriverId); var made = new List<DeliveryNote>(); var seal = Data(null);
        foreach (var g in s.Originals().Where(x => x.LoadedQuantity > 0).Select(x => (X: x, Order: _store.Find<Order>(x.OrderId))).GroupBy(x => (Receiver: x.Order?.ReceiverId ?? x.X.PartnerId, Place: Clean(x.Order?.DeliveryAddress))))
        {
            var receiver = Data(g.Key.Receiver); var n = new DeliveryNote
            {
                Number = NextNumber(), Direction = TransactionDirection.Dispatch, Mode = rail ? TransportMode.Rail : TransportMode.Truck, ShipmentId = s.Id, PartnerId = g.Key.Receiver, CarrierId = s.CarrierId, Status = DeliveryNoteStatus.Draft, CreatedUtc = Now,
                Sender = seal.Copy(), Receiver = receiver, Carrier = s.CarrierId is { } c ? Data(c) : null, Transport = s.CarrierId is null ? DeliveryTransport.Own : s.CarrierId == g.Key.Receiver ? DeliveryTransport.ReceiverTransport : DeliveryTransport.Carrier,
                DriverFirstName = driver?.FirstName, DriverLastName = driver?.LastName, OrderReference = Clean(string.Join(", ", g.Select(x => x.Order?.ExternalId).Where(x => x is not null).Distinct())),
                Vehicle = rail ? Clean(string.Join(", ", g.Select(x => _store.Find<TransportUnit>(x.X.WagonId)?.RegistrationNumber).Where(x => x is not null).Distinct()), 1000) : _dir.UnitsOf(s.VehicleId).FirstOrDefault()?.RegistrationNumber ?? Clean(s.VehicleText)
            };
            Fill(n.From, seal); Fill(n.To, receiver); n.To.Note = g.Key.Place;
            foreach (var p in g.GroupBy(x => (x.X.ProductId, x.X.MaterialId)))
            {
                var product = _store.Find<Product>(p.Key.ProductId); var material = _store.Find<Material>(p.Key.MaterialId); var volume = p.Sum(x => x.X.LoadedQuantity); var mass = p.Sum(x => x.X.LoadedMassKg);
                n.Lines.Add(new DeliveryNoteLine { Number = n.Lines.Count + 1, ProductId = p.Key.ProductId, MaterialId = p.Key.MaterialId, Name = product?.Name ?? material?.Name ?? "", Code = Clean(product?.Code) ?? p.Key.ProductId?.ToString(), Quantity = volume, MassKg = mass, Density15 = mass > 0 && volume > 0 ? Math.Round(mass / volume * 1000, 1) : product?.Density15 is > 0 ? product.Density15 : material?.Density15, Hazard = Hazard(p.Key.ProductId, p.Key.MaterialId)?.Data.Copy() });
            }
            _store.Add(n); Step(n, "Nacrt je nastao iz utovara."); made.Add(n);
        }
        return made.Count > 0 ? made : throw new TmsException("Nalog nema utovarenu robu.");
    }

    /// <summary>Ručni upis otpremnice koju je dobavljač najavio, a nije stigla preko veze.</summary>
    public DeliveryNote AddIncoming(DeliveryNote input)
    {
        Guard.Required(input.Number, "Broj otpremnice"); var s = input.ShipmentId is { } id ? _store.Get<Shipment>(id) : null; if (s is not null && s.Type is not (ShipmentType.TruckReceipt or ShipmentType.RailReceipt)) throw new TmsException("Ulazna otpremnica se vezuje za nalog prijema.");
        var number = input.Number.Trim(); var partner = input.PartnerId ?? s?.Originals().Select(x => (int?)x.PartnerId).FirstOrDefault(); if (partner is null) throw new TmsException("Izaberite dobavljača."); _store.Get<Company>(partner.Value);
        if (_store.Set<DeliveryNote>().Any(n => n.Direction == TransactionDirection.Receipt && n.Number == number && n.PartnerId == partner && n.Status != DeliveryNoteStatus.Cancelled)) throw TmsException.Conflict("Otpremnica sa tim brojem je već upisana.");
        var n = new DeliveryNote { Number = number, Direction = TransactionDirection.Receipt, Mode = s?.Type == ShipmentType.RailReceipt ? TransportMode.Rail : TransportMode.Truck, ShipmentId = s?.Id, PartnerId = partner, CarrierId = s?.CarrierId, Status = DeliveryNoteStatus.Sent, CreatedUtc = Now, IssuedOn = input.IssuedOn ?? Day(s?.SupplierDocumentDate ?? Now), OfficialId = Clean(input.OfficialId, 100),
            Sender = Data(partner), Receiver = Data(null), Carrier = s?.CarrierId is { } c ? Data(c) : null, Vehicle = s is null ? Clean(input.Vehicle) : _dir.Registration(s), Lines = input.Lines.Where(l => l.Quantity > 0).Select((l, i) => new DeliveryNoteLine { Number = i + 1, ProductId = l.ProductId, MaterialId = l.MaterialId, Name = Clean(l.Name) ?? "", Code = Clean(l.Code), Quantity = l.Quantity, Density15 = l.Density15 }).ToList() };
        Fill(n.To, n.Receiver); Fill(n.From, n.Sender); if (s is not null && n.Lines.Count == 0) foreach (var g in Goods(s)) n.Lines.Add(new DeliveryNoteLine { Number = n.Lines.Count + 1, ProductId = g.ProductId, MaterialId = g.MaterialId, Name = g.Name, Code = g.Code, Quantity = g.Declared, Density15 = g.Density });
        if (n.Lines.Count == 0) throw new TmsException("Upišite bar jednu stavku robe."); n.ReceiptStartedUtc = Started(s); _store.Add(n); Step(n, "Ulazna otpremnica je upisana ručno."); return n;
    }
    private List<(int? ProductId, int? MaterialId, string Name, string? Code, decimal Declared, decimal Measured, decimal? Density)> Goods(Shipment s) => s.Originals().GroupBy(x => (x.ProductId, x.MaterialId)).Select(g =>
    {
        var p = _store.Find<Product>(g.Key.ProductId); var m = _store.Find<Material>(g.Key.MaterialId);
        return (g.Key.ProductId, g.Key.MaterialId, p?.Name ?? m?.Name ?? "", Clean(p?.Code) ?? (g.Key.MaterialId ?? g.Key.ProductId)?.ToString(), g.Sum(x => x.OrderedQuantity), g.Sum(x => x.LoadedQuantity), g.Select(x => x.DeclaredDensity).FirstOrDefault(d => d is not null) ?? p?.Density15 ?? m?.Density15);
    }).ToList();
    private DateTime? Started(Shipment? s) => s is null ? null : s.StartMeasurement?.AtUtc ?? _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && t.Direction == TransactionDirection.Receipt && !t.Reversed).OrderBy(t => t.StartedUtc).Select(t => (DateTime?)t.StartedUtc).FirstOrDefault();
    private List<DeliveryNoteMeasured> Measured(DeliveryNote n)
    {
        if (n.Outgoing || _store.Find<Shipment>(n.ShipmentId) is not { } s) return new(); var goods = Goods(s).Where(g => g.Measured > 0).ToList(); var list = new List<DeliveryNoteMeasured>();
        foreach (var l in n.Lines) { var g = goods.Where(g => l.ProductId is not null && g.ProductId == l.ProductId || l.MaterialId is not null && g.MaterialId == l.MaterialId).ToList(); if (g.Count == 0 && goods.Count == 1 && n.Lines.Count == 1) g = goods; if (g.Count > 0) list.Add(new(l.Number, g.Sum(x => x.Measured))); }
        return list;
    }

    // ----- Pregled -----
    private DeliveryMessage? Waiting(int noteId) => _store.Set<DeliveryMessage>().Where(m => m.NoteId == noteId && (m.Status == DeliveryMessageStatus.Queued || m.Status == DeliveryMessageStatus.Submitted)).OrderBy(m => m.Id).FirstOrDefault();
    private static string WaitingText(DeliveryMessage m) => m.Status == DeliveryMessageStatus.Submitted ? "Poruka je predata, čeka se odgovor portala." : m.Attempts == 0 ? "Poruka čeka slanje." : $"Slanje nije uspelo, pokušava se ponovo. Razlog: {m.Error}";
    public List<DeliveryNoteRow> List(TransactionDirection? direction, bool openOnly, int take = 300)
    {
        var settings = Settings(); var today = Day(Now); var q = _store.Set<DeliveryNote>(); if (direction is { } d) q = q.Where(n => n.Direction == d);
        if (openOnly) q = q.Where(n => n.Status != DeliveryNoteStatus.Accepted && n.Status != DeliveryNoteStatus.Cancelled && !(n.Status == DeliveryNoteStatus.Rejected && n.Direction == TransactionDirection.Receipt));
        var notes = q.OrderByDescending(n => n.Id).Take(take).ToList(); var busy = _store.Set<DeliveryMessage>().Where(m => m.Status == DeliveryMessageStatus.Queued || m.Status == DeliveryMessageStatus.Submitted).Select(m => m.NoteId).ToList().ToHashSet();
        return notes.Select(n =>
        {
            var due = DeliveryNoteRules.Deadline(n, settings, Day); return new DeliveryNoteRow(n.Id, n.Number, n.Direction, n.Mode, n.Status, n.Outgoing ? n.Receiver.Name : n.Sender.Name, string.Join(", ", n.Lines.Select(l => l.Name)), n.Lines.Sum(l => l.Quantity), n.Vehicle, n.ShipmentId, _store.Find<Shipment>(n.ShipmentId)?.Number, n.CreatedUtc, n.OfficialId, n.Simulated,
                DeliveryNoteRules.CanSend(n) ? DeliveryNoteRules.Gaps(n).Count : 0, due?.DueOn, due?.Text, due is not null && due.DueOn < today, busy.Contains(n.Id), n.ErrorIn is not null);
        }).ToList();
    }
    public DeliveryNoteView View(int id)
    {
        var n = _store.Get<DeliveryNote>(id); var due = DeliveryNoteRules.Deadline(n, Settings(), Day); var wait = Waiting(id); var actions = new List<string>();
        void Can(bool ok, string action) { if (ok && wait is null) actions.Add(action); }
        Can(DeliveryNoteRules.Editable(n) && n.Outgoing, "edit"); Can(DeliveryNoteRules.CanSend(n), "send"); if (DeliveryNoteRules.CanPaper(n) && wait is null or { Status: DeliveryMessageStatus.Queued }) actions.Add("paper"); Can(DeliveryNoteRules.CanStart(n), "start"); Can(DeliveryNoteRules.CanAnswer(n), "answer"); Can(DeliveryNoteRules.CanConfirm(n), "confirm"); Can(DeliveryNoteRules.CanReceipt(n), "receipt"); Can(DeliveryNoteRules.CanCancel(n), "cancel");
        if (_trial.Any() && n.Simulated && n.Outgoing) Can(n.Status is DeliveryNoteStatus.Sent or DeliveryNoteStatus.Received, "trial");
        var remarks = new List<string>(); var s = _store.Find<Shipment>(n.ShipmentId);
        if (n.Outgoing && s is not null)
        {
            var excise = _store.Set<ExciseDocument>().Where(d => d.ShipmentId == s.Id && d.Status != ExciseStatus.Cancelled).ToList(); foreach (var d in excise.Where(d => d.OfficialNumber is null)) remarks.Add($"Akcizni dokument {d.Number} za istu robu još nema oznaku.");
            if (s.Originals().Select(x => _store.Find<Order>(x.OrderId)?.StockOwnerId).Any(o => o is not null)) remarks.Add("Roba ima zasebnog vlasnika. Proverite ko je po propisu pošiljalac.");
            if (Editable(n) && _store.Set<DeliveryNote>().Count(x => x.ShipmentId == s.Id && x.Status != DeliveryNoteStatus.Cancelled) == 1 && Loaded(s, n) is { } loaded && loaded != n.Lines.Sum(l => l.Quantity)) remarks.Add($"Količina na otpremnici se razlikuje od utovarene ({loaded:0} L15).");
        }
        if (n.Mode == TransportMode.Rail && DeliveryNoteRules.CanSend(n)) remarks.Add("Uputstvo portala opisuje samo drumski prevoz. Otpremnicu za vagone unesite na portalu, pa ovde upišite njenu oznaku.");
        if (n.Outgoing && DeliveryNoteRules.CanSend(n)) foreach (var l in n.Lines.Where(l => l.Hazard?.Hazardous is null)) remarks.Add($"Za robu {l.Name} nije rečeno da li je opasna za prevoz. Ako jeste, otpremnica bi otišla bez tog podatka.");
        return new(n, s?.Number, DeliveryNoteRules.CanSend(n) ? DeliveryNoteRules.Gaps(n) : new(), due, due is not null && due.DueOn < Day(Now), DeliveryNoteRules.Explain(n), wait is null ? null : WaitingText(wait), Measured(n), actions, remarks);
        static bool Editable(DeliveryNote n) => DeliveryNoteRules.Editable(n);
    }
    private static decimal? Loaded(Shipment s, DeliveryNote n) { var products = n.Lines.Select(l => (l.ProductId, l.MaterialId)).ToHashSet(); return s.Originals().Select(x => x.PartnerId).Distinct().Count() > 1 ? null : s.Originals().Where(x => products.Contains((x.ProductId, x.MaterialId))).Sum(x => x.LoadedQuantity); }

    // ----- Izmena i radnje -----
    private DeliveryNote Free(int id) { var n = _store.Get<DeliveryNote>(id); if (Waiting(id) is not null) throw TmsException.Conflict("Prethodna poruka za ovu otpremnicu još čeka odgovor portala."); return n; }
    private static void Allow(bool ok) { if (!ok) throw TmsException.Conflict("Ova radnja nije moguća u sadašnjem stanju otpremnice."); }

    /// <summary>Ispravka pre slanja. Količine dolaze iz utovara i ovde se ne menjaju.</summary>
    public DeliveryNote Update(DeliveryNote input)
    {
        var n = Free(input.Id); Allow(n.Outgoing && DeliveryNoteRules.Editable(n)); Concurrency.Check(n, input.Version); Guard.Required(input.Number, "Broj otpremnice"); var before = Audit.Copy(n); var number = Clean(input.Number, 100)!;
        if (number != n.Number && _store.Set<DeliveryNote>().Any(x => x.Id != n.Id && x.Direction == TransactionDirection.Dispatch && x.Number == number)) throw TmsException.Conflict("Otpremnica sa tim brojem je već upisana.");
        foreach (var p in new[] { input.Sender, input.Receiver, input.Carrier }) if (p is not null) Tidy(p);
        n.Number = number; n.Sender = input.Sender.Copy(); n.Receiver = input.Receiver.Copy(); n.Carrier = input.Carrier?.Copy(); n.From = input.From.Copy(); n.To = input.To.Copy(); n.Transport = Enum.IsDefined(input.Transport) ? input.Transport : throw new TmsException("Nepoznat način otpreme."); n.Vehicle = Clean(input.Vehicle, 1000); n.DriverFirstName = Clean(input.DriverFirstName, 100); n.DriverLastName = Clean(input.DriverLastName, 100);
        n.OrderReference = Clean(input.OrderReference); n.Remark = Clean(input.Remark, 2000); n.PlannedStartUtc = input.PlannedStartUtc; n.PlannedEndUtc = input.PlannedEndUtc;
        foreach (var l in n.Lines) if (input.Lines.FirstOrDefault(x => x.Number == l.Number) is { } x) { l.Name = Clean(x.Name) ?? ""; l.Code = Clean(x.Code, 100); l.Density15 = x.Density15; l.Excise = x.Excise; }
        _audit.Updated(before, n); _journal.Write(LogCategory.Operator, $"Otpremnica {n.Number}: podaci su izmenjeni.", n.ShipmentId); return n;
    }

    private (DateTime Start, DateTime End) Times(DeliveryNote n) { var s = Settings(); var start = n.PlannedStartUtc is { } p && p > Now.AddMinutes(1) ? p : Now.AddMinutes(s.StartMinutes); var end = n.PlannedEndUtc is { } e && e > start ? e : start.AddHours(s.TravelHours); return (start, end); }
    /// <summary>Tekst koji bi sada otišao portalu, za pregled.</summary>
    public string Preview(int id) { var n = _store.Get<DeliveryNote>(id); var (start, end) = Times(n); return _store.Set<DeliveryMessage>().Where(m => m.NoteId == id && m.Kind == DeliveryMessageKind.Note).OrderByDescending(m => m.Id).FirstOrDefault() is { } sent && !DeliveryNoteRules.CanSend(n) ? sent.Xml : DeliveryNoteXml.Note(n, Day(Now), Local(start), Local(end)); }

    private void Post(DeliveryNote n, DeliveryMessageKind kind, string xml)
    {
        _gateway.EnsureReady(); if (n.Mode == TransportMode.Rail) throw new TmsException("Uputstvo portala opisuje samo drumski prevoz. Za vagone unesite otpremnicu na portalu, pa ovde upišite njenu oznaku.");
        _store.Add(new DeliveryMessage { NoteId = n.Id, Kind = kind, RequestId = Guid.NewGuid().ToString("D"), Xml = xml, CreatedUtc = Now, NextAttemptUtc = Now }); ClearError(n);
    }
    private static void ClearError(DeliveryNote n) { n.ErrorIn = null; n.ErrorCode = null; n.ErrorText = null; }
    private int Attempt(DeliveryNote n, DeliveryMessageKind kind) => _store.Set<DeliveryMessage>().Count(m => m.NoteId == n.Id && m.Kind == kind) + 1;
    private string Change(DeliveryNote n, DeliveryMessageKind kind, string? note, DateTime at) => DeliveryNoteXml.Change(n, kind, Attempt(n, kind), Day(Now), note, Local(at));
    private DateTime At(DateTime? at) { var t = at ?? Now; if (t > Now.AddMinutes(5)) throw new TmsException("Vreme ne može biti u budućnosti."); return t > Now ? Now : t; }

    public DeliveryNote Send(int id, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanSend(n));
        if (a.Manual) { Guard.Required(a.OfficialId, "Oznaka sa portala"); var official = Clean(a.OfficialId, 100)!; if (_store.Set<DeliveryNote>().Any(x => x.Id != n.Id && x.OfficialId == official)) throw TmsException.Conflict($"Oznaka '{official}' je već na drugoj otpremnici."); n.OfficialId = official; n.Simulated = false; n.IssuedOn ??= Day(Now); ClearError(n); Done(n, DeliveryMessageKind.Note, null, true); return n; }
        if (DeliveryNoteRules.Gaps(n) is { Count: > 0 } gaps) throw new TmsException("Otpremnica nije potpuna.", 400, gaps.Select(g => g.Text));
        var (start, end) = Times(n); Post(n, DeliveryMessageKind.Note, DeliveryNoteXml.Note(n, Day(Now), Local(start), Local(end))); n.IssuedOn = Day(Now); n.PlannedStartUtc = start; n.PlannedEndUtc = end; n.Status = DeliveryNoteStatus.Sending; n.Simulated = _gateway.Simulated; Step(n, n.Simulated ? "Predata je za slanje u simulaciji." : "Predata je za slanje portalu."); return n;
    }
    /// <summary>Storno. Otpremnica koja nije na portalu stornira se odmah; ostale tek kada portal potvrdi.</summary>
    public DeliveryNote Cancel(int id, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanCancel(n)); Guard.Required(a.Note, "Razlog"); var reason = Clean(a.Note, 1000)!;
        if (n.Status != DeliveryNoteStatus.Sent || a.Manual) { n.Status = DeliveryNoteStatus.Cancelled; ClearError(n); Step(n, $"Stornirana je. Razlog: {reason}"); return n; }
        Post(n, DeliveryMessageKind.Cancel, Change(n, DeliveryMessageKind.Cancel, reason, Now)); Step(n, $"Zatražen je storno. Razlog: {reason}"); return n;
    }
    /// <summary>Papirna zamena kada nema struje ili veze. Broj je sa obrasca; posle se ista otpremnica šalje portalu sa tim brojem.</summary>
    public DeliveryNote Paper(int id, DeliveryPaper p)
    {
        var n = _store.Get<DeliveryNote>(id); Allow(DeliveryNoteRules.CanPaper(n)); Guard.Required(p.Reason, "Razlog"); var queued = Waiting(id); if (queued is { Status: not DeliveryMessageStatus.Queued }) throw TmsException.Conflict("Prethodna poruka za ovu otpremnicu još čeka odgovor portala."); var number = Clean(p.Number, 20)?.Replace(" ", "").ToUpperInvariant() ?? ""; if (!Regex.IsMatch(number, "^[A-Z]{2}[0-9]{9}$")) throw new TmsException("Broj papirne otpremnice ima dva slova i 9 cifara.");
        if (_store.Set<DeliveryNote>().Any(x => x.Id != n.Id && x.PaperNumber == number)) throw TmsException.Conflict("Taj broj papirne otpremnice je već upisan.");
        if (queued is not null) { queued.Status = DeliveryMessageStatus.Refused; queued.Error = "Zamenjena je papirnom otpremnicom."; }   // ako je portal ipak primio, promena sa portala je zatvara
        n.PaperNumber = number; n.PaperReason = Clean(p.Reason, 500); n.PaperUtc = At(p.AtUtc); n.Status = DeliveryNoteStatus.Paper; ClearError(n); Step(n, $"Izdata je papirna otpremnica {number}. Razlog: {n.PaperReason}"); return n;
    }
    public DeliveryNote Start(int id, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanStart(n)); var at = At(a.AtUtc); if (a.Manual) { n.StartedUtc = at; Step(n, "Upisan je početak prevoza."); return n; }
        Post(n, DeliveryMessageKind.TransportStart, Change(n, DeliveryMessageKind.TransportStart, null, at)); Step(n, "Početak prevoza je predat za slanje."); return n;
    }
    /// <summary>Odgovor na delimičan prijem.</summary>
    public DeliveryNote Answer(int id, bool accept, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanAnswer(n)); if (!accept) Guard.Required(a.Note, "Razlog"); var kind = accept ? DeliveryMessageKind.ReceiptAccepted : DeliveryMessageKind.ReceiptRejected;
        if (a.Manual) { Done(n, kind, null, true); return n; }
        Post(n, kind, Change(n, kind, Clean(a.Note, 1000), Now)); Step(n, accept ? "Prihvatanje delimičnog prijema je predato za slanje." : "Odbijanje delimičnog prijema je predato za slanje."); return n;
    }
    /// <summary>Potvrda da je roba fizički stigla.</summary>
    public DeliveryNote Confirm(int id, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanConfirm(n)); var at = At(a.AtUtc); if (n.ReceiptStartedUtc is null || n.ReceiptStartedUtc > at) n.ReceiptStartedUtc = at;
        if (a.Manual) { n.ConfirmedUtc = at; Done(n, DeliveryMessageKind.PhysicalReceipt, null, true); return n; }
        Post(n, DeliveryMessageKind.PhysicalReceipt, Change(n, DeliveryMessageKind.PhysicalReceipt, null, at)); n.ConfirmedUtc = at; Step(n, "Potvrda fizičkog prijema je predata za slanje."); return n;
    }
    /// <summary>Prijemnica: koliko je stiglo i koliko je odbijeno, po stavkama.</summary>
    public DeliveryNote Receipt(int id, DeliveryAct a)
    {
        var n = Free(id); Allow(DeliveryNoteRules.CanReceipt(n));
        foreach (var l in n.Lines)
        {
            var x = a.Lines?.FirstOrDefault(x => x.Number == l.Number) ?? throw new TmsException($"Stavka {l.Number}: upišite primljenu količinu."); if (x.Received < 0 || x.Rejected < 0) throw new TmsException("Količina ne može biti negativna.");
            if (x.Rejected > x.Received) throw new TmsException($"Stavka {l.Number}: odbijena količina ne može biti veća od primljene."); if (x.Rejected > 0 && string.IsNullOrWhiteSpace(x.Remark)) throw new TmsException($"Stavka {l.Number}: upišite razlog odbijanja.");
        }
        foreach (var l in n.Lines) { var x = a.Lines!.First(x => x.Number == l.Number); l.Received = x.Received; l.Rejected = x.Rejected; l.Remark = Clean(x.Remark, 500); }
        n.ReceiptNumber = $"PR-{n.Number}{(Attempt(n, DeliveryMessageKind.Receipt) is > 1 and var again ? $"-{again}" : "")}"; n.ReceiptIssuedOn = Day(Now); n.ReceiptUtc = Now;
        if (a.Manual) { Done(n, DeliveryMessageKind.Receipt, null, true); return n; }
        Post(n, DeliveryMessageKind.Receipt, DeliveryNoteXml.ReceiptOf(n, n.ReceiptNumber, Day(Now), Local(n.ReceiptStartedUtc ?? n.ConfirmedUtc ?? Now), Clean(a.Note, 1000) ?? "Prijemnica")); Step(n, "Prijemnica je predata za slanje."); return n;
    }

    /// <summary>Radnja je potvrđena na portalu, ili ju je čovek tamo sam uradio.</summary>
    private void Done(DeliveryNote n, DeliveryMessageKind kind, string? documentId, bool manual, string? eventId = null)
    {
        switch (kind)
        {
            case DeliveryMessageKind.Note: n.OfficialId = documentId ?? n.OfficialId; n.SentUtc = Now; n.Status = DeliveryNoteStatus.Sent; if (n.PaperUtc is not null) n.PaperEnteredUtc = Now; break;
            case DeliveryMessageKind.Cancel: n.Status = DeliveryNoteStatus.Cancelled; break;
            case DeliveryMessageKind.PhysicalReceipt: n.Status = DeliveryNoteStatus.Received; n.ConfirmedUtc ??= Now; break;
            case DeliveryMessageKind.Receipt: n.ReceiptOfficialId = documentId ?? n.ReceiptOfficialId; n.Status = DeliveryNoteRules.Outcome(n.Lines); break;
            case DeliveryMessageKind.ReceiptAccepted: n.ReceiptAnswer = true; break;
            case DeliveryMessageKind.ReceiptRejected: n.ReceiptAnswer = false; n.Status = DeliveryNoteStatus.Rejected; break;
            case DeliveryMessageKind.TransportStart: n.StartedUtc ??= Now; break;
        }
        var what = kind switch
        {
            DeliveryMessageKind.Note => n.PaperUtc is null ? "Otpremnica je na portalu." : "Papirna otpremnica je naknadno uneta u portal.", DeliveryMessageKind.Cancel => "Storno je potvrđen.", DeliveryMessageKind.PhysicalReceipt => "Fizički prijem je potvrđen.",
            DeliveryMessageKind.Receipt => n.Status switch { DeliveryNoteStatus.Accepted => "Prijemnica: sve je prihvaćeno.", DeliveryNoteStatus.Partial => "Prijemnica: prihvaćeno je delimično.", _ => "Prijemnica: roba je odbijena." },
            DeliveryMessageKind.ReceiptAccepted => "Delimičan prijem je prihvaćen.", DeliveryMessageKind.ReceiptRejected => "Delimičan prijem nije prihvaćen, roba se vodi kao odbijena.", _ => "Početak prevoza je potvrđen."
        };
        Step(n, manual ? $"{what} Uneto ručno, po portalu." : n.Simulated ? $"{what} Simulacija, ništa nije poslato." : what, eventId);
    }

    // ----- Pozadina: red za slanje i promene sa portala -----
    /// <summary>Poruke na koje je došao red. Pokušaj se upisuje pre slanja, pa prekid servisa ne pravi drugo slanje bez provere.</summary>
    public List<DeliveryJob> TakeDue(int count = 10)
    {
        if (_gateway.Problem is not null) return new(); var now = Now; var today = Day(now);
        var due = _store.Set<DeliveryMessage>().Where(m => (m.Status == DeliveryMessageStatus.Queued || m.Status == DeliveryMessageStatus.Submitted) && m.NextAttemptUtc <= now).OrderBy(m => m.Id).Take(count).ToList(); var jobs = new List<DeliveryJob>();
        foreach (var m in due)
        {
            jobs.Add(new(m.Id, m.RequestId, m.Xml, m.Status == DeliveryMessageStatus.Submitted, m.Attempts > 0, Day(m.FirstSentUtc ?? now), today));
            if (m.Status == DeliveryMessageStatus.Queued) { m.Attempts++; m.FirstSentUtc ??= now; } m.NextAttemptUtc = now + ErpOutbox.Backoff(Math.Max(1, m.Attempts)) + TimeSpan.FromSeconds(60);
        }
        return jobs;
    }
    public void Report(DeliveryJobResult r)
    {
        var m = _store.Get<DeliveryMessage>(r.Id); if (m.Status is DeliveryMessageStatus.Accepted or DeliveryMessageStatus.Refused) return; var n = _store.Get<DeliveryNote>(m.NoteId);
        if (r.RefusedCode is not null || r.Result?.State == DeliveryRequestState.Failed) { Refuse(m, n, r.RefusedCode ?? r.Result!.Code, r.Error ?? r.Result?.Text); return; }
        if (r.Result?.State == DeliveryRequestState.Done) { m.Status = DeliveryMessageStatus.Accepted; m.Error = null; Done(n, m.Kind, r.Result.DocumentId, false); return; }
        if (r.Submitted) { m.Status = DeliveryMessageStatus.Submitted; m.Error = r.Error; m.NextAttemptUtc = Now.AddSeconds(Now - (m.FirstSentUtc ?? Now) < TimeSpan.FromMinutes(2) ? 5 : 60); return; }
        m.Error = Clean(r.Error, 1000) ?? "Portal nije odgovorio."; m.NextAttemptUtc = Now + ErpOutbox.Backoff(m.Attempts);
    }
    private void Refuse(DeliveryMessage m, DeliveryNote n, string? code, string? text)
    {
        m.Status = DeliveryMessageStatus.Refused; m.ErrorCode = Clean(code, 200); m.Error = Clean(text, 2000); n.ErrorIn = m.Kind; n.ErrorCode = m.ErrorCode; n.ErrorText = m.Error; if (m.Kind == DeliveryMessageKind.Note) n.Status = DeliveryNoteStatus.Error;
        if (m.Kind == DeliveryMessageKind.PhysicalReceipt) n.ConfirmedUtc = null; if (m.Kind == DeliveryMessageKind.Receipt) n.ReceiptUtc = null; Step(n, $"Portal nije prihvatio poruku ({m.ErrorCode ?? "bez šifre"}).");
    }

    /// <summary>Dani za koje treba pročitati promene: od poslednjeg pročitanog do danas.</summary>
    public List<DateOnly> ReadDays() { if (_gateway.Problem is not null) return new(); var today = Day(Now); var from = _store.Set<DeliverySync>().FirstOrDefault()?.ReadTo ?? today; if (from > today) from = today; if (today.DayNumber - from.DayNumber > 31) from = today.AddDays(-31); return Enumerable.Range(0, today.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList(); }
    public void Read(DateOnly? to, string? error) { var s = _store.Set<DeliverySync>().FirstOrDefault() ?? _store.Add(new DeliverySync { ReadTo = Day(Now) }); if (to is { } day) s.ReadTo = day; s.ReadUtc = error is null ? Now : s.ReadUtc; s.Error = Clean(error, 500); }

    private DeliveryNote? Find(DeliveryEvent e, bool outgoing)
    {
        var d = outgoing ? TransactionDirection.Dispatch : TransactionDirection.Receipt; var byId = e.NoteId is null ? null : _store.Set<DeliveryNote>().FirstOrDefault(n => n.Direction == d && n.OfficialId == e.NoteId); if (byId is not null || !outgoing || e.NoteNumber is null) return byId;
        return _store.Set<DeliveryNote>().FirstOrDefault(n => n.Direction == d && n.Number == e.NoteNumber && n.OfficialId == null);
    }
    /// <summary>Promene koje TMS još nije obradio.</summary>
    public List<DeliveryEvent> Fresh(IEnumerable<DeliveryEvent> events, bool outgoing) => events.Where(e => e.Kind != DeliveryEventKind.Other && (Find(e, outgoing) is { } n ? n.History.All(h => h.EventId != e.Id) : !outgoing && e.Kind == DeliveryEventKind.Created)).ToList();

    public void Apply(DeliveryEvent e, bool outgoing, string? xml)
    {
        var n = Find(e, outgoing); if (n is not null && n.History.Any(h => h.EventId == e.Id)) return;
        if (n is null) { if (!outgoing && e.Kind == DeliveryEventKind.Created && xml is not null) Arrived(e, xml); return; }
        switch (e.Kind)
        {
            case DeliveryEventKind.Created: n.OfficialId ??= e.NoteId; if (n.Status is DeliveryNoteStatus.Sending or DeliveryNoteStatus.Paper or DeliveryNoteStatus.Error or DeliveryNoteStatus.Draft) { ClearError(n); foreach (var m in _store.Set<DeliveryMessage>().Where(m => m.NoteId == n.Id && m.Kind == DeliveryMessageKind.Note).ToList()) m.Status = DeliveryMessageStatus.Accepted; Done(n, DeliveryMessageKind.Note, e.NoteId, false, e.Id); } else Seen(); break;
            case DeliveryEventKind.Cancelled when n.Status != DeliveryNoteStatus.Cancelled: Done(n, DeliveryMessageKind.Cancel, null, false, e.Id); break;
            case DeliveryEventKind.Started when n.StartedUtc is null: n.StartedUtc = e.AtUtc; Done(n, DeliveryMessageKind.TransportStart, null, false, e.Id); break;
            case DeliveryEventKind.Confirmed when n.Status == DeliveryNoteStatus.Sent: n.ConfirmedUtc = e.AtUtc; Done(n, DeliveryMessageKind.PhysicalReceipt, null, false, e.Id); break;
            case DeliveryEventKind.ReceiptCreated when outgoing:
                n.ReceiptOfficialId = e.ReceiptId; n.ReceiptNumber = e.ReceiptNumber; n.ReceiptAutomatic = e.Automatic; n.ReceiptUtc = e.AtUtc; n.ReceiptAnswer = null; n.ReceiptIssuedOn = Day(e.AtUtc);
                if (xml is not null) { var r = DeliveryNoteXml.ReadReceipt(xml); n.ReceiptNumber ??= r.Number; n.ReceiptIssuedOn = r.IssuedOn; foreach (var l in n.Lines) if (r.Lines.FirstOrDefault(x => x.Number == l.Number) is { } x) { l.Received = x.Received; l.Rejected = x.Rejected; l.Remark = Clean(x.Remark ?? r.Note, 500); } }
                if (e.Automatic && n.Lines.All(l => l.Rejected is null)) { n.Status = DeliveryNoteStatus.Rejected; Step(n, "Prijemnica je nastala automatski, jer primalac nije odgovorio u roku.", e.Id); } else Done(n, DeliveryMessageKind.Receipt, e.ReceiptId, false, e.Id);
                break;
            case DeliveryEventKind.ReceiptAccepted when n.ReceiptAnswer is null: Done(n, DeliveryMessageKind.ReceiptAccepted, null, false, e.Id); break;
            case DeliveryEventKind.ReceiptRejected when n.ReceiptAnswer is null: Done(n, DeliveryMessageKind.ReceiptRejected, null, false, e.Id); break;
            case DeliveryEventKind.ReceiptCancelled when outgoing: n.Status = DeliveryNoteStatus.Received; n.ReceiptUtc = null; n.ReceiptAnswer = null; n.ReceiptAutomatic = false; foreach (var l in n.Lines) { l.Received = null; l.Rejected = null; l.Remark = null; } Step(n, "Prijemnica je povučena, čeka se nova.", e.Id); break;
            default: Seen(); break;
        }
        void Seen() { if (n.History.LastOrDefault(h => h.EventId is null) is { } last) last.EventId = e.Id; }
    }
    private void Arrived(DeliveryEvent e, string xml)
    {
        var r = DeliveryNoteXml.ReadNote(xml); var partner = r.Sender.TaxId is { } tax ? _store.Set<DeliveryParty>().ToList().FirstOrDefault(p => p.Data.TaxId == tax)?.CompanyId : null;
        // Otpremnicu koju je neko već upisao ručno veza samo dopunjava, da ne postane dvostruka.
        var known = _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Receipt && n.Number == r.Number && n.OfficialId == null && n.Status != DeliveryNoteStatus.Cancelled).ToList().FirstOrDefault(n => partner is null || n.PartnerId == partner);
        if (known is not null) { known.OfficialId = e.NoteId; known.Sender = r.Sender; known.IssuedOn = r.IssuedOn; known.HazardText = r.Hazard; known.Simulated = _gateway.Simulated; Step(known, "Otpremnica je stigla i sa portala.", e.Id); return; }
        var note = _store.Add(new DeliveryNote { Number = r.Number, Direction = TransactionDirection.Receipt, Mode = TransportMode.Truck, PartnerId = partner, Status = DeliveryNoteStatus.Sent, Sender = r.Sender, Receiver = r.Receiver, Carrier = r.Carrier, From = r.From, To = r.To, Transport = r.Transport, Vehicle = Clean(r.Vehicle), DriverFirstName = r.DriverFirstName, DriverLastName = r.DriverLastName, OrderReference = r.OrderReference, Remark = r.Note,
            Lines = r.Lines, HazardText = r.Hazard, CreatedUtc = Now, IssuedOn = r.IssuedOn, PlannedStartUtc = r.StartUtc, PlannedEndUtc = r.EndUtc, SentUtc = e.AtUtc, OfficialId = e.NoteId, Simulated = _gateway.Simulated }); Step(note, "Otpremnica je stigla sa portala.", e.Id);
    }

    /// <summary>Otpremnice sa portala čiji spoljni prikaz još nije sačuvan uz nalog.</summary>
    public List<(int Id, string OfficialId)> WithoutView() { if (_gateway.Simulated || _gateway.Problem is not null) return new(); var since = Now.AddDays(-1); return _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && n.Status == DeliveryNoteStatus.Sent && n.SentUtc >= since && n.ViewAttachmentId == null && n.ShipmentId != null && n.OfficialId != null).OrderBy(n => n.Id).Take(5).ToList().Select(n => (n.Id, n.OfficialId!)).ToList(); }
    public void StoreView(int id, byte[] pdf) { var n = _store.Get<DeliveryNote>(id); if (n.ViewAttachmentId is null && n.ShipmentId is { } s && AttachmentService.Detect(pdf) == "application/pdf") n.ViewAttachmentId = _attachments.Add(nameof(Shipment), s, AttachmentKind.Other, false, $"e-otpremnica {n.Number}.pdf", pdf).Id; }

    // ----- Posao koji se ponavlja -----
    public void Sweep(bool notices = true)
    {
        var settings = Settings(); var now = Now;
        if (settings is { Enabled: true, EnabledUtc: { } since })
        {
            var from = since > now.AddDays(-7) ? since : now.AddDays(-7); var loaded = _store.Set<Transaction>().Where(t => t.EndedUtc >= from && t.Direction == TransactionDirection.Dispatch && !t.Reversed && t.ShipmentId != 0).Select(t => t.ShipmentId).Distinct().ToList();
            if (loaded.Count > 0)
            {
                var done = _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && n.ShipmentId != null && loaded.Contains(n.ShipmentId.Value)).Select(n => n.ShipmentId!.Value).ToList();
                var open = loaded.Except(done).ToList(); foreach (var s in _store.Set<Shipment>().Where(s => open.Contains(s.Id) && (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading) && (s.Status == ShipmentStatus.Loaded || s.Status == ShipmentStatus.Processed)).ToList())
                    if (s.Originals().Any(x => x.LoadedQuantity > 0)) foreach (var n in Create(s.Id)) if (settings.AutoSend && n.Mode == TransportMode.Truck && _gateway.Problem is null && DeliveryNoteRules.Gaps(n).Count == 0) Send(n.Id, new());
            }
        }
        foreach (var n in _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Receipt && n.Status == DeliveryNoteStatus.Sent && n.ReceiptStartedUtc == null).ToList())
        {
            if (n.ShipmentId is null && _store.Set<Shipment>().Where(s => s.SupplierDocumentNumber == n.Number && (s.Type == ShipmentType.TruckReceipt || s.Type == ShipmentType.RailReceipt)).OrderByDescending(s => s.Id).FirstOrDefault() is { } match && (n.PartnerId is null || match.Originals().Any(x => x.PartnerId == n.PartnerId))) { n.ShipmentId = match.Id; Step(n, $"Povezana je sa nalogom prijema {match.Number}."); }
            if (Started(_store.Find<Shipment>(n.ShipmentId)) is { } started) n.ReceiptStartedUtc = started;
        }
        if (notices) foreach (var (n, d) in Deadlines(settings).Where(x => x.Deadline.DueOn <= Day(now).AddDays(settings.WarnDays)))
            _outbound.Internal(NotificationKind.DeadlineDue, $"Otpremnica {n.Number}: {d.Text}", new[] { $"Rok: {d.DueOn:yyyy-MM-dd}" }, new { deliveryNote = n.Number, n.OfficialId, due = d.DueOn, kind = d.Kind.ToString() }, $"delivery-{n.Id}-{d.Kind}-{d.DueOn:yyyyMMdd}");
    }
    public List<(DeliveryNote Note, DeliveryDeadline Deadline)> Deadlines(DeliveryNoteSettings settings) => _store.Set<DeliveryNote>().Where(n => n.Status != DeliveryNoteStatus.Cancelled && n.Status != DeliveryNoteStatus.Accepted && n.Status != DeliveryNoteStatus.Rejected).ToList().Select(n => (n, DeliveryNoteRules.Deadline(n, settings, Day)!)).Where(x => x.Item2 is not null).ToList();

    /// <summary>Zašto vozilo još ne sme napolje; prazno kada sme. Proverava se samo ako je to uključeno u podešavanjima.</summary>
    public string? ExitBlock(Shipment s)
    {
        if (!Settings().ExitWaits || s.Type != ShipmentType.TruckLoading || s.Status is not (ShipmentStatus.Loaded or ShipmentStatus.Processed)) return null;
        var notes = _store.Set<DeliveryNote>().Where(n => n.ShipmentId == s.Id && n.Direction == TransactionDirection.Dispatch && n.Status != DeliveryNoteStatus.Cancelled).ToList();
        return notes.Count == 0 ? $"Izlaz čeka: za nalog {s.Number} nema elektronske otpremnice." : notes.FirstOrDefault(n => !n.Issued) is { } n ? $"Izlaz čeka: otpremnica {n.Number} još nije poslata." : null;
    }
    public IEnumerable<AttentionItem> Attention()
    {
        var settings = Settings(); var today = Day(Now); var now = Now; string To(DeliveryNote n) => $"/e-otpremnice/{n.Id}";
        foreach (var n in _store.Set<DeliveryNote>().Where(n => n.ErrorIn != null && n.Status != DeliveryNoteStatus.Cancelled).ToList()) { var why = DeliveryNoteRules.Explain(n)!; yield return new(AttentionLevel.Now, "delivery-error", $"Otpremnica {n.Number}: {why.Why}", why.Advice, To(n)); }
        foreach (var n in _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && n.Status == DeliveryNoteStatus.Draft).ToList())
        {
            var gaps = DeliveryNoteRules.Gaps(n).Count; var level = settings.ExitWaits ? AttentionLevel.Now : AttentionLevel.Today;
            yield return gaps > 0 ? new(level, "delivery-incomplete", $"Otpremnica {n.Number} nije poslata: nedostaje podataka: {gaps}.", "Otvorite otpremnicu i dopunite označena polja.", To(n)) : new(level, "delivery-unsent", $"Otpremnica {n.Number} je potpuna, a nije poslata.", "Pošaljite je pre nego što vozilo krene.", To(n));
        }
        var fresh = now.AddDays(-7); var unknown = _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && n.Status != DeliveryNoteStatus.Cancelled && n.CreatedUtc >= fresh).ToList().SelectMany(n => n.Lines).Where(l => l.Hazard?.Hazardous is null && Hazard(l.ProductId, l.MaterialId)?.Data.Hazardous is null).Select(l => l.Name).Distinct().Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) yield return new(AttentionLevel.Today, "delivery-hazard", $"Nije rečeno da li je roba opasna za prevoz: {string.Join(", ", unknown)}.", "Otvorite karticu „Opasna roba“, upišite podatke i potvrdite ih.", "/e-otpremnice?deo=opasna");
        foreach (var (n, d) in Deadlines(settings))
        {
            if (d.DueOn < today) yield return new(AttentionLevel.Now, "delivery-late", $"Otpremnica {n.Number}: {d.Text}. Rok je prošao {d.DueOn:yyyy-MM-dd}.", "Uradite to odmah i proverite stanje na portalu.", To(n));
            else if (d.DueOn <= today.AddDays(settings.WarnDays)) yield return new(d.DueOn == today ? AttentionLevel.Now : AttentionLevel.Today, "delivery-due", $"Otpremnica {n.Number}: {d.Text}. Rok je {d.DueOn:yyyy-MM-dd}.", "Otvorite otpremnicu i završite radnju pre isteka roka.", To(n));
            else if (d.Kind == DeliveryDeadlineKind.Answer) yield return new(AttentionLevel.Soon, "delivery-partial", $"Otpremnica {n.Number} je prihvaćena delimično.", "Prihvatite ili odbijte delimičan prijem.", To(n));
        }
        var week = now.AddDays(-7); foreach (var n in _store.Set<DeliveryNote>().Where(n => n.Direction == TransactionDirection.Dispatch && n.Status == DeliveryNoteStatus.Rejected && n.ReceiptUtc >= week).ToList()) yield return new(AttentionLevel.Today, "delivery-rejected", $"Otpremnica {n.Number} je odbijena.", DeliveryNoteRules.Explain(n)!.Advice, To(n));
        var stuck = now.AddMinutes(-15); foreach (var m in _store.Set<DeliveryMessage>().Where(m => (m.Status == DeliveryMessageStatus.Queued || m.Status == DeliveryMessageStatus.Submitted) && m.CreatedUtc <= stuck).ToList()) if (_store.Find<DeliveryNote>(m.NoteId) is { } n) yield return new(AttentionLevel.Now, "delivery-stuck", $"Otpremnica {n.Number}: portal ne odgovara duže od 15 minuta.", "Proverite vezu. Ako vozilo mora da krene, izdajte papirnu otpremnicu.", To(n));
        if (_store.Set<DeliverySync>().FirstOrDefault()?.Error is not null) yield return new(AttentionLevel.Today, "delivery-read", "Promene sa portala otpremnica se ne čitaju.", "Proverite vezu i ključ za portal.", "/e-otpremnice");
    }

    // ----- Proba -----
    /// <summary>Glumi primaoca ili dobavljača. Postoji samo u simulaciji.</summary>
    public void Trial(int id, string step)
    {
        var trial = _trial.FirstOrDefault() ?? throw new TmsException("Proba postoji samo u simulaciji.", 404); var n = _store.Get<DeliveryNote>(id); Allow(n.Simulated && n.Outgoing && n.Status is DeliveryNoteStatus.Sent or DeliveryNoteStatus.Received);
        if (step == "confirm") { trial.Confirm(n); return; } if (step is not ("accept" or "partial" or "reject")) throw new TmsException("Nepoznat korak probe.");
        trial.Receipt(n, n.Lines.Select((l, i) => new DeliveryNoteLine { Number = l.Number, Name = l.Name, Code = l.Code, Density15 = l.Density15, Excise = l.Excise, Received = l.Quantity, Rejected = step == "reject" ? l.Quantity : step == "partial" && i == 0 ? Math.Round(l.Quantity / 10, 0) : 0, Remark = step == "reject" || step == "partial" && i == 0 ? "Izmišljen razlog za probu" : null }).ToList());
    }
}
