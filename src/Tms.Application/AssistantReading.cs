using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

// Ono što je prepisano sa papira, rečima kako piše. Prazan tekst i nula znače da podatka na papiru nema.
public record ReadOrder(string Direction, string Partner, string Goods, decimal Quantity, string Unit, string ValidFrom, string ValidTo, string DeliveryAddress, string Reference, string Note, string Unclear);
public record ReadOrders(List<ReadOrder> Orders);
public record ReadTicketLine(int Compartment, string Product, string Arm, decimal QuantityL15, decimal GrossL, decimal MassKg, decimal Density, decimal Temperature);
public record ReadTicket(string PaperNumber, string ShipmentNumber, string Vehicle, string Reason, string Start, string End, List<ReadTicketLine> Lines, string Unclear);
public record ReadResult(string Property, decimal Value, string Unit);
public record ReadCertificate(string Tank, string Material, string SampledAt, string Laboratory, string Number, string ValidUntil, List<ReadResult> Results, string Unclear);
public record ReadCredential(string Type, string Holder, string Registration, string Number, string IssuedBy, string IssuedOn, string ValidUntil, string Unclear);
public record ReadCredentials(List<ReadCredential> Credentials);
public record ReadAction(string Action, string Text, string Registration);
public record ReadEvent(List<ReadAction> Actions, string Unclear);
public record ReadLoss(string Cause, string Explanation, string Note);

// Šta se upisuje kada čovek prihvati predlog.
public record NotePayload(string Text);
public record BlockPayload(int UnitId, string Reason);
public record QueuePayload(List<int> EntryIds);
public record LossPayload(int BalanceId, LossCause Cause, string? Note);

/// <summary>Oblici odgovora za čitanje papira, zapisani kao JSON Schema.</summary>
public static class ReadingSchemas
{
    private static readonly JsonSerializerOptions Plain = new();
    private static object Str(string text) => new { type = "string", description = text };
    private static object Num(string text) => new { type = "number", description = text };
    private static Dictionary<string, object> Obj(params (string Name, object Type)[] fields) => new() { ["type"] = "object", ["properties"] = fields.ToDictionary(f => f.Name, f => f.Type), ["required"] = fields.Select(f => f.Name).ToArray(), ["additionalProperties"] = false };
    private static object List(object item) => new { type = "array", items = item };
    private static object One(string text, params string[] values) => new Dictionary<string, object> { ["type"] = "string", ["description"] = text, ["enum"] = values };
    private const string Unclear = "Šta na papiru nije čitko ili nije sigurno; prazno kada je sve jasno";

    public static string For(AiKind kind) => JsonSerializer.Serialize(kind switch
    {
        AiKind.Order => Obj(("orders", List(Obj(("direction", One("sales kada partner kupuje ili preuzima robu, purchase kada je isporučuje", "sales", "purchase")), ("partner", Str("Firma koja naručuje ili isporučuje, kako piše")), ("goods", Str("Roba, kako piše")), ("quantity", Num("Količina kako piše, bez preračunavanja")), ("unit", Str("Jedinica mere kako piše")),
            ("validFrom", Str("YYYY-MM-DD")), ("validTo", Str("YYYY-MM-DD")), ("deliveryAddress", Str("Mesto isporuke")), ("reference", Str("Broj porudžbine")), ("note", Str("Ostalo što treba da se zna, kratko")), ("unclear", Str(Unclear)))))),
        AiKind.PaperTicket => Obj(("paperNumber", Str("Broj papirnog listića")), ("shipmentNumber", Str("Broj naloga")), ("vehicle", Str("Registracija")), ("reason", Str("Zašto je rađeno po papiru, ako piše")), ("start", Str("Početak, YYYY-MM-DDTHH:MM")), ("end", Str("Kraj, YYYY-MM-DDTHH:MM")),
            ("lines", List(Obj(("compartment", new { type = "integer", description = "Komora" }), ("product", Str("Proizvod")), ("arm", Str("Utakačka ruka")), ("quantityL15", Num("Utočeno na 15 °C, litara")), ("grossL", Num("Utočeno na temperaturi robe, litara")), ("massKg", Num("Masa, kg")), ("density", Num("Gustina, kg/m3")), ("temperature", Num("Temperatura, °C"))))), ("unclear", Str(Unclear))),
        AiKind.Certificate => Obj(("tank", Str("Rezervoar iz kog je uzorak")), ("material", Str("Roba")), ("sampledAt", Str("Kada je uzorak uzet, YYYY-MM-DDTHH:MM")), ("laboratory", Str("Laboratorija")), ("number", Str("Broj izveštaja")), ("validUntil", Str("YYYY-MM-DD")),
            ("results", List(Obj(("property", Str("Osobina, kako piše")), ("value", Num("Izmerena vrednost")), ("unit", Str("Jedinica"))))), ("unclear", Str(Unclear))),
        AiKind.Credential => Obj(("credentials", List(Obj(("type", Str("Vrsta dozvole, obuke ili pregleda")), ("holder", Str("Ime i prezime ili naziv firme na koju glasi")), ("registration", Str("Registracija vozila, ako glasi na vozilo")), ("number", Str("Broj dokumenta")), ("issuedBy", Str("Ko je izdao")), ("issuedOn", Str("YYYY-MM-DD")), ("validUntil", Str("YYYY-MM-DD")), ("unclear", Str(Unclear)))))),
        AiKind.Event => Obj(("actions", List(Obj(("action", One("note za zapis u dnevnik; block_vehicle samo kada je rečeno da vozilo ne sme da se koristi", "note", "block_vehicle")), ("text", Str("Jasna rečenica o tome šta se desilo, ili razlog blokade")), ("registration", Str("Registracija vozila, ako je pomenuta"))))), ("unclear", Str(Unclear))),
        AiKind.Registers => Obj(("points", List(Obj(("signal", Str("Naziv traženog signala, tačno kako je naveden")), ("area", One("Vrsta registra", "holding", "input", "coil", "discrete")), ("address", new { type = "integer", description = "Adresa kako piše u uputstvu; heksadecimalnu pretvori u decimalnu" }), ("addressing", One("one kada uputstvo kaže da prvi registar ima broj 1, inače zero", "zero", "one")), ("type", One("Vrsta podatka; prazno kada ne piše", "", "int16", "uint16", "int32", "uint32", "float32", "float64", "bool", "text")), ("wordOrder", One("Redosled bajtova; prazno kada ne piše", "", "ABCD", "CDAB", "BADC", "DCBA")), ("scale", Num("Faktor kojim se množi pročitan broj; 1 kada ga nema")), ("unit", Str("Jedinica mere kako piše")), ("length", new { type = "integer", description = "Broj registara za tekst, inače 0" })))), ("unclear", Str(Unclear))),
        AiKind.SetupList => Obj(("lists", List(Obj(("kind", One("Šta je u spisku", ImportService.SetupKeys)), ("columns", List(Str("Zaglavlje kolone, kako piše, sa jedinicom ako je ima"))), ("rows", List(List(Str("Ćelija, kako piše; prazno kada je prazna")))), ("unclear", Str(Unclear)))))),
        AiKind.Loss => Obj(("cause", One("Najverovatniji uzrok: " + string.Join("; ", Enum.GetValues<LossCause>().Select(c => $"{c} = {Words.Of(c)}")), Enum.GetNames<LossCause>())), ("explanation", Str("Objašnjenje u nekoliko rečenica, sa brojevima iz podataka i onim što bi trebalo proveriti")), ("note", Str("Jedna rečenica za zapis o pregledu"))),
        _ => throw new InvalidOperationException()
    }, Plain);
}

/// <summary>Jedan pripremljen predlog, pre upisa.</summary>
public record Draft(AiProposalKind Kind, string Title, string Reason, object Payload, List<string> Findings);

/// <summary>
/// Od pročitanog teksta pravi predlog: nalazi zapise po nazivu, preračunava jedinice i piše šta nije sigurno.
/// Ništa ne pogađa prećutno: ono što nije nađeno ostaje prazno i čovek ga bira u formi.
/// </summary>
public class ReadingMapper
{
    private readonly ITmsStore _store; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly Journal _journal;
    public ReadingMapper(ITmsStore store, Directory dir, TerminalService terminal, Journal journal) { _store = store; _dir = dir; _terminal = terminal; _journal = journal; }

    private static string? Null(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static DateOnly? Day(string? s, string what, List<string> findings)
    {
        if (Null(s) is not { } text) return null;
        if (DateOnly.TryParseExact(text[..Math.Min(10, text.Length)], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        findings.Add($"Datum '{text}' nije pročitan ({what})."); return null;
    }
    private static DateTime? Time(string? s, string what, List<string> findings)
    {
        if (Null(s) is not { } text) return null;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return DateTime.SpecifyKind(d, DateTimeKind.Unspecified);
        findings.Add($"Datum '{text}' nije pročitan ({what})."); return null;
    }
    private static int? Match(string? text, string what, IEnumerable<(int, string, string?)> options, List<string> findings)
    {
        if (Null(text) is not { } wanted) { findings.Add($"Na papiru nije nađeno: {what}."); return null; }
        var m = NameMatcher.Find(wanted, options);
        if (m is null) findings.Add($"'{wanted}' nije nađeno među podacima terminala ({what}); izaberite ručno.");
        else if (!m.Exact) findings.Add($"'{wanted}' je prepoznato kao '{m.Name}' ({what}); proverite.");
        return m?.Id;
    }
    private static void Say(List<string> findings, string? unclear) { if (Null(unclear) is { } u) findings.Add($"Nejasno na papiru: {u}"); }

    public List<Draft> Orders(ReadOrders read) => read.Orders.Take(50).Select(o =>
    {
        var findings = new List<string>(); var sales = !string.Equals(o.Direction, "purchase", StringComparison.OrdinalIgnoreCase);
        var partner = Match(o.Partner, sales ? "kupac" : "dobavljač", _store.Set<Company>().ToList().Where(c => c.Types.HasFlag(sales ? CompanyType.Customer : CompanyType.Supplier)).Select(c => (c.Id, c.Name, c.ExternalId)), findings);
        int? product = null, material = null; decimal density;
        if (sales) { product = Match(o.Goods, "proizvod", _store.Set<Product>().Where(p => p.State == MasterState.Valid).ToList().Select(p => (p.Id, p.Name, p.Code)), findings); density = _store.Find<Product>(product)?.Density15 ?? 0; }
        else { material = Match(o.Goods, "materijal", _store.Set<Material>().Where(m => m.State == MasterState.Valid).ToList().Select(m => (m.Id, m.Name, m.Code)), findings); density = _store.Find<Material>(material)?.Density15 ?? 0; }
        var quantity = Liters(o.Quantity, o.Unit, density, findings);
        var reference = Null(o.Reference); if (reference is not null && _store.Set<Order>().Any(x => x.ExternalId == reference)) findings.Add($"Porudžbina sa oznakom {reference} već postoji.");
        var order = new Order { Type = sales ? OrderType.Sales : OrderType.Purchase, PartnerId = partner ?? 0, ProductId = product, MaterialId = material, Quantity = quantity, Uom = "L15", ExternalId = reference, DeliveryAddress = Null(o.DeliveryAddress), Note = Null(o.Note),
            ValidFrom = Day(o.ValidFrom, "važi od", findings) is { } f ? _terminal.ToUtc(f.ToDateTime(TimeOnly.MinValue)) : null, ValidTo = Day(o.ValidTo, "važi do", findings) is { } t ? _terminal.ToUtc(t.ToDateTime(new TimeOnly(23, 59))) : null };
        if (order.ValidTo < _journal.Now) findings.Add("Rok na papiru je već prošao.");
        Say(findings, o.Unclear);
        return new Draft(AiProposalKind.Order, sales ? "Prodajna porudžbina" : "Porudžbenica", "Pročitano: " + string.Join(", ", new[] { o.Partner, o.Goods, o.Quantity > 0 ? $"{o.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} {o.Unit}" : "" }.Where(x => !string.IsNullOrWhiteSpace(x))), order, findings);
    }).ToList();

    private static decimal Liters(decimal quantity, string? unit, decimal density, List<string> findings)
    {
        if (quantity <= 0) { findings.Add("Na papiru nije nađeno: količina."); return 0; }
        switch (NameMatcher.Compact(unit))
        {
            case "l" or "l15" or "lit" or "litar" or "litara" or "litre" or "litres" or "liter" or "liters" or "ltr": return quantity;
            case "m3" or "cbm" or "kubik" or "kubika": findings.Add("Količina je preračunata iz m3 u litre."); return quantity * 1000m;
            case "t" or "to" or "mt" or "tona" or "tone" or "tonne" or "tonnes" or "kg" when density > 0:
                findings.Add($"Količina je preračunata iz mase po gustini {density:0.#} kg/m3; proverite."); return Math.Round(quantity * (NameMatcher.Compact(unit) == "kg" ? 1000m : 1_000_000m) / density);
            case "": findings.Add("Na papiru nije nađeno: jedinica mere. Uzeto je da su litri."); return quantity;
            default: findings.Add($"Jedinica '{unit}' nije prepoznata; unesite količinu u litrima."); return 0;
        }
    }

    public List<Draft> Ticket(ReadTicket t)
    {
        var findings = new List<string>(); var open = _store.Set<Shipment>().Where(s => s.Type == ShipmentType.TruckLoading && (s.Status == ShipmentStatus.Created || s.Status == ShipmentStatus.PartiallyLoaded)).ToList();
        var number = NameMatcher.Compact(t.ShipmentNumber); var vehicle = NameMatcher.Compact(t.Vehicle);
        var s = number.Length == 0 ? null : open.FirstOrDefault(x => NameMatcher.Compact(x.Number) == number || NameMatcher.Compact(x.ExternalId) == number);
        if (s is null && vehicle.Length > 3 && open.Where(x => NameMatcher.Compact(_dir.Registration(x)).Contains(vehicle, StringComparison.Ordinal)).ToList() is { Count: 1 } byVehicle) { s = byVehicle[0]; findings.Add($"Nalog {s.Number} je nađen po registraciji, a ne po broju; proverite."); }
        if (s is null) findings.Add("Otvoren nalog za ovaj listić nije nađen; izaberite ga ručno.");
        else if (vehicle.Length > 0 && !NameMatcher.Compact(_dir.Registration(s)).Contains(vehicle, StringComparison.Ordinal)) findings.Add($"Vozilo na papiru ({t.Vehicle}) nije vozilo sa naloga ({_dir.Registration(s)}).");
        var arms = _store.Set<Arm>().ToList(); var lines = new List<LateLine>();
        foreach (var l in t.Lines.Take(20))
        {
            var seg = s?.Loadable().FirstOrDefault(x => x.CompartmentNo == l.Compartment && x.LoadedQuantity <= 0); if (s is not null && seg is null) findings.Add($"Komora {l.Compartment} nije na nalogu ili je već utočena.");
            if (seg?.ProductId is { } pid && Null(l.Product) is { } product && NameMatcher.Find(product, _store.Set<Product>().ToList().Select(p => (p.Id, p.Name, p.Code))) is { } m && m.Id != pid) findings.Add($"Komora {l.Compartment}: na papiru je {m.Name}, a na nalogu {_dir.Name<Product>(pid)}.");
            var possible = arms.Where(a => a.ProductId != null && a.ProductId == seg?.ProductId).ToList();
            var arm = Null(l.Arm) is { } name && NameMatcher.Find(name, possible.Select(a => (a.Id, a.Name, (string?)null))) is { } hit ? hit.Id : possible.Count == 1 ? possible[0].Id : 0;
            if (seg is not null && arm == 0) findings.Add($"Komora {l.Compartment}: izaberite utakačku ruku.");
            if (seg is not null && seg.OrderedQuantity > 0 && Math.Abs(l.QuantityL15 - seg.OrderedQuantity) > seg.OrderedQuantity * 0.05m) findings.Add($"Komora {l.Compartment}: utočeno {l.QuantityL15:0} L15, a naručeno {seg.OrderedQuantity:0} L15.");
            if (l.Density <= 0) findings.Add($"Komora {l.Compartment}: gustina nije pročitana.");
            lines.Add(new LateLine(seg?.Number ?? 0, arm, l.QuantityL15, l.GrossL > 0 ? l.GrossL : null, l.MassKg > 0 ? l.MassKg : null, l.Density, l.Temperature));
        }
        if (lines.Count == 0) findings.Add("Na papiru nije nađeno: komore.");
        DateTime? start = Time(t.Start, "početak", findings), end = Time(t.End, "kraj", findings); if (start is null || end is null) findings.Add("Na papiru nije nađeno: vreme utovara.");
        if (Null(t.PaperNumber) is null) findings.Add("Na papiru nije nađeno: broj listića."); Say(findings, t.Unclear);
        var payload = new LateInput(s?.Id ?? 0, t.PaperNumber.Trim(), Null(t.Reason) ?? "Rad po papiru", start ?? default, end ?? default, lines);
        return new() { new Draft(AiProposalKind.LateEntry, $"Naknadni unos: {s?.Number ?? "nalog nije nađen"}", $"Papirni listić {t.PaperNumber}", payload, findings) };
    }

    public List<Draft> Certificate(ReadCertificate c)
    {
        var findings = new List<string>(); var tank = Match(c.Tank, "rezervoar", _store.Set<Tank>().ToList().Select(t => (t.Id, t.Name, (string?)null)), findings); var known = _store.Find<Tank>(tank);
        if (known is not null && Null(c.Material) is { } material && NameMatcher.Find(material, _store.Set<Material>().ToList().Select(m => (m.Id, m.Name, m.Code))) is { } m && m.Id != known.MaterialId) findings.Add($"Na papiru je roba {m.Name}, a u rezervoaru {known.Name} je {_dir.Name<Material>(known.MaterialId)}.");
        var limits = known is null ? new() : _store.Set<QualitySpec>().Where(s => s.Active && s.MaterialId == known.MaterialId).ToList().SelectMany(s => s.Limits).ToList();
        var results = new List<QualityResult>();
        foreach (var r in c.Results.Take(60))
        {
            var limit = NameMatcher.Find(r.Property, limits.Select((l, i) => (i, l.Property, (string?)null))) is { } hit ? limits[hit.Id] : null;
            if (limit is null) findings.Add($"Osobina '{r.Property}' nije u zahtevu kvaliteta; upisuje se bez granice.");
            else if (Null(r.Unit) is { } unit && Null(limit.Unit) is { } wanted && NameMatcher.Compact(unit) != NameMatcher.Compact(wanted)) findings.Add($"{limit.Property}: na papiru je jedinica {unit}, a zahtev je u {wanted}.");
            results.Add(new QualityResult { Property = limit?.Property ?? r.Property.Trim(), Value = r.Value });
        }
        foreach (var l in limits.Where(l => l.Required && results.All(r => r.Property != l.Property)).DistinctBy(l => l.Property)) findings.Add($"Na papiru nema obavezne osobine: {l.Property}.");
        Say(findings, c.Unclear); var sampled = Time(c.SampledAt, "uzorak", findings); var until = Day(c.ValidUntil, "važi do", findings);
        var payload = new QualityTestInput(tank ?? 0, null, sampled is { } s ? _terminal.ToUtc(s) : null, Null(c.Laboratory), Null(c.Number), until is { } u ? _terminal.ToUtc(u.ToDateTime(new TimeOnly(23, 59))) : null, null, results);
        return new() { new Draft(AiProposalKind.QualityTest, $"Ispitivanje robe: {known?.Name ?? c.Tank}", $"Izveštaj laboratorije {c.Number}", payload, findings) };
    }

    public List<Draft> Credentials(ReadCredentials read) => read.Credentials.Take(20).Select(c =>
    {
        var findings = new List<string>(); var type = _store.Find<CredentialType>(Match(c.Type, "vrsta dozvole", _store.Set<CredentialType>().Where(t => t.Active).ToList().Select(t => (t.Id, t.Name, (string?)null)), findings)); int? subject = null;
        if (type is not null) subject = type.Subject switch
        {
            CredentialSubject.Driver => Match(c.Holder, "vozač", _store.Set<Person>().ToList().Select(p => (p.Id, p.FullName, (string?)null)), findings),
            CredentialSubject.TransportUnit => Match(c.Registration, "vozilo", _store.Set<TransportUnit>().ToList().Select(u => (u.Id, u.RegistrationNumber, (string?)null)), findings),
            _ => Match(c.Holder, "prevoznik", _store.Set<Company>().ToList().Where(x => x.Types.HasFlag(CompanyType.Carrier)).Select(x => (x.Id, x.Name, x.ExternalId)), findings)
        };
        var until = Day(c.ValidUntil, "važi do", findings); if (until is null) findings.Add("Na papiru nije nađeno: rok važenja."); else if (until < DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now))) findings.Add("Rok na papiru je već prošao.");
        Say(findings, c.Unclear);
        return new Draft(AiProposalKind.Credential, $"{type?.Name ?? c.Type}: {Null(c.Registration) ?? c.Holder}", $"Dokument {c.Number}", new Credential { TypeId = type?.Id ?? 0, SubjectId = subject ?? 0, Number = Null(c.Number), IssuedBy = Null(c.IssuedBy), IssuedOn = Day(c.IssuedOn, "izdato", findings), ValidUntil = until }, findings);
    }).ToList();

    public List<Draft> Event(ReadEvent e) => e.Actions.Take(10).Where(a => Null(a.Text) is not null).Select(a =>
    {
        var findings = new List<string>();
        if (a.Action != "block_vehicle") { Say(findings, e.Unclear); return new Draft(AiProposalKind.Note, "Zapis u dnevnik", a.Text.Trim(), new NotePayload(a.Text.Trim()), findings); }
        var unit = Match(a.Registration, "vozilo", _store.Set<TransportUnit>().ToList().Select(u => (u.Id, u.RegistrationNumber, (string?)null)), findings);
        return new Draft(AiProposalKind.BlockUnit, $"Blokada vozila {a.Registration}", a.Text.Trim(), new BlockPayload(unit ?? 0, a.Text.Trim()), findings);
    }).ToList();
}

/// <summary>Čitanje bez modela, samo iz teksta: redovi oblika „Oznaka: vrednost“, a za porudžbinu i slobodna rečenica sa poznatim nazivima.</summary>
public partial class RuleReader
{
    private readonly ITmsStore _store;
    public RuleReader(ITmsStore store) => _store = store;
    [GeneratedRegex(@"(?<q>\d{1,3}(?:[ .,]\d{3})+(?:[.,]\d+)?|\d+(?:[.,]\d+)?)\s*(?<u>l15|litara|litra|lit|l|m3|m³|tona|tone|t|kg)\b", RegexOptions.IgnoreCase)] private static partial Regex Amount();
    [GeneratedRegex(@"\b(?<d>\d{1,2})\.\s?(?<m>\d{1,2})\.\s?(?<y>\d{4})\b|\b(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})\b")] private static partial Regex Date();

    private static Dictionary<string, string> Labels(string text) => text.Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Length < 40 && p[1].Trim().Length > 0).GroupBy(p => NameMatcher.Compact(p[0])).ToDictionary(g => g.Key, g => g.First()[1].Trim());
    private static string Pick(Dictionary<string, string> labels, params string[] names) => names.Select(n => labels.GetValueOrDefault(n)).FirstOrDefault(v => v is not null) ?? "";
    private static string Iso(string text) => Date().Match(text) is { Success: true } m ? $"{m.Groups["y"].Value}-{int.Parse(m.Groups["m"].Value):00}-{int.Parse(m.Groups["d"].Value):00}" : "";
    private static string IsoTime(string text) => Iso(text) is { Length: > 0 } d && Regex.Match(text, @"\b(\d{1,2}):(\d{2})\b") is { Success: true } t ? $"{d}T{int.Parse(t.Groups[1].Value):00}:{t.Groups[2].Value}" : "";
    private static decimal Number(string text) => Regex.Match(text, @"\d[\d .,]*") is { Success: true } m ? NumberCheck.Values(m.Value.Trim(' ', '.', ',')).FirstOrDefault() : 0;

    /// <summary>Predlozi po pravilima, ili poruka zašto se bez modela ne može.</summary>
    public List<Draft> Read(AiKind kind, string text, ReadingMapper map)
    {
        var l = Labels(text); var nothing = new TmsException("Po pravilima nije ništa prepoznato. Bez AI modela se čita samo tekst u redovima oblika „Oznaka: vrednost“.");
        switch (kind)
        {
            case AiKind.Order:
                var plain = NameMatcher.Compact(text); string Known(IEnumerable<string> names) => names.Where(n => NameMatcher.Bare(n) is { Length: > 2 } c && plain.Contains(c, StringComparison.Ordinal)).OrderByDescending(n => n.Length).FirstOrDefault() ?? "";
                var companies = _store.Set<Company>().ToList().Where(c => c.Types.HasFlag(CompanyType.Customer) || c.Types.HasFlag(CompanyType.Supplier)).ToList();
                var partner = Pick(l, "kupac", "customer", "partner", "dobavljac", "supplier") is { Length: > 0 } p ? p : Known(companies.Select(c => c.Name)); var purchase = l.ContainsKey("dobavljac") || l.ContainsKey("supplier");
                var goods = Pick(l, "roba", "proizvod", "product", "goods") is { Length: > 0 } g ? g : Known(_store.Set<Product>().ToList().Select(x => x.Name)); var amount = Amount().Match(text);
                if (!amount.Success && goods.Length == 0) throw nothing;
                return map.Orders(new(new() { new(purchase ? "purchase" : "sales", partner, goods, amount.Success ? NumberCheck.Values(amount.Groups["q"].Value).FirstOrDefault() : 0, amount.Groups["u"].Value.Replace('³', '3'), "", Iso(Pick(l, "vazido", "rok", "validto", "datum", "date") is { Length: > 0 } until ? until : text), Pick(l, "adresa", "isporuka", "address", "delivery"), Pick(l, "broj", "porudzbina", "oznaka", "reference", "orderno", "po"), "", "") }));
            case AiKind.Certificate:
                var limits = _store.Set<QualitySpec>().Where(s => s.Active).ToList().SelectMany(s => s.Limits).Select(x => x.Property).Distinct().ToList();
                var results = l.Select(x => (Limit: limits.FirstOrDefault(n => NameMatcher.Compact(n) == x.Key), x.Value)).Where(x => x.Limit is not null).Select(x => new ReadResult(x.Limit!, Number(x.Value), "")).ToList();
                if (results.Count == 0) throw nothing;
                return map.Certificate(new(Pick(l, "rezervoar", "tank"), Pick(l, "roba", "material", "materijal"), IsoTime(Pick(l, "uzorak", "sampled")), Pick(l, "laboratorija", "laboratory"), Pick(l, "broj", "izvestaj", "number", "certificate"), Iso(Pick(l, "vazido", "validuntil")), results, ""));
            case AiKind.Credential:
                if (Pick(l, "vrsta", "type", "dozvola") is not { Length: > 0 } type) throw nothing;
                return map.Credentials(new(new() { new(type, Pick(l, "ime", "vozac", "driver", "name", "firma"), Pick(l, "registracija", "vozilo", "registration", "vehicle"), Pick(l, "broj", "number"), Pick(l, "izdao", "issuedby"), Iso(Pick(l, "izdato", "issuedon")), Iso(Pick(l, "vazido", "validuntil")), "") }));
            case AiKind.Event:
                var actions = new List<ReadAction> { new("note", text.Trim(), "") }; var flat = NameMatcher.Plain(text);
                if (new[] { "blokir", "ne sme", "neisprav", "nije isprav", "curi", "leak", "block", "unsafe" }.Any(w => flat.Contains(w, StringComparison.Ordinal)) && _store.Set<TransportUnit>().ToList().FirstOrDefault(u => !u.Blocked && NameMatcher.Compact(u.RegistrationNumber) is { Length: > 3 } r && NameMatcher.Compact(text).Contains(r, StringComparison.Ordinal)) is { } unit)
                    actions.Add(new("block_vehicle", text.Trim(), unit.RegistrationNumber));
                return map.Event(new(actions, ""));
            default: throw new TmsException("Papirni listić čita samo AI model. Unesite ga ručno na ekranu Rad bez prekida.");
        }
    }
}
