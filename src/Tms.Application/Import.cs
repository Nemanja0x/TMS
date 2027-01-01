using System.Globalization;
using System.Text;
using Tms.Domain;

namespace Tms.Application;

/// <param name="Aliases">Drugi nazivi zaglavlja koji se prepoznaju (i na engleskom).</param>
public record ImportField(string Key, string Label, bool Required, string[] Aliases, string? Hint = null);
public record ImportKind(string Key, string Title, IReadOnlyList<ImportField> Fields);
public enum ImportAction { New, Update, Same, Error }
public record ImportRow(int Row, string Name, ImportAction Action, IReadOnlyList<string> Errors);
public record ImportResult(string Kind, IReadOnlyList<string> Columns, IReadOnlyList<string> Ignored, int New, int Updated, int Same, int Errors, IReadOnlyList<ImportRow> Rows, bool Applied);

/// <summary>
/// Uvoz šifarnika i porudžbina iz tabele. Red koji već postoji (po šifri ili registraciji) se menja, ostali se dodaju;
/// prazno polje ostavlja postojeću vrednost. Pregled koristi ista pravila kao upis, pa se greške vide pre nego što se išta promeni.
/// </summary>
public class ImportService
{
    private readonly ITmsStore _store; private readonly MasterDataService _master; private readonly OrderService _orders; private readonly Journal _journal;
    public ImportService(ITmsStore store, MasterDataService master, OrderService orders, Journal journal) { _store = store; _master = master; _orders = orders; _journal = journal; }

    private static ImportField F(string key, string label, bool required, string? hint, params string[] aliases) => new(key, label, required, aliases, hint);
    public static readonly IReadOnlyList<ImportKind> Kinds = new ImportKind[]
    {
        new("companies", "Kompanije", new[]
        {
            F("name", "Naziv", true, null, "name", "company", "kompanija"), F("code", "Šifra", false, "Po njoj se red prepoznaje pri sledećem uvozu.", "code", "external id", "sifra iz erp-a", "customer number"),
            F("types", "Tip", false, "kupac, dobavljač, prevoznik; više njih odvojeno zarezom", "type", "types", "tipovi"), F("priority", "Prioritet", false, "1 do 3", "priority"),
            F("location", "Adresa", false, null, "address", "lokacija")
        }),
        new("persons", "Vozači", new[]
        {
            F("firstName", "Ime", true, null, "first name", "given name"), F("lastName", "Prezime", true, null, "last name", "surname"), F("carrier", "Prevoznik", true, "naziv ili šifra", "carrier", "haulier"),
            F("adr", "ADR važi do", false, null, "adr", "adr valid until")
        }),
        new("units", "Kamioni, prikolice i vagoni", new[]
        {
            F("registration", "Registracija", true, "Po njoj se red prepoznaje pri sledećem uvozu.", "registration", "plate", "registracioni broj", "wagon number", "broj vagona"), F("kind", "Vrsta", true, "kamion, prikolica, poluprikolica, lokomotiva, vagon", "kind", "type", "tip"),
            F("carrier", "Prevoznik", true, "naziv ili šifra", "carrier", "haulier"), F("name", "Naziv", false, null, "name"), F("tare", "Tara kg", false, null, "tare", "tare kg", "tara"), F("gross", "Najveća masa kg", false, null, "gross", "gross kg", "bruto", "bruto kg"),
            F("compartments", "Komore L", false, "zapremine redom, npr. 7000/6000/5000", "compartments", "compartments l", "komore"), F("loading", "Punjenje", false, "donje, gornje ili oba", "loading"), F("adr", "ADR važi do", false, null, "adr", "adr valid until"),
            F("tag", "Oznaka (RFID)", false, null, "tag", "rfid", "kartica", "card")
        }),
        new("vehicles", "Vozila", new[]
        {
            F("truck", "Kamion", true, "registracija", "truck", "tractor"), F("carrier", "Prevoznik", true, "naziv ili šifra", "carrier", "haulier"), F("trailer", "Prikolica", false, "registracija", "trailer"), F("semiTrailer", "Poluprikolica", false, "registracija", "semi-trailer", "semitrailer")
        }),
        new("orders", "Porudžbine", new[]
        {
            F("number", "Broj porudžbine", true, "Po njemu se red prepoznaje pri sledećem uvozu.", "order number", "order", "broj", "external id"), F("type", "Vrsta", false, "prodaja (podrazumevano) ili nabavka", "type", "kind"),
            F("partner", "Partner", true, "kupac ili dobavljač, naziv ili šifra", "partner", "customer", "supplier", "kupac", "dobavljac"), F("item", "Proizvod ili materijal", true, "naziv ili šifra", "product", "material", "proizvod", "materijal"),
            F("quantity", "Količina L15", false, "Prazno samo kod ugovorne porudžbine.", "quantity", "quantity l15", "kolicina"), F("contract", "Ugovorna", false, "da ili ne", "contract"), F("from", "Važi od", false, null, "valid from", "from"), F("to", "Važi do", false, null, "valid to", "to"),
            F("price", "Cena za 1000 L", false, null, "price", "unit price", "cena"), F("receiver", "Primalac", false, "naziv ili šifra", "receiver", "ship to"), F("address", "Adresa isporuke", false, null, "delivery address", "address", "adresa"),
            F("owner", "Vlasnik robe", false, "naziv ili šifra", "owner", "stock owner"), F("mode", "Prevoz", false, "drum, železnica, brod, cevovod", "mode", "transport"), F("note", "Napomena", false, null, "note")
        })
    };

    public static ImportKind Kind(string key) => Kinds.FirstOrDefault(k => k.Key == key) ?? throw TmsException.NotFound("Vrsta uvoza");

    /// <summary>Prazna tabela sa zaglavljem na jeziku korisnika; prevedeni nazivi se pri uvozu prepoznaju kao i srpski.</summary>
    public static byte[] Template(string key, Func<string, string> translate) => Spreadsheet.Write(translate(Kind(key).Title), Kind(key).Fields.Select(f => translate(f.Label)).ToList(), Array.Empty<IReadOnlyList<object?>>());

    /// <summary>Bez dijakritika, znakova i velikih slova, da se zaglavlja i nazivi prepoznaju i kada su kucani drugačije.</summary>
    private static string Norm(string? s)
    {
        var sb = new StringBuilder();
        foreach (var c in (s ?? "").Trim().ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD)) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    private sealed class Cells
    {
        private readonly Dictionary<string, string> _v; private readonly List<string> _errors; private readonly ImportKind _kind;
        public Cells(ImportKind kind, Dictionary<string, string> v, List<string> errors) { _kind = kind; _v = v; _errors = errors; }
        public string? this[string key] => _v.TryGetValue(key, out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
        private string Label(string key) => _kind.Fields.First(f => f.Key == key).Label;
        public void Bad(string key, string? hint = null) => _errors.Add($"{Label(key)}: vrednost '{this[key]}' nije ispravna{(hint is null ? "" : $" ({hint})")}.");
        public void Unknown(string key) => _errors.Add($"{Label(key)}: '{this[key]}' ne postoji.");
        public decimal? Number(string key)
        {
            if (this[key] is not { } s) return null;
            s = s.Replace(" ", "").Replace("\u00a0", "");
            // Kada su prisutna oba znaka, decimalni je onaj poslednji; jedan znak ispred tačno tri cifre je dvosmislen i odbija se.
            int dot = s.LastIndexOf('.'), comma = s.LastIndexOf(',');
            if (dot >= 0 && comma >= 0) s = dot > comma ? s.Replace(",", "") : s.Replace(".", "").Replace(',', '.');
            else if (comma >= 0) { if (s.Count(c => c == ',') > 1) s = s.Replace(",", ""); else if (s.Length - comma == 4) { Bad(key, "nejasno da li je zarez decimalni znak"); return null; } else s = s.Replace(',', '.'); }
            else if (s.Count(c => c == '.') > 1) s = s.Replace(".", "");
            if (decimal.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v)) return v;
            Bad(key); return null;
        }
        private static readonly string[] Dates = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "d.M.yyyy", "d.M.yyyy.", "d. M. yyyy", "d. M. yyyy." };
        public DateTime? Date(string key)
        {
            if (this[key] is not { } s) return null;
            if (DateTime.TryParseExact(s, Dates, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)) return d;
            Bad(key, "datum kao 2027-03-15 ili 15.3.2027"); return null;
        }
        public T? One<T>(string key, params (string Words, T Value)[] options) where T : struct
        {
            if (this[key] is null) return null;
            var n = Norm(this[key]); foreach (var (words, value) in options) if (words.Split(' ').Contains(n)) return value;
            Bad(key, _kind.Fields.First(f => f.Key == key).Hint); return null;
        }
    }

    public ImportResult Run(string kindKey, byte[] data, string fileName, bool apply)
    {
        var kind = Kind(kindKey); var table = TableReader.Read(data, fileName);
        var headAt = table.FindIndex(r => r.Any(c => !string.IsNullOrWhiteSpace(c)));
        if (headAt < 0) throw new TmsException("Tabela je prazna.");
        // Zaglavlje: naziv polja na bilo kom podržanom jeziku ili neki od uobičajenih naziva.
        var names = new Dictionary<string, string>();
        foreach (var f in kind.Fields) names[Norm(f.Label)] = f.Key;
        foreach (var f in kind.Fields) foreach (var a in f.Aliases.Concat(TerminalService.Languages.Select(l => Localization.MessageCatalog.Translate(f.Label, l)))) names.TryAdd(Norm(a), f.Key);
        var columns = new Dictionary<string, int>(); var ignored = new List<string>();
        for (var i = 0; i < table[headAt].Count; i++)
        {
            var h = table[headAt][i].Trim(); if (h.Length == 0) continue;
            if (!names.TryGetValue(Norm(h.TrimEnd('*')), out var key) || !columns.TryAdd(key, i)) ignored.Add(h);
        }
        var missing = kind.Fields.Where(f => f.Required && !columns.ContainsKey(f.Key)).Select(f => f.Label).ToList();
        if (missing.Count > 0) throw new TmsException($"Nedostaju kolone: {string.Join(", ", missing)}.", 400, missing);

        List<ImportRow> Pass(bool write)
        {
            _master.DryRun = _orders.DryRun = !write; _companies = null; _units = null;
            try
            {
                var seen = new Dictionary<string, int>(); var rows = new List<ImportRow>();
                for (var i = headAt + 1; i < table.Count; i++)
                {
                    if (table[i].All(string.IsNullOrWhiteSpace)) continue;
                    var errors = new List<string>(); var cells = new Cells(kind, columns.ToDictionary(c => c.Key, c => table[i].ElementAtOrDefault(c.Value) ?? ""), errors);
                    foreach (var f in kind.Fields.Where(f => f.Required && cells[f.Key] is null)) errors.Add($"Polje '{f.Label}' je obavezno.");
                    var name = ""; var action = ImportAction.Error;
                    if (errors.Count == 0)
                        try
                        {
                            (name, var identity, action) = kindKey switch { "companies" => CompanyRow(cells, errors), "persons" => PersonRow(cells, errors), "units" => UnitRow(cells, errors), "vehicles" => VehicleRow(cells, errors), _ => OrderRow(cells, errors) };
                            if (errors.Count == 0 && !seen.TryAdd(Norm(identity), i + 1)) errors.Add($"Isti zapis je već u redu {seen[Norm(identity)]}.");
                        }
                        catch (TmsException ex) { errors.Add(ex.Message); }
                    rows.Add(new ImportRow(i + 1, name, errors.Count > 0 ? ImportAction.Error : action, errors));
                }
                return rows;
            }
            finally { _master.DryRun = _orders.DryRun = false; }
        }
        var result = Pass(false); var bad = result.Count(r => r.Action == ImportAction.Error);
        if (result.Count == 0) throw new TmsException("Tabela je prazna.");
        if (apply)
        {
            if (bad > 0) throw new TmsException($"Uvoz nije izvršen: {bad} redova ima grešku.", 422, result.Where(r => r.Errors.Count > 0).Take(50).SelectMany(r => r.Errors.Select(e => $"{r.Row}: {e}")).ToList());
            result = Pass(true);
            // Sve ili ništa: greška koja se pojavi tek pri upisu (npr. dve kolone koje se sudaraju) poništava ceo uvoz.
            if (result.FirstOrDefault(r => r.Errors.Count > 0) is { } failed) throw new TmsException($"Uvoz nije izvršen: red {failed.Row}. {failed.Errors[0]}", 422);
            _journal.Write(LogCategory.Operator, $"Uvoz iz tabele '{fileName}' ({kind.Title}): novih {result.Count(r => r.Action == ImportAction.New)}, izmenjenih {result.Count(r => r.Action == ImportAction.Update)}.");
        }
        int Count(ImportAction a) => result.Count(r => r.Action == a);
        return new ImportResult(kindKey, kind.Fields.Where(f => columns.ContainsKey(f.Key)).Select(f => f.Label).ToList(), ignored, Count(ImportAction.New), Count(ImportAction.Update), Count(ImportAction.Same), bad, result, apply);
    }

    // ----- Redovi po vrsti -----
    private List<Company>? _companies; private Dictionary<string, TransportUnit>? _units;
    private List<Company> Companies => _companies ??= _store.Set<Company>().ToList();
    private Company? Company(Cells c, string key, List<string> errors)
    {
        if (c[key] is not { } text) return null;
        var found = Companies.FirstOrDefault(x => x.ExternalId == text) ?? Companies.FirstOrDefault(x => Norm(x.Name) == Norm(text));
        if (found is null) c.Unknown(key);
        return found;
    }
    private static (string, string, ImportAction) Done<T>(string name, string identity, T? old, T next, List<string> errors, Func<T, T> save) where T : Entity
    {
        if (errors.Count > 0) return (name, identity, ImportAction.Error);
        if (old is not null && Audit.Diff(old, next).Count == 0) return (name, identity, ImportAction.Same);
        save(next);
        return (name, identity, old is null ? ImportAction.New : ImportAction.Update);
    }

    private (string, string, ImportAction) CompanyRow(Cells c, List<string> errors)
    {
        var name = c["name"]!; var code = c["code"];
        var old = code is null ? null : Companies.FirstOrDefault(x => x.ExternalId == code);
        old ??= Companies.FirstOrDefault(x => Norm(x.Name) == Norm(name) && (code is null || string.IsNullOrEmpty(x.ExternalId)));
        var next = old is null ? new Company { Types = CompanyType.Customer } : Audit.Copy(old);
        next.Name = name; next.ExternalId = code ?? next.ExternalId;
        if (c["types"] is { } text)
        {
            next.Types = CompanyType.None;
            foreach (var part in text.Split(new[] { ',', ';', '/', '+' }, StringSplitOptions.RemoveEmptyEntries))
                switch (Norm(part)) { case "kupac" or "customer": next.Types |= CompanyType.Customer; break; case "dobavljac" or "supplier": next.Types |= CompanyType.Supplier; break; case "prevoznik" or "carrier" or "haulier": next.Types |= CompanyType.Carrier; break; default: c.Bad("types", "kupac, dobavljač, prevoznik"); break; }
        }
        if (c.Number("priority") is { } priority) next.Priority = (int)priority;
        if (c["location"] is { } address && next.Locations.All(l => l.Address != address)) next.Locations.Add(new CompanyLocation { Name = address, Address = address });
        return Done(name, code ?? name, old, next, errors, _master.Save);
    }
    private (string, string, ImportAction) PersonRow(Cells c, List<string> errors)
    {
        var carrier = Company(c, "carrier", errors); string first = c["firstName"]!, last = c["lastName"]!;
        var old = carrier is null ? null : _store.Set<Person>().Where(p => p.CarrierId == carrier.Id).ToList().FirstOrDefault(p => Norm(p.FullName) == Norm($"{first} {last}"));
        var next = old is null ? new Person { Type = PersonType.TruckDriver } : Audit.Copy(old); next.FirstName = first; next.LastName = last; next.CarrierId = carrier?.Id ?? 0;
        next.AdrValidUntil = c.Date("adr") ?? next.AdrValidUntil;
        return Done(next.FullName, $"{first} {last} {carrier?.Id}", old, next, errors, p => _master.Save(p));
    }
    private (string, string, ImportAction) UnitRow(Cells c, List<string> errors)
    {
        var registration = c["registration"]!.ToUpperInvariant(); var old = _store.Set<TransportUnit>().FirstOrDefault(u => u.RegistrationNumber == registration);
        var next = old is null ? new TransportUnit { BottomLoading = true } : Audit.Copy(old); next.RegistrationNumber = registration; next.CarrierId = Company(c, "carrier", errors)?.Id ?? next.CarrierId;
        next.Kind = c.One("kind", ("kamion truck tegljac tractor", TransportUnitKind.Truck), ("prikolica trailer", TransportUnitKind.Trailer), ("poluprikolica semitrailer", TransportUnitKind.SemiTrailer), ("lokomotiva locomotive", TransportUnitKind.Locomotive), ("vagon wagon railcar", TransportUnitKind.Wagon)) ?? next.Kind;
        next.Name = c["name"] ?? (next.Name.Length > 0 ? next.Name : registration); next.TareKg = c.Number("tare") ?? next.TareKg; next.GrossKg = c.Number("gross") ?? next.GrossKg; next.TagSerial = c["tag"] ?? next.TagSerial; next.AdrValidUntil = c.Date("adr") ?? next.AdrValidUntil;
        if (c.One("loading", ("donje bottom", 1), ("gornje top", 2), ("oba both", 3)) is { } loading) { next.BottomLoading = (loading & 1) != 0; next.TopLoading = (loading & 2) != 0; }
        if (next.Kind is TransportUnitKind.Locomotive or TransportUnitKind.Wagon && old is null && c["loading"] is null) next.BottomLoading = false;
        if (c["compartments"] is { } text)
        {
            var sizes = text.Split(new[] { '/', ';', '+' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => decimal.TryParse(s.Replace(" ", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0).ToList();
            if (sizes.Count == 0 || sizes.Any(s => s <= 0)) c.Bad("compartments", "zapremine redom, npr. 7000/6000/5000");
            // Ako su zapremine iste, zadržavaju se i najmanje količine unete ranije.
            else if (!sizes.SequenceEqual(next.Compartments.OrderBy(x => x.Number).Select(x => x.CapacityL))) next.Compartments = sizes.Select((s, i) => new Compartment { Number = i + 1, CapacityL = s }).ToList();
        }
        return Done(registration, registration, old, next, errors, _master.Save);
    }
    private (string, string, ImportAction) VehicleRow(Cells c, List<string> errors)
    {
        _units ??= _store.Set<TransportUnit>().ToList().GroupBy(u => Norm(u.RegistrationNumber)).ToDictionary(g => g.Key, g => g.First());
        TransportUnit? Unit(string key) { if (c[key] is not { } s) return null; if (_units.TryGetValue(Norm(s), out var u)) return u; c.Unknown(key); return null; }
        TransportUnit? truck = Unit("truck"), trailer = Unit("trailer"), semi = Unit("semiTrailer"); var carrier = Company(c, "carrier", errors);
        if (trailer is not null && trailer.Kind != TransportUnitKind.Trailer) c.Bad("trailer"); if (semi is not null && semi.Kind != TransportUnitKind.SemiTrailer) c.Bad("semiTrailer");
        var old = truck is null ? null : _store.Set<Vehicle>().FirstOrDefault(v => v.TruckId == truck.Id);
        var next = old is null ? new Vehicle() : Audit.Copy(old); next.CarrierId = carrier?.Id ?? 0; next.TruckId = truck?.Id ?? 0; next.TrailerId = trailer?.Id ?? next.TrailerId; next.SemiTrailerId = semi?.Id ?? next.SemiTrailerId;
        return Done(truck?.RegistrationNumber ?? c["truck"]!, c["truck"]!, old, next, errors, _master.Save);
    }
    private (string, string, ImportAction) OrderRow(Cells c, List<string> errors)
    {
        var number = c["number"]!; var type = c.One("type", ("prodaja sales sale prodajna", OrderType.Sales), ("nabavka purchase kupovina", OrderType.Purchase)) ?? OrderType.Sales;
        var old = _store.Set<Order>().FirstOrDefault(o => o.ExternalId == number && o.Type == type);
        var next = old is null ? new Order { Type = type } : Audit.Copy(old); next.ExternalId = number; next.PartnerId = Company(c, "partner", errors)?.Id ?? 0;
        var item = c["item"]!;
        if (type == OrderType.Sales) { next.ProductId = _store.Set<Product>().ToList().FirstOrDefault(p => p.Code == item || Norm(p.Name) == Norm(item))?.Id; if (next.ProductId is null) c.Unknown("item"); }
        else { next.MaterialId = _store.Set<Material>().ToList().FirstOrDefault(m => m.Code == item || Norm(m.Name) == Norm(item))?.Id; if (next.MaterialId is null) c.Unknown("item"); }
        next.Quantity = c.Number("quantity") ?? next.Quantity; next.Contract = c.One("contract", ("da yes 1 true", true), ("ne no 0 false", false)) ?? next.Contract;
        next.ValidFrom = c.Date("from") ?? next.ValidFrom; next.ValidTo = c.Date("to") ?? next.ValidTo; next.UnitPrice = c.Number("price") ?? next.UnitPrice;
        next.ReceiverId = Company(c, "receiver", errors)?.Id ?? next.ReceiverId; next.StockOwnerId = Company(c, "owner", errors)?.Id ?? next.StockOwnerId; next.DeliveryAddress = c["address"] ?? next.DeliveryAddress; next.Note = c["note"] ?? next.Note;
        next.SubType = c.One("mode", ("drum truck road kamion", TransportMode.Truck), ("zeleznica rail voz", TransportMode.Rail), ("brod ship vessel", TransportMode.Ship), ("cevovod pipeline", TransportMode.Pipeline)) ?? next.SubType;
        return Done(number, $"{type}|{number}", old, next, errors, _orders.Save);
    }
}
