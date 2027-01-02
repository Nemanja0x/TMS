using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tms.Domain;

namespace Tms.Application;

public record LateLine(int SegmentNumber, int ArmId, decimal NetVolumeL15, decimal? GrossVolumeL, decimal? MassKg, decimal DensityKgM3, decimal TemperatureC);
/// <summary>Vremena su po satu terminala, kako piše na papiru.</summary>
public record LateInput(int ShipmentId, string PaperNumber, string Reason, DateTime Started, DateTime Ended, List<LateLine> Lines);

/// <summary>
/// Rad bez sistema: spisak koji se štampa unapred i naknadni unos onoga što je utovareno po papiru.
/// Naknadni unos ne proverava da li sme da se toči, jer je roba već otišla; ono što bi zaustavio zapisuje kao nalaz.
/// </summary>
public class ContinuityService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly LoadingService _loading; private readonly BalanceService _balance;
    private readonly CredentialService _credentials; private readonly QualityService _quality; private readonly DocumentService _documents; private readonly StockService _stock; private readonly QueueService _queue;
    public ContinuityService(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, LoadingService loading, BalanceService balance, CredentialService credentials, QualityService quality, DocumentService documents, StockService stock, QueueService queue)
    { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _loading = loading; _balance = balance; _credentials = credentials; _quality = quality; _documents = documents; _stock = stock; _queue = queue; }

    public async Task<LateEntry> EnterAsync(LateInput input, CancellationToken ct = default)
    {
        Guard.Required(input.PaperNumber, "Broj papirnog listića"); Guard.Required(input.Reason, "Razlog"); var s = _store.Get<Shipment>(input.ShipmentId); var paper = input.PaperNumber.Trim();
        if (s.Type != ShipmentType.TruckLoading || s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict("Naknadno se unosi samo nalog za utovar kamiona koji još nije utovaren.");
        if (_queue.OpenEntryFor(s.Id) is not null) throw TmsException.Conflict("Nalog je u redu čekanja; prvo ga uklonite iz reda.");
        if (_store.Set<LateEntry>().Any(e => e.PaperNumber == paper)) throw TmsException.Conflict($"Listić {paper} je već unet.");
        DateTime from = _terminal.ToUtc(input.Started), to = _terminal.ToUtc(input.Ended);
        if (to <= from) throw new TmsException("Kraj utovara je pre početka."); if (to > _journal.Now) throw new TmsException("Kraj utovara je u budućnosti."); if (to - from > TimeSpan.FromHours(24)) throw new TmsException("Jedan utovar ne može trajati duže od 24 sata.");
        // Sve se proverava pre prvog upisa, da polovina listića ne ostane proknjižena.
        if (input.Lines is null || input.Lines.Count == 0) throw new TmsException("Unesite bar jednu komoru.");
        if (input.Lines.GroupBy(l => l.SegmentNumber).Any(g => g.Count() > 1)) throw new TmsException("Ista komora je uneta dvaput."); var checkedLines = new List<(LateLine Line, Arm Arm)>();
        foreach (var l in input.Lines)
        {
            var seg = s.Loadable().FirstOrDefault(x => x.Number == l.SegmentNumber) ?? throw new TmsException("Segment ne postoji ili nije točiv (koristite kontrolni segment)."); var arm = _store.Get<Arm>(l.ArmId);
            if (arm.ProductId != seg.ProductId) throw new TmsException($"Ruka {arm.Name} ne toči proizvod sa segmenta.");
            Guard.Positive(l.NetVolumeL15, "Zapremina L15"); if (l.DensityKgM3 is < 500 or > 1200) throw new TmsException("Gustina mora biti između 500 i 1200 kg/m3."); checkedLines.Add((l, arm));
        }
        var findings = _credentials.Problems(s); if (s.ValidTo is { } valid && valid < from) findings.Add("Nalogu je u to vreme istekao rok važenja.");
        foreach (var tank in checkedLines.SelectMany(x => x.Arm.Tanks).Select(t => t.TankId).Distinct().ToList().Select(t => _store.Find<Tank>(t)).OfType<Tank>()) if (_quality.TankState(tank) is { CanLoad: false } q) findings.Add($"Rezervoar {tank.Name}: kvalitet robe nije odobren.");
        foreach (var (l, arm) in checkedLines) await _loading.ManualAsync(s.Id, l.SegmentNumber, arm.Id, new ManualQuantity(l.NetVolumeL15, l.GrossVolumeL ?? l.NetVolumeL15, l.MassKg ?? Math.Round(l.NetVolumeL15 * l.DensityKgM3 / 1000m, 1), l.DensityKgM3, l.TemperatureC, true, from, to, true), ct);
        var entry = _store.Add(new LateEntry { ShipmentId = s.Id, PaperNumber = paper, Reason = input.Reason.Trim(), StartedUtc = from, EndedUtc = to, QuantityL15 = input.Lines.Sum(l => l.NetVolumeL15), EnteredUtc = _journal.Now, EnteredBy = _journal.Operator, Findings = findings });
        _journal.Write(LogCategory.Operator, $"Nalog {s.Number}: naknadno unet utovar po listiću {paper}, {entry.QuantityL15:0} L15. Razlog: {entry.Reason}", s.Id);
        foreach (var f in findings) _journal.Write(LogCategory.System, f, s.Id);
        // Dan u kom je točeno je možda već zaključen: računa se ponovo, osim ako ga je neko već pregledao.
        _balance.Recalculate(from);
        return entry;
    }

    /// <summary>Otvoreni nalozi za utovar sa praznim poljima za upis; ne čuva se među dokumentima.</summary>
    public (string Title, string Html) OutageList()
    {
        var now = _journal.Now; string E(string? s) => WebUtility.HtmlEncode(s ?? ""); string N(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);
        var title = _documents.L("Spisak za rad bez sistema"); var html = new StringBuilder($"<h1>{E(title)}</h1><p>{E(_terminal.Current().Name)} · {_terminal.ToLocal(now):dd.MM.yyyy. HH:mm}</p>");
        foreach (var s in _store.Set<Shipment>().Where(s => s.Type == ShipmentType.TruckLoading && (s.Status == ShipmentStatus.Created || s.Status == ShipmentStatus.PartiallyLoaded)).OrderBy(s => s.Id).Take(200).ToList())
        {
            var problems = _credentials.Problems(s); html.Append($"<h2>{E(s.Number)} · {E(_dir.Registration(s))} · {E(_dir.Name<Person>(s.DriverId))}</h2>"); if (problems.Count > 0) html.Append($"<p>{E(string.Join(" ", problems.Select(_documents.L)))}</p>");
            html.Append(_documents.Table(new[] { "Komora", "Proizvod", "Kupac", "Naručeno L15", "Ruka", "Utočeno L15", "Gustina kg/m3", "Temperatura °C", "Od", "Do" },
                s.Loadable().Where(x => x.LoadedQuantity <= 0).OrderBy(x => x.CompartmentNo).Select(x => new[] { x.CompartmentNo.ToString(CultureInfo.InvariantCulture), _dir.Name<Product>(x.ProductId), x.IsControl ? string.Join(", ", s.Segments.Where(y => y.ControlNumber == x.Number).Select(y => _dir.Name<Company>(y.PartnerId)).Distinct()) : _dir.Name<Company>(x.PartnerId), N(x.OrderedQuantity), "", "", "", "", "", "" })));
        }
        html.Append($"<h2>{E(_documents.L("Rezervoari"))}</h2>").Append(_documents.Table(new[] { "Rezervoar", "Roba", "Knjiženo L15" }, _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(t => new[] { t.Name, _dir.Name<Material>(t.MaterialId), N(_stock.Booked(t.Id)) })));
        return (title, html.ToString());
    }
}

// ---------- Terminal i centar ----------
public class CenterOptions
{
    /// <summary>Adresa centra; prazno: terminal radi samostalno.</summary>
    public string Url { get; set; } = "";
    public string Key { get; set; } = "";
    public int IntervalSeconds { get; set; } = 15;
    public bool AllowHttp { get; set; }
    public bool Enabled => !string.IsNullOrWhiteSpace(Url);
}
public record CenterTankState(string Name, string? Material, decimal VolumeL, decimal CapacityL);
public record CenterState(string Name, int OpenShipments, int InQueue, int LoadsToday, decimal LoadedTodayL15, List<CenterTankState> Tanks, CenterMore? More = null);
public record CenterLine(string Shipment, string? ExternalId, TransactionDirection Direction, string? Vehicle, string? Partner, string? Goods, decimal QuantityL15, decimal MassKg, DateTime CompletedUtc);
public record CenterLoadMessage(string Key, List<CenterLine> Lines);
public record CenterAnswer(string OrderKey, bool Ok, string? Result);
public record CenterRequest(CenterState State, List<CenterLoadMessage> Loads, List<CenterAnswer> Answers);
public record CenterDelivery(string Key, ErpLoadingOrder Order);
public record CenterReply(List<string> Accepted, List<string> Answered, List<CenterDelivery> Orders);
public record CenterStatus(bool Enabled, string Url, DateTime? LastOkUtc, string? LastError, int Waiting, List<CenterInbox> Orders);

public interface ICenterClient { Task<CenterReply> ExchangeAsync(CenterRequest request, CancellationToken ct = default); }
/// <summary>Ishod poslednjeg javljanja centru; ne čuva se, jer posle pokretanja važi tek novo javljanje.</summary>
public class CenterLinkState { public DateTime? LastOkUtc { get; set; } public string? LastError { get; set; } public int Failures { get; set; } }

/// <summary>Strana terminala: red poruka za centar. Terminal nikada ne čeka centar; kada veze nema, poruke se skupljaju.</summary>
public class CenterOutbox
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly CenterOptions _options;
    public CenterOutbox(ITmsStore store, Journal journal, Directory dir, Microsoft.Extensions.Options.IOptions<CenterOptions> options) { _store = store; _journal = journal; _dir = dir; _options = options.Value; }
    private void Add(List<CenterLine> lines)
    {
        if (!_options.Enabled || lines.Count == 0) return;
        _store.Add(new CenterMessage { Key = Guid.NewGuid().ToString("N"), Payload = JsonSerializer.Serialize(lines, Json), CreatedUtc = _journal.Now });
    }
    public void Completed(Shipment s)
    {
        if (!_options.Enabled) return; var loading = s.Type is ShipmentType.TruckLoading or ShipmentType.RailLoading;
        Add(s.Originals().Select(x => new CenterLine(s.Number, s.ExternalId, loading ? TransactionDirection.Dispatch : TransactionDirection.Receipt, _dir.Registration(s), _dir.Name<Company>(x.PartnerId), _store.Find<Product>(x.ProductId)?.Name ?? _store.Find<Material>(x.MaterialId)?.Name,
            x.LoadedQuantity > 0 ? x.LoadedQuantity : loading ? 0 : x.BookedVolumeL15 ?? x.OrderedQuantity, x.LoadedMassKg > 0 ? x.LoadedMassKg : x.BookedMassKg ?? 0, _journal.Now)).Where(l => l.QuantityL15 > 0).ToList());
    }
    public void Completed(BulkMovement m, bool reversed)
    {
        if (!_options.Enabled) return;
        Add(new() { new CenterLine(m.Number, null, m.Direction, m.Source == BulkSource.Vessel ? _dir.Name<Vessel>(_store.Find<VesselCall>(m.SourceId)?.VesselId) : _dir.Name<Pipeline>(_store.Find<PipelineBatch>(m.SourceId)?.PipelineId), _dir.Name<Company>(m.OwnerId), _dir.Name<Material>(m.MaterialId), (m.BookedL15 ?? 0) * (reversed ? -1 : 1), (m.BookedKg ?? 0) * (reversed ? -1 : 1), m.EndedUtc ?? _journal.Now) });
    }
}
public class CenterNodeService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly StockService _stock; private readonly ErpInboundService _erp; private readonly CenterOptions _options; private readonly CenterLinkState _link; private readonly SiteReporter _reporter;
    public CenterNodeService(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, StockService stock, ErpInboundService erp, Microsoft.Extensions.Options.IOptions<CenterOptions> options, CenterLinkState link, SiteReporter reporter) { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _stock = stock; _erp = erp; _options = options.Value; _link = link; _reporter = reporter; }

    public CenterRequest Build()
    {
        var today = _terminal.ToUtc(_terminal.ToLocal(_journal.Now).Date); var loaded = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= today).ToList();
        var state = new CenterState(_terminal.Current().Name, _store.Set<Shipment>().Count(s => s.Status != ShipmentStatus.Processed && s.Status != ShipmentStatus.Cancelled), _store.Set<QueueEntry>().Count(q => q.Status == QueueStatus.Waiting), loaded.Select(t => t.ShipmentId).Distinct().Count(), loaded.Sum(t => t.NetVolumeL15),
            _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(t => new CenterTankState(t.Name, _dir.Name<Material>(t.MaterialId), _stock.Booked(t.Id), t.CapacityL)).ToList(), _reporter.Build());
        return new(state, _store.Set<CenterMessage>().Where(m => m.SentUtc == null).OrderBy(m => m.Id).Take(100).ToList().Select(m => new CenterLoadMessage(m.Key, JsonSerializer.Deserialize<List<CenterLine>>(m.Payload, CenterOutbox.Json)!)).ToList(),
            _store.Set<CenterInbox>().Where(i => !i.Reported).OrderBy(i => i.Id).Take(100).ToList().Select(i => new CenterAnswer(i.OrderKey, i.Ok, i.Result)).ToList());
    }
    /// <summary>Upisuje šta je centar preuzeo. Poruke se čuvaju još 30 dana, radi provere.</summary>
    public void Confirm(CenterReply reply)
    {
        foreach (var m in _store.Set<CenterMessage>().Where(m => m.SentUtc == null && reply.Accepted.Contains(m.Key)).ToList()) m.SentUtc = _journal.Now;
        foreach (var i in _store.Set<CenterInbox>().Where(i => !i.Reported && reply.Answered.Contains(i.OrderKey)).ToList()) i.Reported = true;
        var old = _journal.Now.AddDays(-30); _store.RemoveWhere<CenterMessage>(m => m.SentUtc != null && m.SentUtc < old);
    }
    public bool Known(string key) => _store.Set<CenterInbox>().Any(i => i.OrderKey == key);
    public async Task ImportAsync(CenterDelivery d, CancellationToken ct = default)
    {
        if (Known(d.Key)) return; var s = await _erp.ImportLoadingAsync(d.Order, ct);
        _store.Add(new CenterInbox { OrderKey = d.Key, Ok = true, Result = s.Number, AtUtc = _journal.Now });
    }
    public void Refuse(CenterDelivery d, string reason) { if (!Known(d.Key)) { _store.Add(new CenterInbox { OrderKey = d.Key, Ok = false, Result = reason, AtUtc = _journal.Now }); _journal.Write(LogCategory.Erp, $"Nalog {d.Order.ShipmentNumber} iz centra nije prihvaćen: {reason}"); } }
    public CenterStatus Status() => new(_options.Enabled, _options.Url, _link.LastOkUtc, _link.LastError, _store.Set<CenterMessage>().Count(m => m.SentUtc == null), _store.Set<CenterInbox>().OrderByDescending(i => i.Id).Take(50).ToList());
}

/// <summary>Strana centra: prima stanje i otpreme sa terminala i čuva naloge dok ih terminal ne preuzme.</summary>
public class CenterService
{
    private readonly ITmsStore _store; private readonly Journal _journal;
    public CenterService(ITmsStore store, Journal journal) { _store = store; _journal = journal; }

    public CenterReply Receive(string site, CenterRequest r)
    {
        Guard.Required(site, "Oznaka terminala"); var x = _store.Set<CenterSite>().FirstOrDefault(y => y.Code == site) ?? _store.Add(new CenterSite { Code = site, Name = site });
        x.Name = string.IsNullOrWhiteSpace(r.State.Name) ? site : r.State.Name; x.LastSeenUtc = _journal.Now; x.OpenShipments = r.State.OpenShipments; x.InQueue = r.State.InQueue; x.LoadsToday = r.State.LoadsToday; x.LoadedTodayL15 = r.State.LoadedTodayL15; SitesService.Store(_store, site, r.State.More, _journal.Now);
        x.Tanks = r.State.Tanks.Select(t => new CenterTank { Name = t.Name, Material = t.Material, VolumeL = t.VolumeL, CapacityL = t.CapacityL }).ToList();
        foreach (var m in r.Loads)
        {
            // Ista poruka stiže ponovo kada je odgovor izgubljen: potvrđuje se, a ne upisuje drugi put.
            if (_store.Set<CenterLoad>().Any(l => l.Site == site && l.MessageKey == m.Key)) continue;
            foreach (var l in m.Lines) _store.Add(new CenterLoad { MessageKey = m.Key, Site = site, Shipment = l.Shipment, ExternalId = l.ExternalId, Direction = l.Direction, Vehicle = l.Vehicle, Partner = l.Partner, Goods = l.Goods, QuantityL15 = l.QuantityL15, MassKg = l.MassKg, CompletedUtc = DateTime.SpecifyKind(l.CompletedUtc, DateTimeKind.Utc) });
        }
        foreach (var a in r.Answers)
            if (_store.Set<CenterOrder>().FirstOrDefault(o => o.Site == site && o.Key == a.OrderKey && o.Status == CenterOrderStatus.Waiting) is { } o) { o.Status = a.Ok ? CenterOrderStatus.Accepted : CenterOrderStatus.Refused; o.Result = a.Result; o.AnsweredUtc = _journal.Now; }
        var answered = r.Answers.Select(a => a.OrderKey).ToHashSet();
        return new(r.Loads.Select(m => m.Key).ToList(), answered.ToList(), _store.Set<CenterOrder>().Where(o => o.Site == site && o.Status == CenterOrderStatus.Waiting).OrderBy(o => o.Id).Take(50).ToList().Select(o => new CenterDelivery(o.Key, JsonSerializer.Deserialize<ErpLoadingOrder>(o.Payload, CenterOutbox.Json)!)).ToList());
    }
    public CenterOrder Send(string site, ErpLoadingOrder order)
    {
        Guard.Required(order.ShipmentNumber, "shipmentNumber"); if (!_store.Set<CenterSite>().Any(x => x.Code == site)) throw TmsException.NotFound("Terminal");
        // Novija verzija istog naloga zamenjuje onu koju terminal još nije preuzeo.
        foreach (var old in _store.Set<CenterOrder>().Where(o => o.Site == site && o.ShipmentNumber == order.ShipmentNumber && o.Status == CenterOrderStatus.Waiting).ToList()) _store.Remove(old);
        return _store.Add(new CenterOrder { Key = Guid.NewGuid().ToString("N"), Site = site, ShipmentNumber = order.ShipmentNumber, Payload = JsonSerializer.Serialize(order, CenterOutbox.Json), CreatedUtc = _journal.Now });
    }
}
