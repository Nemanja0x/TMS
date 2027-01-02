using System.Globalization;
using System.Text.Json;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Podaci koje pomoćnik dobija i koje čovek vidi uz odgovor: ista tabela za oboje.</summary>
public record ToolAnswer(string Title, string Route, List<string> Head, List<List<string>> Rows)
{
    public const int MaxRows = 200;
    /// <summary>Dodatna rečenica, npr. da je spisak skraćen.</summary>
    public string? Note { get; init; }
    public string ToText()
    {
        static string Cell(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        var lines = new List<string> { Title, string.Join('\t', Head.Select(Cell)) };
        lines.AddRange(Rows.Take(MaxRows).Select(r => string.Join('\t', r.Select(Cell))));
        if (Rows.Count == 0) lines.Add("Nema podataka.");
        if (Rows.Count > MaxRows) lines.Add($"Prikazano je prvih {MaxRows} od {Rows.Count} redova.");
        if (Note is not null) lines.Add(Note);
        return string.Join('\n', lines);
    }
}

/// <summary>Stanja i vrste rečima, kako pišu i na ekranima.</summary>
public static class Words
{
    public static string Of(Enum value) => value switch
    {
        ShipmentStatus.Created or OrderStatus.Created => "Kreirano", ShipmentStatus.InProgress or OrderStatus.InProgress => "U toku", ShipmentStatus.PartiallyLoaded => "Delimično utovareno", ShipmentStatus.Loaded or OrderStatus.Loaded => "Utovareno",
        ShipmentStatus.Processed => "Obrađeno", ShipmentStatus.Error => "Greška", ShipmentStatus.Cancelled or OrderStatus.Cancelled => "Otkazano",
        ShipmentType.TruckLoading => "Utovar autocisterne", ShipmentType.TruckReceipt => "Istovar autocisterne", ShipmentType.Return => "Povraćaj", ShipmentType.RailLoading => "Utovar vagona", ShipmentType.RailReceipt => "Istovar vagona",
        OrderType.Sales => "Prodajna porudžbina", OrderType.Purchase => "Porudžbenica",
        QueueStatus.Waiting => "Čeka", QueueStatus.Called => "Pozvano", QueueStatus.Entered => "Ušlo", QueueStatus.AtBay => "Na ostrvu", QueueStatus.Loading => "Utovar u toku", QueueStatus.Loaded => "Utovareno", QueueStatus.DocumentsIssued => "Dokumenta izdata", QueueStatus.Completed => "Završeno", QueueStatus.Removed => "Uklonjeno", QueueStatus.TimedOut => "Nije došlo na poziv",
        AppointmentStatus.Booked => "Zakazano", AppointmentStatus.Arrived => "Stiglo", AppointmentStatus.Completed => "Završeno", AppointmentStatus.Missed => "Propušteno", AppointmentStatus.Cancelled => "Otkazano",
        CredentialState.Valid or MeterState.Valid => "Važi", CredentialState.DueSoon or MeterState.DueSoon => "Uskoro ističe", CredentialState.Expired or MeterState.Expired => "Isteklo", CredentialState.Missing => "Nedostaje", MeterState.NeverCalibrated => "Nema baždarenja", MeterState.Inactive => "Isključeno",
        LossCause.Meter => "Greška merila", LossCause.Receipt => "Nastalo pri prijemu", LossCause.Transfer => "Nastalo pri prepumpavanju", LossCause.Unposted => "Još nije proknjiženo", LossCause.Evaporation => "Očekivano isparenje", LossCause.Temperature => "Temperatura", LossCause.Unexplained => "Bez objašnjenja",
        PatternKind.Meter => "Promet merila", PatternKind.Receipts => "Prijemi", PatternKind.Time => "Vreme, i bez prometa", PatternKind.Temperature => "Temperatura",
        LogCategory.Operator => "Operater", LogCategory.Workflow => "Tok rada", LogCategory.Queue => "Red čekanja", LogCategory.Stock => "Zalihe", LogCategory.Erp => "ERP", LogCategory.Device => "Oprema", LogCategory.Override => "Premošćenje", LogCategory.System => "Sistem",
        EquipmentTarget.Tank => "Rezervoar", EquipmentTarget.Scale => "Vaga", EquipmentTarget.Arm => "Ruka", EquipmentTarget.Bay => "Ostrvo", EquipmentTarget.Gate => "Rampa",
        _ => value.ToString()
    };
}

/// <summary>
/// Upiti koje pomoćnik sme da postavi. Svi samo čitaju; ništa ovde ne menja podatke i ništa ne ide ka opremi.
/// Ono što je u servisu zaključano pravom, zaključano je i ovde, prema pravima onoga ko pita.
/// </summary>
public class AssistantTools
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly StockService _stock; private readonly QualityService _quality; private readonly ReportService _reports;
    private readonly QueueService _queue; private readonly AppointmentService _appointments; private readonly CredentialService _credentials; private readonly MeterService _meters; private readonly LiftingService _lifting; private readonly AttentionService _attention; private readonly EquipmentService _equipment;
    private readonly IEnumerable<IFeature> _features;
    public AssistantTools(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, StockService stock, QualityService quality, ReportService reports, QueueService queue, AppointmentService appointments, CredentialService credentials, MeterService meters, LiftingService lifting, AttentionService attention, EquipmentService equipment, IEnumerable<IFeature> features)
    { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _stock = stock; _quality = quality; _reports = reports; _queue = queue; _appointments = appointments; _credentials = credentials; _meters = meters; _lifting = lifting; _attention = attention; _equipment = equipment; _features = features; }

    private sealed record Tool(string Name, string Description, (string Name, string Type, string Text, bool Required)[] Fields, Func<JsonElement, ToolAnswer> Run, string? Permission = null);
    /// <summary>Upiti koje daju funkcije, pored osnovnih.</summary>
    public IEnumerable<FeatureTool> Extra => _features.SelectMany(f => f.Tools());
    private List<Tool> All => Core.Concat(Extra.Select(t => new Tool(t.Name, t.Description, t.Fields, t.Run, t.Permission))).ToList();
    private List<Tool> Core => new()
    {
        new("paznja", "Šta na terminalu sada traži čoveka, po hitnosti: red čekanja, zalihe, kvalitet, bilans, rokovi, veze sa drugim sistemima.", Array.Empty<(string, string, string, bool)>(), _ => Attention()),
        new("rezervoari", "Stanje svakog rezervoara: roba, knjiženo, kapacitet, slobodan prostor, u radu, sme li da se toči.", Array.Empty<(string, string, string, bool)>(), _ => Tanks()),
        new("red_cekanja", "Vozila u redu čekanja i na ostrvima: redni broj, stanje, ostrvo, koliko čekaju, razlog čekanja.", Array.Empty<(string, string, string, bool)>(), _ => Queue()),
        new("nalozi", "Nalozi za utovar i istovar, najnoviji prvi. Bez filtera vraća poslednjih 50.", new[] { ("trazi", "string", "Deo broja naloga, registracije, firme ili proizvoda", false), ("stanje", "string", "Created, InProgress, PartiallyLoaded, Loaded, Processed, Error ili Cancelled", false), ("od", "string", "Kreiran od dana, YYYY-MM-DD", false), ("do", "string", "Kreiran do dana, YYYY-MM-DD", false) }, Shipments),
        new("porudzbine", "Porudžbine: partner, roba, naručeno, realizovano, rok važenja, stanje.", new[] { ("trazi", "string", "Deo oznake, firme ili robe", false), ("samo_otvorene", "boolean", "Samo porudžbine koje nisu završene", false) }, Orders),
        new("termini", "Zakazani termini za dan, sa prevoznikom, vozilom i stanjem.", new[] { ("dan", "string", "YYYY-MM-DD; prazno je danas", false) }, Appointments),
        new("izvestaj", "Izveštaj za period. Oznake: " + string.Join("; ", ReportService.All.Select(r => $"{r.Id} = {r.Title}: {r.Description}")), new[] { ("oznaka", "string", "Oznaka izveštaja iz opisa", true), ("od", "string", "Prvi dan, YYYY-MM-DD", true), ("do", "string", "Poslednji dan, YYYY-MM-DD", true), ("kupac", "string", "Naziv kupca, ako treba samo on", false), ("proizvod", "string", "Naziv proizvoda, ako treba samo on", false) }, Report),
        new("dozvole", "Dozvole, obuke i pregledi vozača, vozila i prevoznika kojima je rok istekao, uskoro ističe ili nedostaju.", Array.Empty<(string, string, string, bool)>(), _ => Credentials()),
        new("merila", "Merila protoka: poslednje baždarenje, greška, rok, količina od baždarenja.", Array.Empty<(string, string, string, bool)>(), _ => Meters()),
        new("uredjaji", "Uređaji povezani sa servisom (merači nivoa, vage, računari protoka, rampe): da li se javljaju, koja je greška, od kada i da li su potvrđeni.", Array.Empty<(string, string, string, bool)>(), _ => Devices()),
        new("dnevnik", "Dnevnik događaja i radnji operatera, najnoviji prvi, najviše 100.", new[] { ("trazi", "string", "Deo teksta", false), ("od", "string", "Od dana, YYYY-MM-DD", false), ("do", "string", "Do dana, YYYY-MM-DD", false) }, Log),
        new("kredit", "Kreditni limiti kupaca: limit, dug, rezervisano, raspoloživo, obustava.", Array.Empty<(string, string, string, bool)>(), _ => Credit(), Permissions.CreditManage)
    };

    public List<ModelTool> For(IReadOnlyCollection<string> permissions) => All.Where(t => t.Permission is null || permissions.Contains(t.Permission))
        .Select(t => new ModelTool(t.Name, t.Description, t.Fields.ToDictionary(f => f.Name, f => new { type = f.Type, description = f.Text }) is var p ? JsonSerializer.Serialize(p) : "{}", t.Fields.Where(f => f.Required).Select(f => f.Name).ToArray())).ToList();

    public ToolAnswer Run(string name, JsonElement input, IReadOnlyCollection<string> permissions)
    {
        var tool = All.FirstOrDefault(t => t.Name == name) ?? throw new TmsException("Nepoznat upit.");
        if (tool.Permission is { } need && !permissions.Contains(need)) throw new TmsException("Nemate pravo na ove podatke.", 403);
        return tool.Run(input);
    }

    // ----- Ulaz -----
    private static string? S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
    private static bool B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static DateOnly? D(JsonElement e, string name) => S(e, name) is not { } s ? null : DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new TmsException($"Datum '{s}' nije ispravan; oblik je YYYY-MM-DD.");
    private DateTime Start(DateOnly d) => _terminal.ToUtc(d.ToDateTime(TimeOnly.MinValue));
    public DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));
    private static bool Has(string? needle, params string?[] values) => needle is null || NameMatcher.Compact(needle) is var n && values.Any(v => NameMatcher.Compact(v).Contains(n, StringComparison.Ordinal));
    private static string N(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
    private string T(DateTime? utc) => utc is { } u ? _terminal.ToLocal(u).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
    private static List<string> R(params string?[] cells) => cells.Select(c => c ?? "").ToList();

    // ----- Upiti -----
    public ToolAnswer Attention() => new("Šta sada traži pažnju", "/pomocnik", new() { "Hitnost", "Šta", "Šta uraditi" }, _attention.List().Select(i => R(i.Level switch { AttentionLevel.Now => "odmah", AttentionLevel.Today => "danas", _ => "uskoro" }, i.Text, i.Advice)).ToList());
    public ToolAnswer Tanks() => new("Rezervoari", "/zalihe", new() { "Rezervoar", "Roba", "Knjiženo L15", "Kapacitet L", "Slobodno L", "Popunjeno %", "U radu", "Sme da se toči" }, _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(t =>
    {
        var v = _stock.Booked(t.Id); return R(t.Name, _dir.Name<Material>(t.MaterialId), N(Math.Round(v)), N(t.CapacityL), N(Math.Round(Math.Max(0, t.CapacityL - v))), t.CapacityL > 0 ? $"{v / t.CapacityL * 100m:0}" : "", t.InService ? "da" : "ne", _quality.TankState(t).CanLoad ? "da" : "ne");
    }).ToList());
    public ToolAnswer Devices() => new("Uređaji", "/uredjaji", new() { "Uređaj", "Meri ili pokreće", "Stanje", "Greška", "Od", "Potvrđen" }, _equipment.Overview().Select(d => R(d.Equipment.Name, d.TargetName is { Length: > 0 } name ? name : Words.Of(d.Equipment.Target),
        !d.Equipment.Active ? "isključen" : !d.Live ? "priključak radi u simulaciji" : d.State is null ? "nije učitan" : d.State.Online ? "na vezi" : "ne javlja se", d.State?.Error, T(d.State?.SinceUtc), d.Equipment.VerifiedUtc is null ? "ne" : "da")).ToList());
    public ToolAnswer Queue() => new("Red čekanja", "/red", new() { "Broj", "Vozilo", "Nalog", "Stanje", "Ostrvo", "Čeka min", "Razlog" }, _queue.Open().Select(e =>
    {
        var s = _store.Find<Shipment>(e.ShipmentId); return R(e.QueueNumber.ToString(CultureInfo.InvariantCulture), s is null ? "" : _dir.Registration(s), s?.Number, Words.Of(e.Status), e.BayId is null ? "" : _dir.Name<Bay>(e.BayId), $"{(_journal.Now - e.EnteredUtc).TotalMinutes:0}", e.WaitingReason);
    }).ToList());
    private ToolAnswer Shipments(JsonElement i)
    {
        var state = S(i, "stanje") is { } text ? Enum.TryParse<ShipmentStatus>(text, true, out var st) ? st : throw new TmsException($"Nepoznato stanje naloga '{text}'.") : (ShipmentStatus?)null;
        var q = _store.Set<Shipment>(); if (state is { } wanted) q = q.Where(s => s.Status == wanted);
        if (D(i, "od") is { } from) { var a = Start(from); q = q.Where(s => s.CreatedUtc >= a); }
        if (D(i, "do") is { } to) { var b = Start(to.AddDays(1)); q = q.Where(s => s.CreatedUtc < b); }
        return ShipmentRows(q.OrderByDescending(s => s.Id).Take(2000).ToList().Where(s => Has(S(i, "trazi"), s.Number, s.ExternalId, _dir.Registration(s), _dir.Name<Company>(s.CarrierId), string.Join(" ", s.Originals().Select(x => _dir.Name<Company>(x.PartnerId) + " " + Goods(x)))))
            .Take(50));
    }
    private string Goods(Segment x) => _store.Find<Product>(x.ProductId)?.Name ?? _store.Find<Material>(x.MaterialId)?.Name ?? "-";
    private ToolAnswer ShipmentRows(IEnumerable<Shipment> list, bool partners = true)
    {
        var rows = list.ToList();
        return new("Nalozi", rows.Count == 1 ? $"/nalozi/{rows[0].Id}" : "/nalozi", new() { "Nalog", "Vrsta", "Stanje", "Vozilo", "Prevoznik", "Partner", "Roba", "Naručeno L15", "Utočeno L15", "Kreiran" }, rows.Select(s => R(s.Number, Words.Of(s.Type), Words.Of(s.Status), _dir.Registration(s), _dir.Name<Company>(s.CarrierId),
            partners ? string.Join(", ", s.Originals().Select(x => _dir.Name<Company>(x.PartnerId)).Distinct()) : "", string.Join(", ", s.Originals().Select(Goods).Distinct()), N(s.Originals().Sum(x => x.OrderedQuantity)), N(s.Originals().Sum(x => x.LoadedQuantity)), T(s.CreatedUtc))).ToList());
    }
    private ToolAnswer Orders(JsonElement i)
    {
        var q = _store.Set<Order>(); if (B(i, "samo_otvorene")) q = q.Where(o => o.Status == OrderStatus.Created || o.Status == OrderStatus.InProgress);
        return OrderRows(q.OrderByDescending(o => o.Id).Take(2000).ToList().Where(o => Has(S(i, "trazi"), o.ExternalId, $"#{o.Id}", _dir.Name<Company>(o.PartnerId), OrderGoods(o))).Take(50));
    }
    private string OrderGoods(Order o) => _store.Find<Product>(o.ProductId)?.Name ?? _store.Find<Material>(o.MaterialId)?.Name ?? "-";
    private ToolAnswer OrderRows(IEnumerable<Order> list) => new("Porudžbine", "/porudzbine", new() { "Oznaka", "Vrsta", "Partner", "Roba", "Naručeno", "Realizovano", "Važi do", "Stanje" }, list.Select(o => R(o.ExternalId ?? $"#{o.Id}", Words.Of(o.Type), _dir.Name<Company>(o.PartnerId), OrderGoods(o), o.Contract ? "ugovor" : N(o.Quantity), N(o.ProcessedQuantity), T(o.ValidTo), Words.Of(o.Status))).ToList());
    private ToolAnswer Appointments(JsonElement i) { var day = D(i, "dan") ?? Today; return AppointmentRows(_appointments.List(Start(day), Start(day.AddDays(1)))); }
    private ToolAnswer AppointmentRows(IEnumerable<AppointmentView> list) => new("Termini", "/termini", new() { "Termin", "Početak", "Kraj", "Prevoznik", "Vozilo", "Nalog", "Stanje" }, list.Select(a => R(a.Number, T(a.StartUtc), T(a.EndUtc), a.Carrier, a.Registration, a.ShipmentNumber, Words.Of(a.Status))).ToList());
    private ToolAnswer Report(JsonElement i)
    {
        int? customer = null, product = null;
        if (S(i, "kupac") is { } c) customer = NameMatcher.Find(c, _store.Set<Company>().ToList().Select(x => (x.Id, x.Name, x.ExternalId)))?.Id ?? throw new TmsException($"Kompanija '{c}' nije nađena.");
        if (S(i, "proizvod") is { } p) product = NameMatcher.Find(p, _store.Set<Product>().ToList().Select(x => (x.Id, x.Name, x.Code)))?.Id ?? throw new TmsException($"Proizvod '{p}' nije nađen.");
        return Report(S(i, "oznaka") ?? "", D(i, "od") ?? Today, D(i, "do") ?? Today, customer, product);
    }
    public ToolAnswer Report(string id, DateOnly from, DateOnly to, int? customer = null, int? product = null)
    {
        var r = _reports.Run(id, new ReportFilter(from, to, customer, product));
        static string Cell(object? v) => v switch { null => "", decimal d => N(d), DateTime t => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };
        // Zbir ide prvi: kada je izveštaj duži od onoga što se šalje, ukupna količina mora ostati tačna.
        var rows = r.Rows.Select(x => x.Select(Cell).ToList()).ToList();
        if (r.Totals is { } totals) { var line = totals.Select(Cell).ToList(); if (line.Count > 0 && line[0].Length == 0) line[0] = "UKUPNO"; rows.Insert(0, line); }
        return new ToolAnswer(r.Title, "/izvestaji", r.Columns.Select(x => x.Title).ToList(), rows) { Note = r.From is null ? null : $"Period: {from:yyyy-MM-dd} do {to:yyyy-MM-dd}" };
    }
    private ToolAnswer Credentials() => new("Dozvole i obuke", "/dozvole", new() { "Na koga glasi", "Vrsta", "Stanje", "Važi do", "Obavezna" }, _credentials.Overview().Where(v => v.State != CredentialState.Valid).Select(v => R(v.Name, v.Type, Words.Of(v.State), v.ValidUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), v.Blocking ? "da" : "ne")).ToList());
    private ToolAnswer Meters() => new("Merila", "/merila", new() { "Merilo", "Ruka", "Stanje", "Poslednja greška %", "Rok", "Količina od baždarenja L" }, _meters.Overview().Select(m => R(m.Meter.Name, m.Arm, Words.Of(m.State), m.Last is null ? "" : N(m.Last.ErrorPercent), m.DueDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), N(Math.Round(m.VolumeSinceL)))).ToList());
    private ToolAnswer Log(JsonElement i)
    {
        var q = _store.Set<LogEntry>(); if (D(i, "od") is { } from) { var a = Start(from); q = q.Where(l => l.AtUtc >= a); } if (D(i, "do") is { } to) { var b = Start(to.AddDays(1)); q = q.Where(l => l.AtUtc < b); }
        return new("Dnevnik", "/dnevnik", new() { "Vreme", "Vrsta", "Događaj", "Ko" }, q.OrderByDescending(l => l.Id).Take(5000).ToList().Where(l => Has(S(i, "trazi"), l.Message)).Take(100).Select(l => R(T(l.AtUtc), Words.Of(l.Category), l.Message, l.Operator)).ToList());
    }
    private ToolAnswer Credit() => new("Kredit kupaca", "/kvote", new() { "Kupac", "Limit", "Dug", "Rezervisano", "Raspoloživo", "Obustava" }, _lifting.CreditOverview().Select(c => R(c.Customer, N(c.Account.Limit), N(c.Account.Exposure), N(c.ReservedValue), N(c.Available), c.Account.OnHold ? "da" : "ne")).ToList());

    /// <summary>Samo ono što se tiče jedne firme: iz ovoga se piše odgovor njoj, pa tuđi podaci ne mogu ni da procure.</summary>
    public List<ToolAnswer> ForCompany(int companyId)
    {
        var now = _journal.Now; var since = now.AddDays(-14);
        var orders = _store.Set<Order>().Where(o => o.PartnerId == companyId).OrderByDescending(o => o.Id).Take(20).ToList();
        var shipments = _store.Set<Shipment>().Where(s => s.CreatedUtc >= since).OrderByDescending(s => s.Id).ToList().Where(s => s.CarrierId == companyId || s.Originals().Any() && s.Originals().All(x => x.PartnerId == companyId)).Take(20);
        return new() { OrderRows(orders), ShipmentRows(shipments, false),   // prevoznik ne sme da vidi čija je roba
             AppointmentRows(_appointments.List(now.AddDays(-2), now.AddDays(14)).Where(a => a.CarrierId == companyId)) };
    }

    // ----- Odgovor bez modela: prepoznaju se reči iz pitanja, a odgovor je sama tabela -----
    public ToolAnswer? ByWords(string question, IReadOnlyCollection<string> permissions)
    {
        var q = " " + NameMatcher.Plain(question) + " "; bool Any(params string[] words) => words.Any(w => q.Contains(w, StringComparison.Ordinal));
        var (from, to) = Period(q); var empty = JsonSerializer.SerializeToElement(new { });
        JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
        if (System.Text.RegularExpressions.Regex.Match(question, @"\b\p{Lu}{1,3}-\d{3,}\b") is { Success: true } number) return Shipments(In(new { trazi = number.Value }));
        foreach (var extra in Extra) if (Any(extra.Words)) return Run(extra.Name, In(new { pitanje = question }), permissions);
        if (Any("kredit", "dug ", "credit", " owe")) return Run("kredit", empty, permissions);
        if (Any("paznj", "hitno", "problem", "attention", "urgent")) return Attention();
        if (Any("dozvol", "istic", "istek", "obuk", "expir", "permit", "licen")) return Credentials();
        if (Any("uredjaj", "uređaj", "sond", " vaga", " vagu", " vage ", "opreme", "device", "gauge", "scale")) return Devices();
        if (Any("meril", "bazdar", "meter", "calibrat")) return Meters();
        if (Any("gubi", "razlik", "bilans", "loss", "differen", "balance")) return Report("balance", from, to);
        if (Any("prijem", "primlj", "istovar", "receipt", "received")) return Report("receipts", from, to);
        if (Any("utovar", "utocen", "otprem", "izda", "load", "dispatch", "shipped")) return Report(Any("kupc", "kupac", "customer") ? "by-customer" : Any("ruk", "arm") ? "by-arm" : "by-product", from, to);
        if (Any(" red", "ceka", "queue", "wait")) return Queue();
        if (Any("termin", "appointment", "slot")) return Appointments(In(new { dan = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }));
        if (Any("rezervoar", "zalih", "stanj", "tank", "stock")) return Tanks();
        if (Any("porudz", "order")) return Orders(In(new { samo_otvorene = true }));
        if (Any("nalog", "shipment")) return Shipments(empty);
        return null;
    }
    private (DateOnly From, DateOnly To) Period(string q)
    {
        var today = Today; bool Any(params string[] words) => words.Any(w => q.Contains(w, StringComparison.Ordinal)); var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); var first = new DateOnly(today.Year, today.Month, 1);
        if (Any("prekjuce")) return (today.AddDays(-2), today.AddDays(-2));
        if (Any("juce", "yesterday")) return (today.AddDays(-1), today.AddDays(-1));
        if (Any("sutra", "tomorrow")) return (today.AddDays(1), today.AddDays(1));
        if (Any("prosle nedelj", "proslu nedelj", "last week")) return (monday.AddDays(-7), monday.AddDays(-1));
        if (Any("nedelj", "week")) return (monday, today);
        if (Any("proslog mesec", "prosli mesec", "last month")) return (first.AddMonths(-1), first.AddDays(-1));
        if (Any("mesec", "month")) return (first, today);
        if (Any("godin", "year")) return (new DateOnly(today.Year, 1, 1), today);
        return (today, today);
    }
}
