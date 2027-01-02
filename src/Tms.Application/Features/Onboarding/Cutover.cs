using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record CompareRow(DateOnly Day, string Number, string Goods, TransactionDirection Direction, decimal LegacyL, decimal TmsL15, decimal Difference, CompareState State, CompareCause Cause, string Explanation, int? ShipmentId);
public record CompareTotal(DateOnly Day, string Goods, TransactionDirection Direction, decimal LegacyL, decimal TmsL15, decimal Difference, int Open);
public record Comparison(DateOnly From, DateOnly To, decimal TolerancePercent, int LegacyRows, int Matched, int Explained, int Open, List<CompareTotal> Totals, List<CompareRow> Rows);
public record CutoverItem(string Key, string Title, string Why, bool Automatic, bool? Holds, string? Evidence, bool Confirmed, string? By, DateTime? AtUtc, string? Note, int Id, int Version, bool Own);
public record CutoverView(List<CutoverItem> Items, bool Ready);
public record ConfirmInput(string Key, bool Confirmed, string? Note, int Version);
public record ConditionInput(string Title);

/// <summary>Uporedni rad: promet starog sistema (uvezen iz tabele) i TMS-a, po danu, robi i nalogu, i spisak uslova za prelazak.</summary>
public class CutoverService
{
    public const decimal DefaultTolerance = 0.1m; public const int CleanDays = 7;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly TerminalService _terminal; private readonly Directory _dir; private readonly SetupService _setup; private readonly IPortModes _modes; private readonly Audit _audit;
    public CutoverService(ITmsStore store, Journal journal, TerminalService terminal, Directory dir, SetupService setup, IPortModes modes, Audit audit) { _store = store; _journal = journal; _terminal = terminal; _dir = dir; _setup = setup; _modes = modes; _audit = audit; }

    private DateOnly Local(DateTime utc) => DateOnly.FromDateTime(_terminal.ToLocal(utc));
    public static string Text(CompareCause cause) => cause switch
    {
        CompareCause.None => "Slaže se.", CompareCause.OtherDay => "Ista količina, a drugi dan: sistemi drugačije seku dan ili je knjiženo kasnije.", CompareCause.GrossInsteadOfNet => "Stari sistem vodi količinu na temperaturi robe, a TMS na 15 °C.",
        CompareCause.InvalidMeasurement => "U TMS-u je merenje označeno kao neispravno.", CompareCause.EnteredByHand => "U TMS-u je količina uneta rukom.", CompareCause.Reversed => "U TMS-u je utovar poništen.", CompareCause.NotLoaded => "Nalog postoji u TMS-u, ali po njemu nije točeno.",
        CompareCause.OnlyLegacy => "Nema ga u TMS-u.", CompareCause.OnlyTms => "Nema ga u starom sistemu.", _ => "Uzrok se ne vidi iz podataka."
    };

    public Comparison Compare(DateOnly from, DateOnly to, decimal tolerance = DefaultTolerance)
    {
        if (to < from) throw new TmsException("Kraj perioda je pre početka."); if (to.DayNumber - from.DayNumber > 92) throw new TmsException("Period poređenja može imati najviše 92 dana."); if (tolerance is < 0 or > 5) throw new TmsException("Dozvoljena razlika je od 0 do 5 %.");
        // Dan pre i posle se čita sa obe strane, da se nalog knjižen preko ponoći nađe umesto da bude „samo na jednoj strani“.
        DateOnly wideFrom = from.AddDays(-1), wideTo = to.AddDays(1); DateTime fromUtc = _terminal.ToUtc(wideFrom.ToDateTime(TimeOnly.MinValue)), toUtc = _terminal.ToUtc(wideTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var all = _store.Set<Transaction>().Where(t => t.EndedUtc >= fromUtc && t.EndedUtc < toUtc).ToList(); var ids = all.Select(t => t.ShipmentId).Distinct().ToList(); var shipments = _store.Set<Shipment>().Where(s => ids.Contains(s.Id)).ToList().ToDictionary(s => s.Id); var orders = new Dictionary<int, string?>();
        string? Order(int? id) { if (id is not { } x) return null; if (!orders.TryGetValue(x, out var n)) orders[x] = n = _store.Find<Order>(x)?.ExternalId; return n; }
        HashSet<string> Numbers(Shipment s) => new[] { s.Number, s.ExternalId }.Concat(s.Segments.Select(x => Order(x.OrderId))).Select(NameMatcher.Compact).Where(n => n.Length > 0).ToHashSet();
        var groups = all.Where(t => shipments.ContainsKey(t.ShipmentId)).GroupBy(t => (t.ShipmentId, t.Direction, t.ProductId, MaterialId: t.ProductId is null ? t.MaterialId : null)).Select(g =>
        {
            var real = g.Where(t => !t.Reversed).ToList();
            return (g.Key, Numbers: Numbers(shipments[g.Key.ShipmentId]), Real: real, Day: real.Count == 0 ? (DateOnly?)null : Local(real.Max(t => t.EndedUtc)), Used: new bool[1]);
        }).ToList();
        var legacy = _store.Set<LegacyMovement>().Where(m => m.Day >= wideFrom && m.Day <= wideTo).ToList().GroupBy(m => (Number: NameMatcher.Compact(m.Number), m.Direction, m.ProductId, m.MaterialId)).ToList(); var rows = new List<CompareRow>();
        string Goods(int? product, int? material) => product is not null ? _dir.Name<Product>(product) : _dir.Name<Material>(material);
        void Add(DateOnly day, string number, (int? Product, int? Material) goods, TransactionDirection direction, decimal left, decimal right, CompareInput input, int? shipment)
        {
            if (day < from || day > to) return; var (state, cause) = ParallelRun.Explain(input, tolerance); rows.Add(new(day, number, Goods(goods.Product, goods.Material), direction, left, right, right - left, state, cause, Text(cause), shipment));
        }
        foreach (var l in legacy)
        {
            var day = l.Max(m => m.Day); var left = l.Sum(m => m.QuantityL); var mine = groups.Where(g => g.Key.Direction == l.Key.Direction && g.Key.ProductId == l.Key.ProductId && g.Key.MaterialId == l.Key.MaterialId && g.Numbers.Contains(l.Key.Number)).ToList(); foreach (var g in mine) g.Used[0] = true;
            var real = mine.SelectMany(g => g.Real).ToList(); var key = l.Key.Number; var known = mine.Count > 0 ? shipments[mine[0].Key.ShipmentId] : Known(key);
            Add(day, l.First().Number, (l.Key.ProductId, l.Key.MaterialId), l.Key.Direction, left, real.Sum(t => t.NetVolumeL15),
                new(day, left, real.Count == 0 ? null : mine.Max(g => g.Day), real.Sum(t => t.NetVolumeL15), real.Sum(t => t.GrossVolumeL), real.Any(t => !t.MeasurementValid), real.Any(t => t.Manual), mine.Count > 0 && real.Count == 0, known is not null), known?.Id);
        }
        foreach (var g in groups.Where(g => !g.Used[0] && g.Real.Count > 0))
        {
            var net = g.Real.Sum(t => t.NetVolumeL15); var s = shipments[g.Key.ShipmentId];
            Add(g.Day!.Value, s.ExternalId ?? s.Number, (g.Key.ProductId, g.Key.MaterialId), g.Key.Direction, 0, net, new(null, 0, g.Day, net, g.Real.Sum(t => t.GrossVolumeL), g.Real.Any(t => !t.MeasurementValid), g.Real.Any(t => t.Manual), false, true), s.Id);
        }
        Shipment? Known(string number) => number.Length == 0 ? null : (_open ??= _store.Set<Shipment>().ToList()).FirstOrDefault(s => Numbers(s).Contains(number));
        var totals = rows.GroupBy(r => (r.Day, r.Goods, r.Direction)).OrderByDescending(g => g.Key.Day).ThenBy(g => g.Key.Goods).Select(g => new CompareTotal(g.Key.Day, g.Key.Goods, g.Key.Direction, g.Sum(r => r.LegacyL), g.Sum(r => r.TmsL15), g.Sum(r => r.Difference), g.Count(r => r.State == CompareState.Open))).ToList();
        return new(from, to, tolerance, legacy.Sum(l => l.Count(m => m.Day >= from && m.Day <= to)), rows.Count(r => r.State == CompareState.Match), rows.Count(r => r.State == CompareState.Explained), rows.Count(r => r.State == CompareState.Open), totals, rows.OrderByDescending(r => r.State).ThenByDescending(r => r.Day).ThenBy(r => r.Number).ToList());
    }
    private List<Shipment>? _open;

    public int ClearDay(DateOnly day)
    {
        var n = _store.RemoveWhere<LegacyMovement>(m => m.Day == day); if (n == 0) throw TmsException.NotFound("Uvezen promet za taj dan");
        _journal.Write(LogCategory.Operator, $"Uporedni rad: obrisan uvezen promet starog sistema za {day:dd.MM.yyyy.}, redova {n}."); return n;
    }

    // ---------- Uslovi za prelazak ----------
    private static readonly (string Key, string Title, string Why, bool Automatic)[] Conditions =
    {
        ("setup", "Postavljanje terminala je završeno", "Ono što nedostaje u podacima zaustavlja utovar tek kada je kamion već na ostrvu.", true), ("live", "Oprema i merenje rade bez simulacije", "U simulaciji brojevi izgledaju ispravno, a ne dolaze sa opreme.", true),
        ("compare", "Poslednjih sedam uporednih dana nema neobjašnjenih razlika", "Dok se dva sistema ne slažu, ne zna se koji je u pravu.", true), ("training", "Svaki operater je položio vežbu redovnog utovara", "Prvi dan bez starog sistema nije dan za učenje.", true),
        ("stock", "Stanje u rezervoarima je izmereno i upisano kao početno", "Zalihe u TMS-u kreću od ovog broja.", false), ("backup", "Rezervna kopija baze je napravljena i vraćanje je isprobano", "Kopija koja nije vraćena ni jednom nije proverena.", false),
        ("fallback", "Zna se kako se radi ako TMS stane", "Papirni listići i spisak za rad bez sistema moraju da budu pri ruci.", false), ("old", "Stari sistem ostaje dostupan za čitanje", "Reklamacije se odnose na promet pre prelaska.", false), ("people", "Dan prelaska i ko odlučuje su javljeni svima", "Vozači, kupci i prevoznici moraju da znaju šta se menja.", false)
    };
    private (bool Holds, string Evidence) Check(string key)
    {
        switch (key)
        {
            case "setup": var o = _setup.Overview(); var before = o.Steps.Where(s => s.Key is not ("connections" or "trial")).ToList(); var open = before.Count(s => s.State != SetupState.Done); return (open == 0, open == 0 ? "Svi koraci postavljanja su urađeni." : $"Koraka koji nisu završeni: {open}.");
            case "live": var simulated = SetupService.Ports.Where(p => p.Needed && !_modes.Live(p.Port)).ToList(); var unverified = _store.Set<Equipment>().Count(e => e.Active && e.VerifiedUtc == null); return (simulated.Count == 0 && unverified == 0, simulated.Count > 0 ? $"U simulaciji: {string.Join(", ", simulated.Select(p => p.Title))}." : unverified > 0 ? $"Nepotvrđenih uređaja: {unverified}." : "Računari protoka i merenje su povezani, a uređaji potvrđeni.");
            case "compare":
                var last = _store.Set<LegacyMovement>().OrderByDescending(m => m.Day).Select(m => (DateOnly?)m.Day).FirstOrDefault(); if (last is not { } to) return (false, "Promet starog sistema još nije uvezen.");
                var c = Compare(to.AddDays(1 - CleanDays), to); var days = _store.Set<LegacyMovement>().Where(m => m.Day > to.AddDays(-CleanDays)).Select(m => m.Day).Distinct().Count();
                return (days >= CleanDays && c.Open == 0, days < CleanDays ? $"Uvezeno je dana: {days} od {CleanDays}." : $"Neobjašnjenih razlika: {c.Open}.");
            default:
                var roles = _store.Set<Role>().ToList().Where(r => r.Permissions.Contains(Permissions.LoadingOperate)).Select(r => r.Id).ToHashSet(); var passed = _store.Set<TrainingRun>().Where(r => r.Exercise == Exercises.Regular && r.Status == TrainingStatus.Passed).Select(r => r.UserId).Distinct().ToList().ToHashSet();
                var operators = _store.Set<User>().ToList().Where(u => u.Active && u.CompanyId is null && u.Username != "admin" && roles.Contains(u.RoleId)).ToList(); var without = operators.Count(u => !passed.Contains(u.Id)); return (operators.Count > 0 && without == 0, operators.Count == 0 ? "Nema nijednog operatera." : $"Operatera bez položene vežbe: {without} od {operators.Count}.");
        }
    }
    public CutoverView View()
    {
        var saved = _store.Set<CutoverConfirmation>().OrderBy(c => c.Id).ToList();
        var items = Conditions.Select(c =>
        {
            var x = saved.FirstOrDefault(s => s.Key == c.Key); (bool Holds, string Evidence)? check = c.Automatic ? Check(c.Key) : null;
            return new CutoverItem(c.Key, c.Title, c.Why, c.Automatic, check?.Holds, check?.Evidence, x?.Confirmed == true, x?.By, x?.AtUtc, x?.Note, x?.Id ?? 0, x?.Version ?? 0, false);
        }).Concat(saved.Where(s => s.Title is not null).Select(x => new CutoverItem(x.Key, x.Title!, "", false, null, null, x.Confirmed, x.By, x.AtUtc, x.Note, x.Id, x.Version, true))).ToList();
        return new(items, items.All(i => i.Confirmed && i.Holds != false));
    }
    /// <summary>Uslov potvrđuje čovek. Ono što TMS može sam da proveri ne može da se potvrdi dok podaci govore suprotno.</summary>
    public CutoverConfirmation Confirm(ConfirmInput input)
    {
        var item = View().Items.FirstOrDefault(i => i.Key == input.Key) ?? throw TmsException.NotFound("Uslov");
        if (input.Confirmed && item.Holds == false) throw new TmsException("Uslov ne može da se potvrdi dok podaci pokazuju da nije ispunjen.", 409, new[] { item.Evidence! });
        var x = _store.Find<CutoverConfirmation>(item.Id); if (x is null) { x = new CutoverConfirmation { Key = input.Key }; } else if (input.Version != x.Version) throw Concurrency.Stale(x);
        var before = Audit.Copy(x); x.Confirmed = input.Confirmed; x.By = _journal.Operator; x.AtUtc = _journal.Now; x.Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (x.Id == 0) { _store.Add(x); _audit.Created(x); } else _audit.Updated(before, x);
        if (x.Confirmed) _journal.Write(LogCategory.Operator, $"Prelazak: potvrđen uslov „{item.Title}“."); else _journal.Write(LogCategory.Operator, $"Prelazak: povučena potvrda uslova „{item.Title}“.");
        return x;
    }
    public CutoverConfirmation AddCondition(ConditionInput input)
    {
        Guard.Required(input.Title, "Uslov"); var title = input.Title.Trim(); if (title.Length > 200) throw new TmsException("Uslov može imati najviše 200 znakova.");
        var x = _store.Add(new CutoverConfirmation { Key = "own:" + Guid.NewGuid().ToString("N")[..8], Title = title }); _audit.Created(x); return x;
    }
    public void Remove(int id, int version) { var x = _store.Get<CutoverConfirmation>(id); if (x.Title is null) throw TmsException.Conflict("Ugrađen uslov ne može da se obriše."); Concurrency.Check(x, version); _audit.Deleted(x); _store.Remove(x); }

    /// <summary>Uslovi koji su potvrđeni, a podaci ih više ne podržavaju.</summary>
    public List<CutoverItem> Broken() => _store.Set<CutoverConfirmation>().Any(c => c.Confirmed) ? View().Items.Where(i => i.Confirmed && i.Holds == false).ToList() : new();
}
