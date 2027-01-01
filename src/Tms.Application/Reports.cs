using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum ReportValue { Text, Number, Time }
public record ReportColumn(string Title, ReportValue Kind = ReportValue.Text, bool Total = false);
public record ReportInfo(string Id, string Title, string Description, bool HasPeriod);
/// <summary>Izveštaj spreman za prikaz: vremena su po satu terminala, a zbirovi stoje za kolone koje imaju smisla da se saberu.</summary>
public record Report(string Id, string Title, DateTime? From, DateTime? To, List<ReportColumn> Columns, List<List<object?>> Rows, List<object?>? Totals);
public record ReportFilter(DateOnly From, DateOnly To, int? CustomerId = null, int? ProductId = null);

/// <summary>Izveštaji o radu terminala za zadati period. Svi se čitaju iz istih transakcija iz kojih se vode i zalihe.</summary>
public class ReportService
{
    private readonly ITmsStore _store; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly LiftingService _lifting; private readonly Journal _journal; private readonly OwnershipService _ownership;
    private readonly ExciseService _excise; private readonly BioService _bio;
    public ReportService(ITmsStore store, Directory dir, TerminalService terminal, LiftingService lifting, Journal journal, OwnershipService ownership, ExciseService excise, BioService bio)
    { _excise = excise; _bio = bio; _ownership = ownership; _store = store; _dir = dir; _terminal = terminal; _lifting = lifting; _journal = journal; }

    public static readonly IReadOnlyList<ReportInfo> All = new ReportInfo[]
    {
        new("loads", "Utovar po otpremnici", "Svaka utovarena stavka: kupac, proizvod, vozilo, količine.", true),
        new("by-product", "Utovar po proizvodu", "Zbir utovara po proizvodu i načinu otpreme.", true),
        new("by-customer", "Utovar po kupcu", "Zbir utovara po kupcu i proizvodu.", true),
        new("by-arm", "Utovar po utakačkoj ruci", "Količina, broj točenja i prosečan protok svake ruke.", true),
        new("by-tank", "Izdato po rezervoaru", "Koliko je iz kog rezervoara izdato, po materijalu.", true),
        new("additives", "Aditivi i markeri", "Utrošak aditiva i markera po rezervoaru, i količina goriva u koju su dodati.", true),
        new("receipts", "Prijem robe", "Primljene količine po nalogu, dobavljaču i rezervoaru, sa razlikom prema deklarisanoj količini.", true),
        new("planned", "Planirane količine", "Nalozi koji nisu utovareni: koliko čega tek treba da se izda.", false),
        new("cancelled", "Poništeni nalozi", "Nalozi poništeni u periodu.", true),
        new("turnaround", "Vreme na terminalu", "Čekanje, ulazak i utovar po vozilu.", true),
        new("overrides", "Premošćenja", "Svako premošćenje blokade i njegov razlog.", true),
        new("adjustments", "Gubici i dobici", "Knjiženja poravnanja zaliha po rezervoaru.", true),
        new("stock", "Stanje zaliha", "Trenutno knjiženo stanje po vlasniku, materijalu i rezervoaru.", false),
        new("owners", "Promet po vlasniku", "Početno stanje, prijem, otprema, prenosi, poravnanja i završno stanje svakog vlasnika po materijalu.", true),
        new("balance", "Dnevni bilans", "Zaključeni dani po rezervoaru: početno stanje, promet, završno stanje, razlika i dozvoljena razlika.", true),
        new("calibrations", "Baždarenja merila", "Baždarenja u periodu: zatečena greška, faktori, količina od prethodnog baždarenja i uticaj greške na nju.", true),
        new("bulk", "Brod i cevovod", "Svaki pretovar broda i serija cevovoda: količina po rezervoaru, po merilu i proknjižena.", true),
        new("excise", "Obračun akcize", "Izdato u promet i otpremljeno u odloženom plaćanju po proizvodu i stopi, u jedinici prijave.", true),
        new("excise-documents", "Akcizna dokumenta", "Dokumenti otvoreni u periodu: oznaka, količina, stanje i rok za izveštaj o prijemu.", true),
        new("bio", "Bilans mase biogoriva", "Primljene i izdate potvrde po vlasniku i vrsti biogoriva i koliko ih pokriva roba.", true),
        new("quotas", "Iskorišćenost kvota", "Utovareno, rezervisano i preostalo po kvoti u tekućem periodu.", false),
    };

    /// <summary>Izvršava izveštaj sa zadatom oznakom iz spiska <see cref="All"/>.</summary>
    public Report Run(string id, ReportFilter f)
    {
        var info = All.FirstOrDefault(r => r.Id == id) ?? throw TmsException.NotFound("Izveštaj");
        if (f.To < f.From) throw new TmsException("Kraj perioda je pre početka.");
        if (f.To.DayNumber - f.From.DayNumber > 366) throw new TmsException("Period može biti najviše godinu dana.");
        var from = _terminal.ToUtc(f.From.ToDateTime(TimeOnly.MinValue)); var to = _terminal.ToUtc(f.To.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var (columns, rows) = id switch
        {
            "loads" => Loads(from, to, f), "by-product" => ByProduct(from, to, f), "by-customer" => ByCustomer(from, to, f), "by-arm" => ByArm(from, to, f), "by-tank" => ByTank(from, to, f, false), "additives" => ByTank(from, to, f, true),
            "receipts" => Receipts(from, to), "planned" => Planned(f), "cancelled" => Cancelled(from, to), "turnaround" => Turnaround(from, to), "overrides" => Overrides(from, to), "adjustments" => Adjustments(from, to),
            "stock" => Stock(), "owners" => Owners(from, to), "balance" => Balance(f), "calibrations" => Calibrations(from, to), "bulk" => Bulk(from, to), "excise" => ExciseReturn(f), "excise-documents" => ExciseDocuments(from, to), "bio" => Bio(f), _ => Quotas()
        };
        List<object?>? totals = null;
        if (rows.Count > 0 && columns.Any(c => c.Total))
            totals = columns.Select((c, i) => c.Total ? (object?)rows.Sum(r => r[i] switch { decimal d => d, int n => n, _ => 0m }) : null).ToList();
        return new Report(info.Id, info.Title, info.HasPeriod ? f.From.ToDateTime(TimeOnly.MinValue) : null, info.HasPeriod ? f.To.ToDateTime(TimeOnly.MinValue) : null, columns, rows, totals);
    }

    private static ReportColumn T(string title) => new(title);
    private static ReportColumn N(string title, bool total = true) => new(title, ReportValue.Number, total);
    private static ReportColumn D(string title) => new(title, ReportValue.Time);
    private object? Local(DateTime? utc) => utc is null ? null : _terminal.ToLocal(utc.Value);
    private static object? R(decimal? v, int digits = 1) => v is null ? null : Math.Round(v.Value, digits);

    private sealed record Loaded(Shipment S, Segment X, List<Transaction> Tx, DateTime EndedUtc);
    /// <summary>
    /// Utovarene stavke u periodu, po trenutku završetka točenja. Stavka je originalni segment: kada je više naloga točeno u istu komoru,
    /// svaki nosi svoj deo, pa se zbir po kupcu slaže sa otpremnicama.
    /// </summary>
    private List<Loaded> LoadedItems(DateTime from, DateTime to, ReportFilter f)
    {
        var tx = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= from && t.EndedUtc < to).ToList();
        var ids = tx.Select(t => t.ShipmentId).ToHashSet();
        var shipments = _store.Set<Shipment>().Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id);
        // Nalog točen iz više puta: stavka pripada periodu u kom je završena, da se ne bi pojavila dvaput.
        var all = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && ids.Contains(t.ShipmentId)).ToList().ToLookup(t => (t.ShipmentId, t.SegmentNumber));
        return shipments.Values.SelectMany(s => s.Originals().Where(x => x.LoadedQuantity > 0).Select(x => (S: s, X: x, Tx: all[(s.Id, x.ControlNumber ?? x.Number)].OrderBy(t => t.EndedUtc).ToList())))
            .Where(x => x.Tx.Count > 0 && x.Tx[^1].EndedUtc >= from && x.Tx[^1].EndedUtc < to && (f.CustomerId is null || x.X.PartnerId == f.CustomerId) && (f.ProductId is null || x.X.ProductId == f.ProductId))
            .Select(x => new Loaded(x.S, x.X, x.Tx, x.Tx[^1].EndedUtc)).OrderBy(x => x.EndedUtc).ThenBy(x => x.S.Id).ThenBy(x => x.X.Number).ToList();
    }
    private static string Mode(Shipment s) => s.Type is ShipmentType.RailLoading or ShipmentType.RailReceipt ? "Železnica" : "Drum";
    /// <summary>Kod železnice važi vaga (knjižena količina), a ne merilo.</summary>
    private static decimal Net(Segment x) => x.BookedVolumeL15 ?? x.LoadedQuantity;
    private static decimal Mass(Segment x) => x.BookedMassKg ?? x.LoadedMassKg;

    private (List<ReportColumn>, List<List<object?>>) Loads(DateTime from, DateTime to, ReportFilter f) => (
        new() { D("Završeno"), T("Nalog"), T("Stavka"), T("Kupac"), T("Proizvod"), T("Vozilo"), T("Vozač"), T("Prevoznik"), T("Komora"), N("Naručeno L15"), N("Utovareno L15"), N("Zapremina L"), N("Masa kg"), N("Temperatura °C", false), T("Porudžbina") },
        LoadedItems(from, to, f).Select(i => new List<object?> { Local(i.EndedUtc), i.S.Number, i.X.Number.ToString(), _dir.Name<Company>(i.X.PartnerId), _dir.Name<Product>(i.X.ProductId), _dir.Registration(i.S), _dir.Name<Person>(i.S.DriverId), _dir.Name<Company>(i.S.CarrierId),
            i.X.CompartmentNo.ToString(), i.X.OrderedQuantity, R(Net(i.X)), R(i.X.LoadedGrossL), R(Mass(i.X)), R(i.Tx[^1].TemperatureC), _store.Find<Order>(i.X.OrderId)?.ExternalId }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Bulk(DateTime from, DateTime to) => (
        new() { D("Završeno"), T("Broj"), T("Način otpreme"), T("Smer"), T("Brod ili cevovod"), T("Roba"), T("Vlasnik"), T("Rezervoar"), N("Po rezervoaru L15"), N("Po merilu L15"), N("Proknjiženo L15"), N("Masa kg") },
        _store.Set<BulkMovement>().Where(m => m.Status == BulkStatus.Completed && m.EndedUtc >= from && m.EndedUtc < to).OrderBy(m => m.EndedUtc).ToList().Select(m => new List<object?>
        {
            Local(m.EndedUtc), m.Number, m.Source == BulkSource.Vessel ? "Brod" : "Cevovod", m.Direction == TransactionDirection.Receipt ? "Prijem" : "Otprema",
            m.Source == BulkSource.Vessel ? _dir.Name<Vessel>(_store.Find<VesselCall>(m.SourceId)?.VesselId) : _dir.Name<Pipeline>(_store.Find<PipelineBatch>(m.SourceId)?.PipelineId),
            _dir.Name<Material>(m.MaterialId), _dir.Name<Company>(m.OwnerId), _dir.Name<Tank>(m.TankId), R(m.TankL15), R(m.MeterL15), R(m.BookedL15), R(m.BookedKg)
        }).ToList());

    private (List<ReportColumn>, List<List<object?>>) ExciseReturn(ReportFilter f) => (
        new() { T("Proizvod"), T("Poreska oznaka"), T("Jedinica prijave"), N("Izdato u promet"), N("U odloženom plaćanju"), N("Stopa za 1000", false), N("Akciza") },
        _excise.Return(f.From, f.To).Lines.Select(l => new List<object?> { l.Product, l.FiscalCode, l.Unit switch { FiscalUnit.L20 => "L 20 °C", FiscalUnit.Gal60 => "gal 60 °F", _ => "L 15 °C" }, l.Released, l.Suspended, l.Rate, l.Duty }).ToList());

    private (List<ReportColumn>, List<List<object?>>) ExciseDocuments(DateTime from, DateTime to) => (
        new() { D("Otvoren"), T("Broj"), T("Oznaka"), T("Smer"), T("Partner"), T("Roba"), T("Poreska oznaka"), N("Količina L15"), N("Masa kg"), N("Primljeno L15"), T("Stanje"), T("Izveštaj do") },
        _store.Set<ExciseDocument>().Where(d => d.CreatedUtc >= from && d.CreatedUtc < to).OrderBy(d => d.Id).ToList().Select(d => new List<object?>
        {
            Local(d.CreatedUtc), d.Number, d.OfficialNumber, d.Direction == TransactionDirection.Receipt ? "Prijem" : "Otprema", _dir.Name<Company>(d.PartnerId), d.ProductId is not null ? _dir.Name<Product>(d.ProductId) : _dir.Name<Material>(d.MaterialId), d.FiscalCode, R(d.QuantityL15), R(d.MassKg), R(d.ReceivedL15),
            d.Status switch { ExciseStatus.Draft => "bez oznake", ExciseStatus.Accepted => "ima oznaku", ExciseStatus.Received => "zaključen", _ => "poništen" }, d.ReportDue?.ToString("yyyy-MM-dd")
        }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Bio(ReportFilter f) => (
        new() { T("Vlasnik"), T("Biogorivo"), N("Početno"), N("Primljeno"), N("Izdato kupcima"), N("Preostale potvrde"), N("Biogoriva u rezervoarima"), N("Bez pokrića u robi") },
        _bio.Balance(f.From, f.To).Select(b => new List<object?> { b.Owner, DocumentService.Bio(b.Kind), b.Opening, b.Received, b.Claimed, b.Closing, b.Physical, b.Excess }).ToList());

    private (List<ReportColumn>, List<List<object?>>) ByProduct(DateTime from, DateTime to, ReportFilter f) => (
        new() { T("Proizvod"), T("Način otpreme"), N("Stavki"), N("Utovareno L15"), N("Zapremina L"), N("Masa kg") },
        LoadedItems(from, to, f).GroupBy(i => (Product: _dir.Name<Product>(i.X.ProductId), Mode: Mode(i.S))).OrderBy(g => g.Key.Product).ThenBy(g => g.Key.Mode)
            .Select(g => new List<object?> { g.Key.Product, g.Key.Mode, g.Count(), R(g.Sum(i => Net(i.X))), R(g.Sum(i => i.X.LoadedGrossL)), R(g.Sum(i => Mass(i.X))) }).ToList());

    private (List<ReportColumn>, List<List<object?>>) ByCustomer(DateTime from, DateTime to, ReportFilter f) => (
        new() { T("Kupac"), T("Proizvod"), N("Stavki"), N("Utovareno L15"), N("Masa kg") },
        LoadedItems(from, to, f).GroupBy(i => (Customer: _dir.Name<Company>(i.X.PartnerId), Product: _dir.Name<Product>(i.X.ProductId))).OrderBy(g => g.Key.Customer).ThenBy(g => g.Key.Product)
            .Select(g => new List<object?> { g.Key.Customer, g.Key.Product, g.Count(), R(g.Sum(i => Net(i.X))), R(g.Sum(i => Mass(i.X))) }).ToList());

    private List<Transaction> Dispatches(DateTime from, DateTime to, ReportFilter f) => _store.Set<Transaction>()
        .Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.EndedUtc >= from && t.EndedUtc < to && (f.ProductId == null || t.ProductId == f.ProductId)).ToList();

    private (List<ReportColumn>, List<List<object?>>) ByArm(DateTime from, DateTime to, ReportFilter f) => (
        new() { T("Utakačka ruka"), T("Ostrvo"), T("Proizvod"), N("Točenja"), N("Utovareno L15"), N("Prosečan protok L/min", false), N("Prekinuta točenja"), N("Neispravna merenja") },
        Dispatches(from, to, f).Where(t => t.ArmId is not null).GroupBy(t => (t.ArmId, t.ProductId)).Select(g =>
        {
            var arm = _store.Find<Arm>(g.Key.ArmId); var timed = g.Where(t => !t.Manual && t.EndedUtc > t.StartedUtc).ToList(); var minutes = (decimal)timed.Sum(t => (t.EndedUtc - t.StartedUtc).TotalMinutes);
            return new List<object?> { arm?.Name ?? "-", arm is null ? "-" : _dir.Name<Bay>(arm.BayId), _dir.Name<Product>(g.Key.ProductId), g.Count(), R(g.Sum(t => t.NetVolumeL15)), minutes > 0 ? R(timed.Sum(t => t.GrossVolumeL) / minutes, 0) : null,
                g.Count(t => !t.CompletedNormally), g.Count(t => !t.MeasurementValid) };
        }).OrderBy(r => r[1]).ThenBy(r => r[0]).ToList());

    private (List<ReportColumn>, List<List<object?>>) Owners(DateTime from, DateTime to) => (
        new() { T("Vlasnik"), T("Materijal"), N("Početno stanje L15", false), N("Prijem L15", false), N("Povraćaj L15", false), N("Otprema L15", false), N("Prenos vlasništva L15", false), N("Poravnanja L15", false), N("Završno stanje L15", false) },
        _ownership.Balance(from, to).Select(b => new List<object?> { b.Owner, b.Material, R(b.Opening), R(b.Receipts), R(b.Returns), R(b.Dispatches), R(b.Ownership), R(b.Adjustments), R(b.Closing) }).ToList());

    private (List<ReportColumn>, List<List<object?>>) ByTank(DateTime from, DateTime to, ReportFilter f, bool additives)
    {
        var materials = _store.Set<Material>().ToDictionary(m => m.Id);
        bool Wanted(int id) => materials.TryGetValue(id, out var m) && (m.Group is MaterialGroup.Additive or MaterialGroup.Marker) == additives;
        var draws = Dispatches(from, to, f).SelectMany(t => t.Draws.Select(d => (t, d.TankId, d.MaterialId, d.Quantity, Assigned: true)).Concat(t.Unassigned.Select(d => (t, d.TankId, d.MaterialId, d.Quantity, Assigned: false)))).Where(x => Wanted(x.MaterialId)).ToList();
        var columns = new List<ReportColumn> { T("Rezervoar"), T("Materijal"), N("Točenja"), N(additives ? "Utrošeno L" : "Izdato L15"), N("Bez sublot-a") };
        if (additives) columns.Add(N("U količinu goriva L15", false));
        return (columns, draws.GroupBy(x => (x.TankId, x.MaterialId)).Select(g =>
        {
            var row = new List<object?> { g.Key.TankId == 0 ? "-" : _dir.Name<Tank>(g.Key.TankId), _dir.Name<Material>(g.Key.MaterialId), g.Select(x => x.t.Id).Distinct().Count(), R(g.Sum(x => x.Quantity), 3), R(g.Where(x => !x.Assigned).Sum(x => x.Quantity), 3) };
            if (additives) row.Add(R(g.Select(x => x.t).DistinctBy(t => t.Id).Sum(t => t.NetVolumeL15)));
            return row;
        }).OrderBy(r => r[0]).ToList());
    }

    private (List<ReportColumn>, List<List<object?>>) Receipts(DateTime from, DateTime to)
    {
        var tx = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Receipt && t.EndedUtc >= from && t.EndedUtc < to).ToList().ToLookup(t => t.ShipmentId);
        var ids = tx.Select(g => g.Key).ToHashSet();
        return (new() { D("Završeno"), T("Nalog"), T("Dokument"), T("Dobavljač"), T("Materijal"), T("Rezervoar"), T("Vozilo"), N("Deklarisano L15"), N("Primljeno L15"), N("Razlika L15"), N("Razlika %", false), N("Masa kg") },
            _store.Set<Shipment>().Where(s => ids.Contains(s.Id)).ToList().Select(s =>
            {
                var t = tx[s.Id].OrderBy(x => x.EndedUtc).ToList(); var first = s.Originals().First();
                var declared = s.Originals().Sum(x => x.OrderedQuantity); var net = s.BookedVolumeL15 ?? (s.Originals().Any(x => x.BookedVolumeL15 is not null) ? s.Originals().Sum(x => x.BookedVolumeL15 ?? 0) : t.Sum(x => x.NetVolumeL15));
                return (t[^1].EndedUtc, Row: new List<object?> { Local(t[^1].EndedUtc), s.Number, s.SupplierDocumentNumber, _dir.Name<Company>(first.PartnerId == 0 ? null : first.PartnerId), _dir.Name<Material>(first.MaterialId), string.Join(", ", t.Select(x => x.TankId).Distinct().Select(x => _dir.Name<Tank>(x))),
                    _dir.Registration(s), declared, R(net), R(net - declared), declared > 0 ? R((net - declared) / declared * 100m, 2) : null, R(s.BookedMassKg ?? t.Sum(x => x.MassKg)) });
            }).OrderBy(x => x.EndedUtc).Select(x => x.Row).ToList());
    }

    private (List<ReportColumn>, List<List<object?>>) Planned(ReportFilter f) => (
        new() { T("Nalog"), T("Status"), D("Važi do"), T("Kupac"), T("Proizvod"), T("Vozilo"), T("Prevoznik"), N("Naručeno L15"), N("Preostalo L15") },
        _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading) && (s.Status == ShipmentStatus.Created || s.Status == ShipmentStatus.InProgress || s.Status == ShipmentStatus.PartiallyLoaded)).OrderBy(s => s.Id).ToList()
            .SelectMany(s => s.Originals().Where(x => x.Status != SegmentStatus.Done && (f.CustomerId is null || x.PartnerId == f.CustomerId) && (f.ProductId is null || x.ProductId == f.ProductId)).Select(x => new List<object?>
                { s.Number, StatusText(s.Status), Local(s.ValidTo), _dir.Name<Company>(x.PartnerId), _dir.Name<Product>(x.ProductId), _dir.Registration(s), _dir.Name<Company>(s.CarrierId), x.OrderedQuantity, R(Math.Max(0, x.OrderedQuantity - x.LoadedQuantity)) })).ToList());
    private static string StatusText(ShipmentStatus s) => s switch { ShipmentStatus.Created => "Kreirano", ShipmentStatus.InProgress => "U toku", ShipmentStatus.PartiallyLoaded => "Delimično utovareno", _ => s.ToString() };

    private (List<ReportColumn>, List<List<object?>>) Cancelled(DateTime from, DateTime to)
    {
        var when = _store.Set<AuditEntry>().Where(a => a.EntityType == nameof(Shipment) && a.AtUtc >= from && a.AtUtc < to).ToList().Where(a => a.Changes.Any(c => c.Field == "status" && c.New == nameof(ShipmentStatus.Cancelled)))
            .GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());
        // Nalog koji je poništio poslovni sistem nema upis u istoriji izmena; za njega važi vreme iz dnevnika.
        var log = _store.Set<LogEntry>().Where(l => l.Category == LogCategory.Erp && l.ShipmentId != null && l.AtUtc >= from && l.AtUtc < to).ToList().Where(l => l.Message.Contains("označen kao nevažeći")).GroupBy(l => l.ShipmentId!.Value).ToDictionary(g => g.Key, g => g.Last());
        var ids = when.Keys.Concat(log.Keys).ToHashSet();
        return (new() { D("Poništeno"), T("Nalog"), T("Poništio"), T("Prevoznik"), T("Vozilo"), T("Roba"), N("Količina L15") },
            _store.Set<Shipment>().Where(s => s.Status == ShipmentStatus.Cancelled && ids.Contains(s.Id)).ToList().Select(s =>
            {
                var (at, by) = when.TryGetValue(s.Id, out var a) ? (a.AtUtc, a.Operator) : (log[s.Id].AtUtc, "ERP");
                return (at, Row: new List<object?> { Local(at), s.Number, by, _dir.Name<Company>(s.CarrierId), _dir.Registration(s), string.Join(", ", s.Originals().Select(x => x.ProductId is null ? _dir.Name<Material>(x.MaterialId) : _dir.Name<Product>(x.ProductId)).Distinct()), s.Originals().Sum(x => x.OrderedQuantity) });
            }).OrderBy(x => x.at).Select(x => x.Row).ToList());
    }

    private (List<ReportColumn>, List<List<object?>>) Turnaround(DateTime from, DateTime to)
    {
        var entries = _store.Set<QueueEntry>().Where(e => e.EnteredUtc >= from && e.EnteredUtc < to && e.Status != QueueStatus.Removed && e.Status != QueueStatus.TimedOut).OrderBy(e => e.EnteredUtc).ToList();
        var ids = entries.Select(e => e.ShipmentId).ToHashSet();
        var tx = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && ids.Contains(t.ShipmentId)).ToList().ToLookup(t => t.ShipmentId);
        static object? Minutes(DateTime? a, DateTime? b) => a is null || b is null || b < a ? null : Math.Round((decimal)(b.Value - a.Value).TotalMinutes, 1);
        return (new() { D("Prijava"), T("Nalog"), T("Vozilo"), T("Ostrvo"), N("Čekanje do poziva min", false), N("Od poziva do točenja min", false), N("Točenje min", false), N("Ukupno min", false), N("Utovareno L15") },
            entries.Select(e =>
            {
                // Prekinut pa nastavljen nalog ima više ulazaka u red; svakom pripadaju samo njegova točenja.
                var next = entries.Where(o => o.ShipmentId == e.ShipmentId && o.EnteredUtc > e.EnteredUtc).Select(o => (DateTime?)o.EnteredUtc).Min();
                var mine = tx[e.ShipmentId].Where(t => t.StartedUtc >= e.EnteredUtc && (next is null || t.StartedUtc < next)).ToList();
                DateTime? start = mine.Count == 0 ? null : mine.Min(t => t.StartedUtc), end = mine.Count == 0 ? null : mine.Max(t => t.EndedUtc); var s = _store.Find<Shipment>(e.ShipmentId);
                return new List<object?> { Local(e.EnteredUtc), s?.Number, s is null ? "-" : _dir.Registration(s), _dir.Name<Bay>(e.BayId), Minutes(e.EnteredUtc, e.CalledUtc), Minutes(e.CalledUtc, start), Minutes(start, end), Minutes(e.EnteredUtc, end), R(mine.Sum(t => t.NetVolumeL15)) };
            }).ToList());
    }

    private (List<ReportColumn>, List<List<object?>>) Overrides(DateTime from, DateTime to) => (new() { D("Vreme"), T("Događaj"), T("Operater"), T("Nalog") },
        _store.Set<LogEntry>().Where(l => l.Category == LogCategory.Override && l.AtUtc >= from && l.AtUtc < to).OrderBy(l => l.AtUtc).ToList().Select(l => new List<object?> { Local(l.AtUtc), l.Message, l.Operator, _store.Find<Shipment>(l.ShipmentId)?.Number }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Adjustments(DateTime from, DateTime to) => (new() { D("Vreme"), T("Rezervoar"), T("Materijal"), T("Vrsta"), N("Količina L15"), T("Napomena"), T("Operater") },
        _store.Set<StockAdjustment>().Where(a => a.AtUtc >= from && a.AtUtc < to).OrderBy(a => a.AtUtc).ToList().Select(a => new List<object?> { Local(a.AtUtc), _dir.Name<Tank>(a.TankId), _dir.Name<Material>(a.MaterialId),
            a.Kind switch { AdjustmentKind.ReconciliationGain => "Dobitak", AdjustmentKind.ReconciliationLoss => "Gubitak", _ => "Zatvaranje sublot-a" }, R(a.Kind == AdjustmentKind.ReconciliationGain ? a.Quantity : -a.Quantity, 3), a.Note, a.Operator }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Stock()
    {
        var tanks = _store.Set<Tank>().ToDictionary(t => t.Id); var now = _journal.Now;
        return (new() { T("Vlasnik"), T("Materijal"), T("Rezervoar"), N("Sublot-ova"), N("Knjiženo L15"), N("Kapacitet L"), N("Popunjeno %", false), N("Najstarija roba, dana", false) },
            _store.Set<Sublot>().Where(s => !s.Closed && s.RemainingQuantity > 0).ToList().GroupBy(s => (s.OwnerId, s.MaterialId, s.TankId)).Select(g =>
            {
                var tank = tanks.GetValueOrDefault(g.Key.TankId); var booked = g.Sum(s => s.RemainingQuantity);
                return new List<object?> { _dir.Name<Company>(g.Key.OwnerId), _dir.Name<Material>(g.Key.MaterialId), tank?.Name, g.Count(), R(booked, 3), tank?.CapacityL, tank is { CapacityL: > 0 } ? R(booked / tank.CapacityL * 100m) : null, (int)(now - g.Min(s => s.CreatedUtc)).TotalDays };
            }).OrderBy(r => r[0]).ThenBy(r => r[1]).ThenBy(r => r[2]).ToList());
    }

    private (List<ReportColumn>, List<List<object?>>) Balance(ReportFilter f) => (new() { D("Dan"), T("Rezervoar"), T("Materijal"), N("Početno stanje L15", false), N("Ulaz L15"), N("Izlaz L15"), N("Završno stanje L15", false), N("Razlika L15"), N("Dozvoljeno L15", false), T("Status"), T("Napomena") },
        _store.Set<DailyBalance>().Where(b => b.Day >= f.From && b.Day <= f.To).ToList().OrderBy(b => b.Day).ThenBy(b => b.TankId).Select(b => new List<object?> { b.Day.ToDateTime(TimeOnly.MinValue), _dir.Name<Tank>(b.TankId), _dir.Name<Material>(b.MaterialId),
            b.OpeningL, b.Receipts + b.Returns + b.TransferIn, b.Dispatches + b.TransferOut, b.ClosingL, b.Difference, b.Allowed, b.Status switch { BalanceStatus.Ok => "U granicama", BalanceStatus.Exceeded => "Preko granice", BalanceStatus.Reviewed => "Pregledano", _ => "Nema merenja" }, b.ReviewNote }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Calibrations(DateTime from, DateTime to) => (new() { D("Vreme"), T("Merilo"), T("Uverenje"), T("Ishod"), N("Zatečena greška %", false), N("Rasipanje %", false), N("Faktor pre", false), N("Faktor posle", false), N("Količina od prethodnog L15"), N("Uticaj greške L15"), D("Važi do") },
        _store.Set<MeterCalibration>().Where(c => c.AtUtc >= from && c.AtUtc < to).OrderBy(c => c.AtUtc).ToList().Select(c => new List<object?> { Local(c.AtUtc), _dir.Name<Meter>(c.MeterId), c.CertificateNumber, c.Passed ? "Ispravno" : "Neispravno", c.ErrorPercent, c.SpreadPercent, c.FactorBefore, c.FactorAfter,
            R(c.VolumeSinceL), c.EffectL, c.ValidUntil?.ToDateTime(TimeOnly.MinValue) }).ToList());

    private (List<ReportColumn>, List<List<object?>>) Quotas() => (new() { T("Kupac"), T("Proizvod"), D("Od"), D("Do"), N("Kvota L15", false), N("Utovareno L15"), N("Rezervisano L15"), N("Preostalo L15", false), N("Iskorišćeno %", false) },
        _lifting.QuotaOverview().Where(u => u.Quota.Active).Select(u => new List<object?> { u.Customer, u.Product ?? "Svi proizvodi", Local(u.FromUtc), Local(u.ToUtc), u.Quota.QuantityL15, R(u.LoadedL15), R(u.ReservedL15), R(u.RemainingL15), R((u.LoadedL15 + u.ReservedL15) / u.Quota.QuantityL15 * 100m) }).ToList());
}
