using System.Globalization;
using System.Text.RegularExpressions;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <param name="Field">Polje koje je prepoznato; prazno kada kolona ne ide nigde.</param>
/// <param name="Certain">Naziv je poznat; inače je prepoznat po delu naziva i treba ga proveriti.</param>
public record ImportColumn(string Header, string? Field, bool Certain, string? Unit, IReadOnlyList<string> Samples);
public record ImportColumns(string Kind, IReadOnlyList<ImportColumn> Columns, IReadOnlyList<string> Missing, int Rows);
/// <summary>Spisak koji je pomoćnik pročitao, pre upisa: vrsta uvoza, zaglavlje i redovi.</summary>
public record SetupListPayload(string Kind, List<string> Columns, List<List<string>> Rows);
public record ReadSetupLists(List<ReadSetupList> Lists);
public record ReadSetupList(string Kind, List<string> Columns, List<List<string>> Rows, string Unclear);

/// <summary>Uvoz za postavljanje terminala: roba, proizvodi, rezervoari, ostrva, ruke i promet starog sistema. Upis ide kroz iste provere kao ručni unos.</summary>
public partial class ImportService
{
    public const string Movements = "movements";
    public static readonly string[] SetupKeys = { "materials", "products", "tanks", "bays", "arms", Movements };

    private static ImportKind[] SetupKinds() => new ImportKind[]
    {
        new("materials", "Roba (materijali)", new[]
        {
            F("name", "Naziv", true, null, "name", "material", "materijal", "roba", "derivat", "naziv robe", "naziv materijala", "product name", "goods", "commodity"), F("code", "Šifra", false, "Po njoj se red prepoznaje pri sledećem uvozu.", "code", "sifra robe", "sifra materijala", "material code", "item code", "sku"),
            F("owner", "Dobavljač", false, "naziv ili šifra; može da izostane kada postoji samo jedan", "supplier", "owner", "vlasnik", "vlasnik robe"), F("density", "Gustina na 15 °C", true, "kg/m³ ili kg/L", "density", "density 15", "gustina", "gustina 15", "specificna tezina", "spec. gravity"),
            F("group", "Grupa robe", false, "dizel, benzin, aditiv, biokomponenta, marker, mlazno gorivo, lož ulje", "group", "category", "grupa", "kategorija", "vrsta robe")
        }),
        new("products", "Proizvodi i recepture", new[]
        {
            F("name", "Naziv", true, null, "name", "product", "proizvod", "naziv proizvoda", "product name", "grade"), F("code", "Šifra", false, "Po njoj se red prepoznaje pri sledećem uvozu.", "code", "product code", "sifra proizvoda"),
            F("components", "Sastav", true, "npr. Dizel bazni 93 %; FAME 7 %; Aditiv 300 ml/m3. Sam naziv materijala znači 100 %.", "components", "composition", "recipe", "receptura", "recept", "komponente", "blend"),
            F("recipe", "Broj recepta", false, "broj pod kojim je receptura u računaru protoka", "recipe number", "recipe no", "recept br", "program"), F("owner", "Dobavljač", false, "naziv ili šifra; može da izostane kada postoji samo jedan", "supplier", "owner", "vlasnik"),
            F("density", "Gustina na 15 °C", false, "Prazno: računa se iz sastava.", "density", "density 15", "gustina")
        }),
        new("tanks", "Rezervoari", new[]
        {
            F("name", "Naziv", true, null, "name", "tank", "rezervoar", "oznaka", "oznaka rezervoara", "tank no", "tank number", "tank name", "rez", "rezervoar br", "broj rezervoara"), F("material", "Materijal", true, "naziv ili šifra", "material", "product", "roba", "derivat", "proizvod", "naziv robe", "goods", "contents", "sadrzaj"),
            F("capacity", "Kapacitet", true, "u litrima, ako jedinica ne piše u zaglavlju ili uz broj", "capacity", "volume", "zapremina", "kapacitet l", "max volume", "nominal capacity", "nazivna zapremina", "radna zapremina", "safe fill"), F("owner", "Vlasnik robe", false, "naziv ili šifra; može da izostane kada postoji samo jedan", "owner", "stock owner", "vlasnik"),
            F("inService", "U radu", false, "da ili ne", "in service", "active", "aktivan", "u upotrebi"), F("release", "Traži puštanje robe", false, "da ili ne", "requires release", "release", "quality release"), F("commingled", "Zajednički rezervoar", false, "da ili ne", "commingled", "shared", "zajednicki")
        }),
        new("bays", "Ostrva", new[]
        {
            F("name", "Naziv", true, null, "name", "bay", "island", "ostrvo", "pretakaliste", "loading bay", "rack", "gantry", "lane"), F("station", "Stanica", false, null, "station", "punionica", "loading station"),
            F("kind", "Vrsta", false, "utovar kamiona (podrazumevano), istovar kamiona, utovar vagona, istovar vagona", "kind", "type", "tip", "namena"), F("queue", "Automatsko pozivanje", false, "da ili ne", "queue", "automatic call", "red cekanja"), F("max", "Najviše vozila", false, null, "max vehicles", "broj vozila", "mesta")
        }),
        new("arms", "Utakačke ruke", new[]
        {
            F("name", "Naziv", true, null, "name", "arm", "ruka", "utakacka ruka", "loading arm", "meter", "merno mesto", "punjac"), F("bay", "Ostrvo", true, "naziv", "bay", "island", "rack", "gantry", "lane", "pretakaliste"),
            F("product", "Proizvod", false, "naziv ili šifra; na ostrvu za istovar je to materijal", "product", "material", "materijal", "roba", "derivat", "grade"), F("tanks", "Rezervoari", false, "iz kojih ruka toči, npr. T1, ADD1", "tanks", "tank", "rezervoar", "source tank", "iz rezervoara"),
            F("fill", "Punjenje", false, "donje (podrazumevano), gornje ili crevo", "fill", "loading", "filling"), F("metering", "Merni sistem", false, "oznaka računara protoka", "metering system", "preset", "flow computer", "racunar protoka", "merilo"), F("active", "U radu", false, "da ili ne", "active", "in service", "aktivna")
        }),
        new(Movements, "Promet iz starog sistema", new[]
        {
            F("day", "Dan", true, null, "date", "day", "datum", "datum izdavanja", "datum utovara", "loading date", "posting date"), F("number", "Broj naloga", true, "nalog ili porudžbina, kako piše u starom sistemu", "order number", "order", "shipment", "nalog", "broj porudzbine", "ticket", "delivery", "load id"),
            F("goods", "Roba", true, "proizvod ili materijal, naziv ili šifra", "product", "material", "goods", "proizvod", "materijal", "derivat", "grade"), F("quantity", "Količina L15", true, "litri na 15 °C, ako jedinica ne piše u zaglavlju ili uz broj", "quantity", "kolicina", "net", "neto", "volume", "zapremina", "quantity l15", "litara"),
            F("direction", "Smer", false, "izdavanje (podrazumevano) ili prijem", "direction", "type", "vrsta", "smer"), F("document", "Dokument", false, "otpremnica ili merni listić", "document", "otpremnica", "delivery note", "ticket number", "bol"), F("line", "Stavka", false, "broj stavke ili komore, kada nalog ima istu robu više puta", "line", "compartment", "komora", "segment", "item")
        })
    };

    private readonly Dictionary<string, UnitOf> _unitOf = new(); private List<Material>? _materials; private List<Product>? _products; private Dictionary<string, LegacyMovement>? _legacy;

    /// <summary>
    /// Koja kolona je koje polje. Prvo tačan naziv (na srpskom ili engleskom), zatim naziv bez jedinice, pa naziv koji sadrži poznatu reč.
    /// Poslednja dva načina važe samo za spiskove postavljanja, gde čovek pre upisa vidi šta je prepoznato i može da ispravi.
    /// </summary>
    private (Dictionary<string, int> Columns, List<string> Ignored) Columns(ImportKind kind, List<string> head, IReadOnlyDictionary<string, string>? map) { var (columns, ignored, _) = Recognise(kind, head, map); return (columns, ignored); }
    private (Dictionary<string, int> Columns, List<string> Ignored, HashSet<string> Guessed) Recognise(ImportKind kind, List<string> head, IReadOnlyDictionary<string, string>? map)
    {
        _unitOf.Clear(); _materials = null; _products = null; _legacy = null;
        var names = new Dictionary<string, string>(); var columns = new Dictionary<string, int>(); var guessed = new HashSet<string>(); var taken = new HashSet<int>();
        foreach (var f in kind.Fields) names[Norm(f.Label)] = f.Key;
        foreach (var f in kind.Fields) foreach (var a in f.Aliases.Concat(TerminalService.Languages.Select(l => Localization.MessageCatalog.Translate(f.Label, l)))) names.TryAdd(Norm(a), f.Key);
        var texts = head.Select(h => h.Trim().TrimEnd('*').Trim()).ToList(); var setup = SetupKeys.Contains(kind.Key);
        void Take(string key, int i, bool sure) { if (taken.Contains(i) || !columns.TryAdd(key, i)) return; taken.Add(i); if (!sure) guessed.Add(key); if (setup && ListUnits.Header(texts[i]).Unit is var u && u != UnitOf.None) _unitOf[key] = u; }
        var closed = new HashSet<string>();
        foreach (var (field, header) in map ?? new Dictionary<string, string>())
        {
            if (kind.Fields.All(f => f.Key != field)) throw new TmsException($"Polje '{field}' ne postoji u ovoj vrsti uvoza.");
            closed.Add(field); if (string.IsNullOrWhiteSpace(header)) continue;
            var at = head.FindIndex(h => h.Trim() == header.Trim()); if (at < 0) throw new TmsException($"Kolona '{header}' ne postoji u tabeli.");
            Take(field, at, true);
        }
        for (var i = 0; i < texts.Count; i++) if (texts[i].Length > 0 && names.TryGetValue(Norm(texts[i]), out var key) && !closed.Contains(key)) Take(key, i, true);
        if (setup)
        {
            for (var i = 0; i < texts.Count; i++) if (texts[i].Length > 0 && names.TryGetValue(Norm(ListUnits.Header(texts[i]).Name), out var key) && !closed.Contains(key)) Take(key, i, true);
            for (var i = 0; i < texts.Count; i++)
            {
                if (texts[i].Length == 0 || taken.Contains(i)) continue;
                var text = Norm(texts[i]); var hits = names.Where(n => n.Key.Length >= 4 && text.Contains(n.Key, StringComparison.Ordinal) && !closed.Contains(n.Value) && !columns.ContainsKey(n.Value)).OrderByDescending(n => n.Key.Length).ToList();
                if (hits.Count > 0 && hits.Where(h => h.Key.Length == hits[0].Key.Length).Select(h => h.Value).Distinct().Count() == 1) Take(hits[0].Value, i, false);
            }
        }
        return (columns, head.Where((h, i) => h.Trim().Length > 0 && !taken.Contains(i)).Select(h => h.Trim()).ToList(), guessed);
    }

    /// <summary>Šta je u tabeli prepoznato, sa primerima iz prvih redova; ništa ne proverava i ne upisuje.</summary>
    public ImportColumns Inspect(string kindKey, List<List<string>> table, IReadOnlyDictionary<string, string>? map = null)
    {
        var kind = Kind(kindKey); var at = table.FindIndex(r => r.Any(c => !string.IsNullOrWhiteSpace(c))); if (at < 0) throw new TmsException("Tabela je prazna.");
        var (columns, _, guessed) = Recognise(kind, table[at], map); var rows = table.Skip(at + 1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList(); var byColumn = columns.ToDictionary(c => c.Value, c => c.Key);
        static string? Unit(UnitOf u) => u switch { UnitOf.Litre => "L", UnitOf.Hectolitre => "hL", UnitOf.CubicMetre => "m³", UnitOf.Kilogram => "kg", UnitOf.Tonne => "t", UnitOf.KgPerM3 => "kg/m³", UnitOf.KgPerLitre => "kg/L", _ => null };
        return new(kindKey, table[at].Select((h, i) => (h, i)).Where(x => x.h.Trim().Length > 0).Select(x =>
        {
            var field = byColumn.GetValueOrDefault(x.i);
            return new ImportColumn(x.h.Trim(), field, field is not null && !guessed.Contains(field), field is not null && _unitOf.TryGetValue(field, out var u) ? Unit(u) : null, rows.Select(r => r.ElementAtOrDefault(x.i) ?? "").Where(v => v.Trim().Length > 0).Distinct().Take(3).ToList());
        }).ToList(), kind.Fields.Where(f => f.Required && !columns.ContainsKey(f.Key)).Select(f => f.Label).ToList(), rows.Count);
    }

    /// <summary>Vrsta spiska po zaglavlju: ona kod koje su nađena sva obavezna polja i najviše kolona; null kada nijedna ne odgovara ili odgovara više njih.</summary>
    public string? Guess(List<string> head)
    {
        var fits = SetupKeys.Select(Kind).Select(k => (k.Key, k.Fields, Found: Recognise(k, head, null))).Where(x => x.Fields.All(f => !f.Required || x.Found.Columns.ContainsKey(f.Key))).Select(x => (x.Key, Score: x.Found.Columns.Count * 2 - x.Found.Guessed.Count)).OrderByDescending(x => x.Score).ToList();
        return fits.Count == 0 || fits.Count > 1 && fits[0].Score == fits[1].Score ? null : fits[0].Key;
    }

    // ----- Predlog pomoćnika -----
    /// <summary>Nalepljen tekst kao tabela: kolone razdvaja tabulator, tačka-zarez ili uspravna crta. Uspravne crte na krajevima reda (kako tabelu piše Markdown) ne prave kolonu.</summary>
    public static List<List<string>> TextTable(string text)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim(' ')).Where(l => l.Trim().Length > 0).ToList(); if (lines.Count == 0) return new();
        var mark = new[] { '\t', ';', '|' }.OrderByDescending(m => lines.Count(l => l.Contains(m))).First(); if (!lines[0].Contains(mark) && lines.All(l => !l.Contains(mark))) return new();
        return lines.Where(l => l.Contains(mark) && l.Any(c => c is not ('|' or '-' or ':' or ' '))).Select(l => (mark == '|' ? l.Trim('|') : l).Split(mark).Select(c => c.Trim()).ToList()).ToList();
    }
    /// <summary>Pravi predlog iz pročitanog spiska: isti pregled kao pri uvozu tabele, pa se vidi šta bi bilo upisano i šta ne može.</summary>
    public Draft Draft(ReadSetupList read)
    {
        var kind = SetupKeys.Contains(read.Kind) ? read.Kind : Guess(read.Columns) ?? throw new TmsException("Nije jasno šta je u spisku. Izaberite vrstu i uvezite tabelu na ekranu Postavljanje.");
        var payload = new SetupListPayload(kind, read.Columns.ToList(), read.Rows.Take(TableReader.MaxRows).Select(r => r.ToList()).ToList()); var findings = new List<string>();
        if (!string.IsNullOrWhiteSpace(read.Unclear)) findings.Add($"Nejasno na papiru: {read.Unclear.Trim()}");
        var title = Kind(kind).Title; var summary = $"Pročitano redova: {payload.Rows.Count}.";
        try
        {
            var r = Apply(payload, false); findings.AddRange(r.Ignored.Count > 0 ? new[] { $"Kolone koje se ne uvoze: {string.Join(", ", r.Ignored)}." } : Array.Empty<string>());
            findings.AddRange(r.Rows.Where(x => x.Errors.Count > 0).Take(30).Select(x => $"Red {x.Row}: {x.Errors[0]}"));
            summary = $"Pročitano redova: {r.Rows.Count}. Novih {r.New}, izmenjenih {r.Updated}, istih {r.Same}, sa greškom {r.Errors}.";
        }
        catch (TmsException ex) { findings.Add(ex.Message); }
        return new Draft(AiProposalKind.SetupImport, title, summary, payload, findings);
    }
    public ImportResult Apply(SetupListPayload p, bool apply)
    {
        if (!SetupKeys.Contains(p.Kind)) throw TmsException.NotFound("Vrsta uvoza");
        return Run(p.Kind, new[] { p.Columns }.Concat(p.Rows).ToList(), "pročitan spisak", apply);
    }

    // ----- Redovi -----
    [GeneratedRegex(@"^[1-9]\d{0,2}\.\d{3}$")] private static partial Regex Thousands();
    private sealed partial class Cells
    {
        /// <summary>Broj bez jedinice koja stoji uz njega; jedinica iz ćelije ima prednost nad jedinicom iz zaglavlja.</summary>
        public (decimal? Value, UnitOf Unit) Measure(string key, UnitOf fromHeader)
        {
            if (this[key] is not { } text) return (null, UnitOf.None);
            var (number, unit) = ListUnits.Cell(text); if (unit == UnitOf.None && number != text) { Bad(key); return (null, unit); }
            if (unit == UnitOf.None) unit = fromHeader;
            // „0,835“ je uvek decimalan broj. „9.000“ litara bi se pročitalo kao 9, a skoro sigurno je devet hiljada, pa se pita čovek.
            if (number.StartsWith("0,")) number = number.Replace(',', '.');
            else if (unit is UnitOf.None or UnitOf.Litre or UnitOf.Kilogram && Thousands().IsMatch(number)) { Bad(key, "nejasno da li je tačka znak za hiljade"); return (null, unit); }
            _v[key] = number; var value = Number(key); _v[key] = text; return (value, unit);
        }
        public DateOnly? Day(string key)
        {
            if (this[key] is not { } text) return null;
            if (text.Contains(':')) _v[key] = text[..text.LastIndexOfAny(new[] { ' ', 'T' }, text.IndexOf(':'))];      // vreme ne treba, poredi se po danu
            return Date(key) is { } d ? DateOnly.FromDateTime(d) : null;
        }
        public bool? Yes(string key) => One(key, ("da yes 1 true x", true), ("ne no 0 false", false));
    }
    private (string, string, ImportAction) SetupRow(string kind, Cells c, List<string> errors) => kind switch { "materials" => MaterialRow(c, errors), "products" => ProductRow(c, errors), "tanks" => TankRow(c, errors), "bays" => BayRow(c, errors), "arms" => ArmRow(c, errors), _ => MovementRow(c, errors) };

    private UnitOf UnitFor(string key) => _unitOf.GetValueOrDefault(key);
    private int OwnerOf(Cells c, int current, List<string> errors)
    {
        if (c["owner"] is not null) return Company(c, "owner", errors)?.Id ?? 0;
        if (current > 0) return current;
        var suppliers = Companies.Where(x => x.Types.HasFlag(CompanyType.Supplier)).ToList(); if (suppliers.Count == 1) return suppliers[0].Id;
        errors.Add("Nije jasno čija je roba: dodajte kolonu sa dobavljačem, odnosno vlasnikom robe."); return 0;
    }
    private decimal? DensityOf(Cells c, List<string> errors)
    {
        var (value, unit) = c.Measure("density", UnitFor("density")); if (value is not { } v) return null;
        v = ListUnits.Density(v, unit); if (v is < 300 or > 2000) { errors.Add($"Gustina {v.ToString("0.###", CultureInfo.InvariantCulture)} kg/m3 nije moguća; proverite jedinicu."); return null; }
        return v;
    }
    private List<Material> Materials => _materials ??= _store.Set<Material>().ToList();
    private List<Product> Products => _products ??= _store.Set<Product>().ToList();
    private Material? MaterialOf(string? text) => text is null ? null : Materials.FirstOrDefault(m => m.Code == text) ?? Materials.FirstOrDefault(m => Norm(m.Name) == Norm(text));
    private Product? ProductOf(string? text) => text is null ? null : Products.FirstOrDefault(m => m.Code == text) ?? Products.FirstOrDefault(m => Norm(m.Name) == Norm(text));

    private (string, string, ImportAction) MaterialRow(Cells c, List<string> errors)
    {
        string name = c["name"]!; var code = c["code"]; var old = (code is null ? null : _store.Set<Material>().FirstOrDefault(m => m.Code == code)) ?? _store.Set<Material>().ToList().FirstOrDefault(m => Norm(m.Name) == Norm(name) && (code is null || string.IsNullOrEmpty(m.Code)));
        var next = old is null ? new Material() : Audit.Copy(old); next.Name = name; next.Code = code ?? next.Code; next.OwnerId = OwnerOf(c, next.OwnerId, errors); next.Density15 = DensityOf(c, errors) ?? next.Density15;
        next.Group = c.One("group", ("dizel diesel gasoil gasno", MaterialGroup.Diesel), ("benzin gasoline petrol motorni", MaterialGroup.Gasoline), ("aditiv additive", MaterialGroup.Additive), ("biokomponenta bio fame etanol ethanol biocomponent", MaterialGroup.Biocomponent), ("marker", MaterialGroup.Marker), ("mlaznogorivo mlazno jet jetfuel kerozin kerosene", MaterialGroup.JetFuel), ("lozulje loz heatingoil", MaterialGroup.HeatingOil)) ?? next.Group;
        return Done(name, code ?? name, old, next, errors, _master.Save);
    }

    [GeneratedRegex(@"\s*[;+\n]\s*|,\s+(?=\p{L})")] private static partial Regex Parts();
    [GeneratedRegex(@"^(?<name>.+?)\s*[:=]?\s*(?<q>\d+(?:[.,]\d+)?)\s*(?<u>%|ml/m3|ml/m³|ppm)$", RegexOptions.IgnoreCase)] private static partial Regex Part();
    private (string, string, ImportAction) ProductRow(Cells c, List<string> errors)
    {
        string name = c["name"]!; var code = c["code"]; var old = (code is null ? null : _store.Set<Product>().FirstOrDefault(m => m.Code == code)) ?? _store.Set<Product>().ToList().FirstOrDefault(m => Norm(m.Name) == Norm(name) && (code is null || string.IsNullOrEmpty(m.Code)));
        var next = old is null ? new Product() : Audit.Copy(old); next.Name = name; next.Code = code ?? next.Code; var parts = new List<ProductComponent>();
        foreach (var text in Parts().Split(c["components"]!).Where(p => p.Length > 0))
        {
            // Prvo ceo tekst kao naziv: „Benzin BMB-95“ nije 95 %.
            if (MaterialOf(text) is { } whole) { parts.Add(new ProductComponent { MaterialId = whole.Id, Percent = 100 }); continue; }
            var m = Part().Match(text); var material = m.Success ? MaterialOf(m.Groups["name"].Value.Trim()) : null;
            if (material is null) { errors.Add($"Sastav: materijal '{(m.Success ? m.Groups["name"].Value.Trim() : text)}' ne postoji ili količina nije jasna (npr. FAME 7 %)."); continue; }
            var q = decimal.Parse(m.Groups["q"].Value.Replace(',', '.'), CultureInfo.InvariantCulture); var percent = m.Groups["u"].Value == "%";
            parts.Add(new ProductComponent { MaterialId = material.Id, Percent = percent ? q : 0, IsAdditive = !percent, DosageMlPerM3 = percent ? 0 : q });
        }
        next.Components = parts; var materials = parts.Select(p => Materials.First(m => m.Id == p.MaterialId)).ToList();
        next.OwnerId = c["owner"] is null && next.OwnerId == 0 && materials.Select(m => m.OwnerId).Distinct().Count() == 1 ? materials[0].OwnerId : OwnerOf(c, next.OwnerId, errors);
        var main = parts.Where(p => !p.IsAdditive).ToList(); next.Density15 = DensityOf(c, errors) ?? (next.Density15 > 0 ? next.Density15 : Math.Round(main.Sum(p => p.Percent / 100m * Materials.First(m => m.Id == p.MaterialId).Density15), 1));
        if (c.Number("recipe") is { } recipe) next.RecipeNumber = (int)recipe;
        return Done(name, code ?? name, old, next, errors, _master.Save);
    }

    private (string, string, ImportAction) TankRow(Cells c, List<string> errors)
    {
        var name = c["name"]!; var old = _store.Set<Tank>().ToList().FirstOrDefault(t => Norm(t.Name) == Norm(name)); var next = old is null ? new Tank() : Audit.Copy(old); var material = MaterialOf(c["material"]);
        if (material is null) c.Unknown("material"); next.Name = name; next.MaterialId = material?.Id ?? 0; next.OwnerId = c["owner"] is null && next.OwnerId == 0 && material is not null ? material.OwnerId : OwnerOf(c, next.OwnerId, errors);
        var (value, unit) = c.Measure("capacity", UnitFor("capacity"));
        if (value is { } v)
        {
            if (ListUnits.Litres(v, unit, material?.Density15 ?? 0) is not { } litres) c.Bad("capacity", "litri, m³ ili tone");
            else if (litres < 100) errors.Add($"Kapacitet od {litres.ToString("0.###", CultureInfo.InvariantCulture)} L nije verovatan; proverite jedinicu i znak za hiljade.");
            else next.CapacityL = litres;
        }
        next.InService = c.Yes("inService") ?? next.InService; next.RequiresRelease = c.Yes("release") ?? next.RequiresRelease; next.Commingled = c.Yes("commingled") ?? next.Commingled;
        return Done(name, name, old, next, errors, _master.Save);
    }
    private (string, string, ImportAction) BayRow(Cells c, List<string> errors)
    {
        var name = c["name"]!; var old = _store.Set<Bay>().ToList().FirstOrDefault(b => Norm(b.Name) == Norm(name)); var next = old is null ? new Bay() : Audit.Copy(old); next.Name = name; next.Station = c["station"] ?? next.Station;
        var kind = c.One("kind", ("utovarkamiona utovar kamion truckloading loading", BayKind.TruckLoading), ("istovarkamiona istovar truckunloading unloading", BayKind.TruckUnloading), ("utovarvagona utovarvoza railloading", BayKind.RailLoading), ("istovarvagona istovarvoza railunloading", BayKind.RailUnloading));
        next.Kind = kind ?? next.Kind; next.QueueEnabled = c.Yes("queue") ?? (old is null ? next.Kind == BayKind.TruckLoading : next.QueueEnabled); if (c.Number("max") is { } max) next.MaxVehicles = (int)max;
        return Done(name, name, old, next, errors, _master.Save);
    }
    private (string, string, ImportAction) ArmRow(Cells c, List<string> errors)
    {
        var name = c["name"]!; var bay = _store.Set<Bay>().ToList().FirstOrDefault(b => Norm(b.Name) == Norm(c["bay"])); if (bay is null) c.Unknown("bay");
        var old = _store.Set<Arm>().ToList().FirstOrDefault(a => Norm(a.Name) == Norm(name)); var next = old is null ? new Arm() : Audit.Copy(old); next.Name = name; next.BayId = bay?.Id ?? 0; next.MeteringSystem = c["metering"] ?? next.MeteringSystem;
        next.Fill = c.One("fill", ("donje bottom", FillType.Bottom), ("gornje top", FillType.Top), ("crevo hose", FillType.Hose)) ?? (old is null && bay?.Kind is BayKind.TruckUnloading or BayKind.RailUnloading ? FillType.Hose : next.Fill); next.Active = c.Yes("active") ?? next.Active;
        var loading = bay?.Kind is BayKind.TruckLoading or BayKind.RailLoading;
        if (c["product"] is { } goods) { if (loading) { next.ProductId = ProductOf(goods)?.Id; next.MaterialId = null; } else { next.MaterialId = MaterialOf(goods)?.Id; next.ProductId = null; } if (bay is not null && next.ProductId is null && next.MaterialId is null) c.Unknown("product"); }
        if (c["tanks"] is { } list)
        {
            var tanks = _store.Set<Tank>().ToList(); next.Tanks = new();
            foreach (var text in list.Split(new[] { ',', ';', '+', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (tanks.FirstOrDefault(t => Norm(t.Name) == Norm(text)) is not { } tank) { errors.Add($"Rezervoari: '{text}' ne postoji."); continue; }
                if (Products.FirstOrDefault(p => p.Id == next.ProductId) is { } product && product.Components.All(x => x.MaterialId != tank.MaterialId)) { errors.Add($"Rezervoar {tank.Name} nema robu koja ulazi u {product.Name}."); continue; }
                if (next.Tanks.Any(t => t.MaterialId == tank.MaterialId)) { errors.Add($"Za istu robu su navedena dva rezervoara; ruka toči iz jednog ({tank.Name})."); continue; }
                next.Tanks.Add(new TankAssignment { MaterialId = tank.MaterialId, TankId = tank.Id });
            }
        }
        return Done(name, name, old, next, errors, _master.Save);
    }
    private static string LegacyKey(LegacyMovement m) => $"{m.Day:yyyyMMdd}|{Norm(m.Number)}|{m.Direction}|{m.ProductId}|{m.MaterialId}|{Norm(m.Document)}";
    private (string, string, ImportAction) MovementRow(Cells c, List<string> errors)
    {
        var number = c["number"]!; var day = c.Day("day"); var direction = c.One("direction", ("izdavanje izdato otprema utovar izlaz out dispatch loading issue prodaja", TransactionDirection.Dispatch), ("prijem primljeno istovar ulaz in receipt unloading nabavka", TransactionDirection.Receipt)) ?? TransactionDirection.Dispatch;
        var goods = c["goods"]; var product = ProductOf(goods); var material = product is null ? MaterialOf(goods) : null; if (product is null && material is null) c.Unknown("goods");
        var (value, unit) = c.Measure("quantity", UnitFor("quantity")); var litres = value is { } v ? ListUnits.Litres(v, unit, product?.Density15 ?? material?.Density15 ?? 0) : null; if (value is not null && litres is null) c.Bad("quantity", "litri, m³ ili tone");
        if (litres is <= 0) errors.Add("Količina mora biti veća od nule.");
        var next = new LegacyMovement { Day = day ?? default, Number = number, Document = string.Join(" / ", new[] { c["document"], c["line"] }.Where(x => x is not null)) is { Length: > 0 } d ? d : null, Direction = direction, ProductId = product?.Id, MaterialId = material?.Id, QuantityL = litres ?? 0, ImportedUtc = _journal.Now };
        _legacy ??= _store.Set<LegacyMovement>().ToList().GroupBy(LegacyKey).ToDictionary(g => g.Key, g => g.First()); var key = LegacyKey(next); var old = _legacy.GetValueOrDefault(key);
        if (old is not null) { next.Id = old.Id; next.Version = old.Version; next.ImportedUtc = old.ImportedUtc; }
        return Done(number, key, old, next, errors, m => { if (_master.DryRun) return m; if (m.Id == 0) return _store.Add(m); _store.Update(m); return m; });
    }
}
