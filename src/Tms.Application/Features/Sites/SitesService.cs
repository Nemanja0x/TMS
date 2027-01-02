using System.Globalization;
using System.Text.Json;
using Tms.Domain;

namespace Tms.Application;

/// <param name="Online">Terminal se javio u zadatom roku. Terminal iz primera se ne javlja i ne računa se kao nedostupan.</param>
/// <param name="Report">Dodatni zbirni podaci; prazno kod starijeg terminala.</param>
/// <param name="Shipped7">Otpremljeno u poslednjih sedam dana, po porukama terminala.</param>
public record SiteRow(CenterSite Site, bool Online, int? MinutesAgo, SiteReport? Report, decimal Shipped7, decimal Received7, int WaitingOrders, int RefusedOrders);
public record SitesView(List<SiteRow> Sites, SiteRules Rules, int Suggestions);
public record SitesComparison(List<SiteFinding> Findings, List<string> Missing, int Days, string Note);
/// <param name="Cancels">Ovo nije nalog, nego poništavanje ranijeg naloga sa istim brojem.</param>
public record SiteOrder(int Id, string Site, string SiteName, string ShipmentNumber, CenterOrderStatus Status, string? Result, DateTime CreatedUtc, DateTime? AnsweredUtc, bool Cancels, bool Latest, bool Done, ErpLoadingOrder Order);
public record SiteOption(string Code, string Name, int InQueue, decimal? WaitMinutes);
public record RerouteSuggestion(int OrderId, string ShipmentNumber, string From, string FromName, CenterOrderStatus Status, List<string> Reasons, List<SiteOption> Options, bool NeedsCancel);
public record SiteOrderCheck(List<string> Problems, List<SiteOption> Options);
public record RerouteInput(string ToSite);
public record SiteOrders(List<SiteOrder> Orders, List<RerouteSuggestion> Suggestions, List<SiteReroute> Reroutes);

/// <summary>Strana centra: pregled i poređenje terminala, unos naloga i preusmeravanje kada na terminalu nema robe ili mesta.</summary>
public class SitesService
{
    public const int OrderDays = 30, FreshHours = 48; private const int ReportDelayMinutes = SiteReporter.Minutes + 5;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly CenterService _center;
    public SitesService(ITmsStore store, Journal journal, CenterService center) { _store = store; _journal = journal; _center = center; }

    public SiteRules Rules() => _store.Set<SiteRules>().OrderBy(r => r.Id).FirstOrDefault() ?? new();
    public SiteRules SaveRules(SiteRules r)
    {
        if (r.LateMinutes < 1 || r.MaxQueue < 1) throw new TmsException("Granice moraju biti veće od nule.");
        var old = _store.Set<SiteRules>().OrderBy(x => x.Id).FirstOrDefault(); if (old is null) { r.Id = 0; _store.Add(r); } else { Concurrency.Check(old, r.Version); r.Id = old.Id; _store.Update(r); }
        _journal.Write(LogCategory.Operator, $"Izmenjena pravila za centar: javljanje {r.LateMinutes} min, red {r.MaxQueue} vozila."); return Rules();
    }

    // ---------- Pregled ----------
    private List<CenterSite> Sites() => _store.Set<CenterSite>().OrderBy(s => s.Code).ToList();
    private Dictionary<string, SiteReport> Reports() => _store.Set<SiteReport>().ToList().ToDictionary(r => r.Site, StringComparer.Ordinal);
    private bool Online(CenterSite s, SiteReport? report, SiteRules rules) => report?.Demo == true || s.LastSeenUtc >= _journal.Now.AddMinutes(-rules.LateMinutes);
    public SitesView View()
    {
        var rules = Rules(); var reports = Reports(); var since = _journal.Now.AddDays(-7); var loads = _store.Set<CenterLoad>().Where(l => l.CompletedUtc >= since).ToList().ToLookup(l => l.Site); var orders = Latest();
        return new(Sites().Select(s =>
        {
            var r = reports.GetValueOrDefault(s.Code); var mine = orders.Where(o => o.Site == s.Code).ToList();
            return new SiteRow(s, Online(s, r, rules), s.LastSeenUtc is { } seen ? (int)Math.Max(0, (_journal.Now - seen).TotalMinutes) : null, r, loads[s.Code].Where(l => l.Direction == TransactionDirection.Dispatch).Sum(l => l.QuantityL15), loads[s.Code].Where(l => l.Direction == TransactionDirection.Receipt).Sum(l => l.QuantityL15),
                mine.Count(o => o.Status == CenterOrderStatus.Waiting), mine.Count(o => o.Status == CenterOrderStatus.Refused));
        }).ToList(), rules, Suggestions().Count);
    }
    public SitesComparison Compare()
    {
        var fresh = _journal.Now.AddHours(-FreshHours); var reports = Reports(); var missing = new List<string>(); var usable = new List<(string, SiteReport)>();
        foreach (var s in Sites())
            if (reports.GetValueOrDefault(s.Code) is not { } r) missing.Add($"Terminal {s.Name} ne šalje podatke za poređenje (starija verzija).");
            else if (!r.Demo && r.AtUtc < fresh) missing.Add($"Terminal {s.Name}: podaci su stariji od dva dana, pa nije u poređenju."); else usable.Add((s.Name, r));
        if (usable.Count < 2) missing.Add("Za poređenje su potrebna bar dva terminala sa podacima.");
        var (findings, gaps) = SiteComparison.Compare(usable); missing.AddRange(gaps); return new(findings, missing, SiteReporter.Days, "Po pravilima iz podataka, bez AI modela.");
    }

    // ---------- Nalozi ----------
    private static ErpLoadingOrder Read(string payload) => JsonSerializer.Deserialize<ErpLoadingOrder>(payload, CenterOutbox.Json)!;
    private List<CenterOrder> Recent() { var since = _journal.Now.AddDays(-OrderDays); return _store.Set<CenterOrder>().Where(o => o.CreatedUtc >= since).OrderByDescending(o => o.Id).Take(500).ToList(); }
    /// <summary>Poslednja poruka za svaki broj naloga; ranije su njome zamenjene.</summary>
    private List<CenterOrder> Latest() => Recent().GroupBy(o => o.ShipmentNumber, StringComparer.Ordinal).Select(g => g.First()).ToList();
    private HashSet<(string, string)> Finished(IEnumerable<CenterOrder> orders) { var numbers = orders.Select(o => o.ShipmentNumber).Distinct().ToList(); return _store.Set<CenterLoad>().Where(l => l.ExternalId != null && numbers.Contains(l.ExternalId)).Select(l => new { l.Site, l.ExternalId }).ToList().Select(l => (l.Site, l.ExternalId!)).ToHashSet(); }
    public SiteOrders Orders()
    {
        var recent = Recent(); var latest = recent.GroupBy(o => o.ShipmentNumber, StringComparer.Ordinal).Select(g => g.First().Id).ToHashSet(); var done = Finished(recent); var names = Sites().ToDictionary(s => s.Code, s => s.Name);
        return new(recent.Take(200).Select(o => { var order = Read(o.Payload); return new SiteOrder(o.Id, o.Site, names.GetValueOrDefault(o.Site, o.Site), o.ShipmentNumber, o.Status, o.Result, o.CreatedUtc, o.AnsweredUtc, order.Invalid, latest.Contains(o.Id), done.Contains((o.Site, o.ShipmentNumber)), order); }).ToList(),
            Suggestions(), _store.Set<SiteReroute>().OrderByDescending(r => r.Id).Take(50).ToList());
    }
    private static void Validate(ErpLoadingOrder o)
    {
        var errors = new List<string>(); if (string.IsNullOrWhiteSpace(o.ShipmentNumber)) errors.Add("Unesite broj naloga."); if (string.IsNullOrWhiteSpace(o.CarrierCode)) errors.Add("Unesite oznaku prevoznika."); if (string.IsNullOrWhiteSpace(o.VehicleRegistration)) errors.Add("Unesite registraciju vozila.");
        if (o.Items is not { Count: > 0 }) errors.Add("Unesite bar jednu komoru.");
        foreach (var i in o.Items ?? new()) { if (string.IsNullOrWhiteSpace(i.CustomerCode) || string.IsNullOrWhiteSpace(i.ProductCode) || string.IsNullOrWhiteSpace(i.OrderNumber)) errors.Add($"Komora {i.Compartment}: unesite porudžbinu, kupca i proizvod."); if (i.QuantityL15 <= 0) errors.Add($"Komora {i.Compartment}: količina mora biti veća od nule."); }
        if (o.Items is not null && o.Items.GroupBy(i => i.Compartment).Any(g => g.Count() > 1)) errors.Add("Ista komora je uneta dvaput.");
        if (errors.Count > 0) throw new TmsException("Nalog nije potpun.", 400, errors);
    }
    private CenterSite Site(string code) => _store.Set<CenterSite>().FirstOrDefault(s => s.Code == code) ?? throw TmsException.NotFound("Terminal");
    /// <summary>Da li terminal ima robu i mesto za nalog, i ko bi još mogao da ga primi.</summary>
    public SiteOrderCheck Check(string site, ErpLoadingOrder order)
    {
        Validate(order); Site(site); var needs = Needs(order); var all = Capacities(needs, null); var rules = Rules();
        return new(RerouteRules.Problems(needs, all.First(s => s.Code == site), rules.MaxQueue), RerouteRules.Candidates(needs, site, all, rules.MaxQueue).Select(Option).ToList());
    }
    public SiteOrder Send(string site, ErpLoadingOrder order)
    {
        Validate(order); order = order with { Invalid = false, ShipmentNumber = order.ShipmentNumber.Trim() }; var target = Site(site);
        // Isti nalog na dva terminala bi mogao da bude utovaren dvaput.
        if (Latest().FirstOrDefault(o => o.ShipmentNumber == order.ShipmentNumber) is { } last && last.Site != site && !(Read(last.Payload).Invalid ? Cancelled(last) : last.Status == CenterOrderStatus.Refused)) throw TmsException.Conflict($"Nalog {order.ShipmentNumber} je već poslat na drugi terminal. Preusmerite ga ili ga prvo poništite.");
        if (_store.Set<SiteReroute>().Any(r => r.ShipmentNumber == order.ShipmentNumber && r.Status == RerouteStatus.Cancelling)) throw TmsException.Conflict($"Preusmeravanje naloga {order.ShipmentNumber} je u toku.");
        var o = _center.Send(site, order); _journal.Write(LogCategory.Operator, $"Nalog {o.ShipmentNumber} je poslat na terminal {target.Name}."); return View(o, target.Name);
    }
    private static SiteOrder View(CenterOrder o, string name) { var order = Read(o.Payload); return new(o.Id, o.Site, name, o.ShipmentNumber, o.Status, o.Result, o.CreatedUtc, o.AnsweredUtc, order.Invalid, true, false, order); }
    /// <summary>Traži od terminala da poništi nalog. Terminal to odbija ako je utovar već počeo.</summary>
    public SiteOrder Cancel(int id)
    {
        var o = Current(id); if (o.Status == CenterOrderStatus.Refused) throw TmsException.Conflict("Terminal nije prihvatio ovaj nalog, pa nema šta da se poništi.");
        var c = CancelAt(o); var name = Site(o.Site).Name; _journal.Write(LogCategory.Operator, $"Od terminala {name} je zatraženo da poništi nalog {o.ShipmentNumber}."); return View(c, name);
    }
    private CenterOrder CancelAt(CenterOrder o) => _center.Send(o.Site, Read(o.Payload) with { Invalid = true });
    private CenterOrder Current(int id)
    {
        var o = _store.Get<CenterOrder>(id); if (Read(o.Payload).Invalid || _store.Set<CenterOrder>().Any(x => x.ShipmentNumber == o.ShipmentNumber && x.Id > o.Id)) throw TmsException.Conflict("Ovaj nalog je u međuvremenu zamenjen novijim. Osvežite spisak.");
        if (_store.Set<SiteReroute>().Any(r => r.ShipmentNumber == o.ShipmentNumber && r.Status == RerouteStatus.Cancelling)) throw TmsException.Conflict($"Preusmeravanje naloga {o.ShipmentNumber} je u toku.");
        if (Finished(new[] { o }).Contains((o.Site, o.ShipmentNumber))) throw TmsException.Conflict($"Nalog {o.ShipmentNumber} je već utovaren."); return o;
    }

    // ---------- Preusmeravanje ----------
    private static List<SiteNeed> Needs(ErpLoadingOrder o) => (o.Items ?? new()).GroupBy(i => i.ProductCode ?? "").Select(g => new SiteNeed(g.Key, g.Sum(i => i.QuantityL15))).ToList();
    private static SiteGoods? Goods(SiteReport? r, string product) => r?.Goods.FirstOrDefault(g => string.Equals(g.Code, product, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Name, product, StringComparison.OrdinalIgnoreCase));
    private static SiteOption Option(SiteCapacity s) => new(s.Code, s.Name, s.InQueue, s.WaitMinutes);
    /// <summary>Roba i red na svakom terminalu. Nalozi koje terminal još nije uračunao u svoj izveštaj oduzimaju se ovde, da se ista zaliha ne obeća dvaput.</summary>
    private List<SiteCapacity> Capacities(List<SiteNeed> needs, int? except)
    {
        var reports = Reports(); var rules = Rules(); var orders = Latest().Where(o => o.Id != except).Select(o => (Row: o, Order: Read(o.Payload))).Where(x => !x.Order.Invalid).ToList(); var moving = _store.Set<SiteReroute>().Where(r => r.Status == RerouteStatus.Cancelling).ToList();
        return Sites().Select(s =>
        {
            var r = reports.GetValueOrDefault(s.Code); var known = new Dictionary<string, decimal>(); var reserved = new Dictionary<string, decimal>();
            var counted = r?.AtUtc.AddMinutes(-ReportDelayMinutes) ?? DateTime.MinValue; var pending = orders.Where(x => x.Row.Site == s.Code && (x.Row.Status == CenterOrderStatus.Waiting || x.Row.Status == CenterOrderStatus.Accepted && x.Row.AnsweredUtc > counted)).SelectMany(x => x.Order.Items ?? new()).Concat(moving.Where(m => m.ToSite == s.Code).SelectMany(m => Read(m.Payload).Items ?? new())).ToList();
            foreach (var n in needs) if (Goods(r, n.Product) is { } g) { known[n.Product] = g.AvailableL15; reserved[n.Product] = pending.Where(i => i.ProductCode is { } p && Goods(r, p) == g).Sum(i => i.QuantityL15); }
            return new SiteCapacity(s.Code, s.Name, Online(s, r, rules), s.InQueue, r?.WaitMinutes, known, reserved);
        }).ToList();
    }
    /// <summary>Nalozi koji na svom terminalu ne mogu da prođu, a na nekom drugom mogu. Predlog ne menja ništa dok ga čovek ne prihvati.</summary>
    public List<RerouteSuggestion> Suggestions()
    {
        var result = new List<RerouteSuggestion>(); var latest = Latest(); if (latest.Count == 0) return result; var decided = _store.Set<SiteReroute>().ToList(); var done = Finished(latest); var reports = Reports(); var today = _journal.Now; var rules = Rules();
        foreach (var o in latest)
        {
            var order = Read(o.Payload); if (order.Invalid || order.ValidTo < today || done.Contains((o.Site, o.ShipmentNumber)) || decided.Any(d => d.OrderId == o.Id || d.ShipmentNumber == o.ShipmentNumber && d.Status == RerouteStatus.Cancelling) || !reports.TryGetValue(o.Site, out var report)) continue;
            var needs = Needs(order); var all = Capacities(needs, o.Id); if (all.FirstOrDefault(s => s.Code == o.Site) is not { } here) continue; var counted = o.Status == CenterOrderStatus.Accepted && o.AnsweredUtc <= report.AtUtc.AddMinutes(-ReportDelayMinutes);
            var reasons = RerouteRules.Problems(needs, here, rules.MaxQueue, counted); if (reasons.Count == 0) continue;
            var options = RerouteRules.Candidates(needs, o.Site, all, rules.MaxQueue).Take(3).Select(Option).ToList(); if (options.Count > 0) result.Add(new(o.Id, o.ShipmentNumber, o.Site, here.Name, o.Status, reasons, options, o.Status != CenterOrderStatus.Refused));
        }
        return result;
    }
    public SiteReroute Accept(int orderId, string to)
    {
        var o = Current(orderId); var target = Site(to); if (to == o.Site) throw TmsException.Conflict("Nalog je već na tom terminalu."); var order = Read(o.Payload); var needs = Needs(order); var rules = Rules(); var all = Capacities(needs, o.Id);
        // Stanje se od predloga moglo promeniti, pa se odredište proverava ponovo.
        if (RerouteRules.Problems(needs, all.First(s => s.Code == to), rules.MaxQueue) is { Count: > 0 } problems) throw new TmsException($"Terminal {target.Name} sada ne može da primi nalog.", 409, problems);
        var reasons = RerouteRules.Problems(needs, all.First(s => s.Code == o.Site), rules.MaxQueue); var direct = o.Status == CenterOrderStatus.Refused; var from = Site(o.Site).Name;
        var r = new SiteReroute { OrderId = o.Id, ShipmentNumber = o.ShipmentNumber, FromSite = o.Site, ToSite = to, Payload = o.Payload, Reasons = reasons.Count > 0 ? reasons : new() { "Odluka operatera centra." }, DecidedBy = _journal.Operator, AtUtc = _journal.Now };
        if (direct) { r.Status = RerouteStatus.Sent; r.NewOrderId = _center.Send(to, order).Id; } else { r.Status = RerouteStatus.Cancelling; r.CancelOrderId = CancelAt(o).Id; }
        _store.Add(r); _journal.Write(LogCategory.Operator, $"Nalog {o.ShipmentNumber} se preusmerava sa terminala {from} na terminal {target.Name}."); return r;
    }
    public SiteReroute Dismiss(int orderId)
    {
        var o = Current(orderId); _journal.Write(LogCategory.Operator, $"Predlog za preusmeravanje naloga {o.ShipmentNumber} je odbijen.");
        return _store.Add(new SiteReroute { OrderId = o.Id, ShipmentNumber = o.ShipmentNumber, FromSite = o.Site, Payload = o.Payload, Status = RerouteStatus.Dismissed, DecidedBy = _journal.Operator, AtUtc = _journal.Now });
    }
    private static bool Cancelled(CenterOrder c) => c.Status == CenterOrderStatus.Accepted || c.Status == CenterOrderStatus.Refused && c.Result == TmsException.NotFound($"Nalog {c.ShipmentNumber}").Message;
    /// <summary>Kada prvi terminal potvrdi poništavanje (ili javi da nalog nikada nije primio), nalog se šalje na drugi. Ako ga odbije, sve ostaje kako jeste.</summary>
    public void Progress()
    {
        // Izmišljen terminal nema ko da odgovori, pa centar u primeru odgovara umesto njega i to piše uz nalog.
        var demo = _store.Set<SiteReport>().Where(r => r.Demo).Select(r => r.Site).ToList();
        if (demo.Count > 0) foreach (var o in _store.Set<CenterOrder>().Where(o => demo.Contains(o.Site) && o.Status == CenterOrderStatus.Waiting).ToList()) { o.Status = CenterOrderStatus.Accepted; o.Result = "primer"; o.AnsweredUtc = _journal.Now; }
        foreach (var r in _store.Set<SiteReroute>().Where(r => r.Status == RerouteStatus.Cancelling).ToList())
        {
            var c = _store.Find<CenterOrder>(r.CancelOrderId); if (c?.Status == CenterOrderStatus.Waiting) continue;
            if (c is null) { r.Status = RerouteStatus.Failed; r.Result = "Poništavanje je zamenjeno novijim nalogom sa istim brojem."; }
            else if (!Cancelled(c)) { r.Status = RerouteStatus.Failed; r.Result = c.Result; }
            else { r.NewOrderId = _center.Send(r.ToSite!, Read(r.Payload)).Id; r.Status = RerouteStatus.Sent; r.Result = null; }
            _journal.Write(LogCategory.System, r.Status == RerouteStatus.Sent ? $"Nalog {r.ShipmentNumber} je poništen na prvom terminalu i poslat na drugi." : $"Nalog {r.ShipmentNumber} nije preusmeren; ostao je na prvom terminalu.");
        }
    }

    // ---------- Prijem izveštaja ----------
    public static void Store(ITmsStore store, string site, CenterMore? more, DateTime now)
    {
        if (more is null) return; static string Cut(string? s, int n) => s is null ? "" : s.Length > n ? s[..n] : s;
        var x = store.Set<SiteReport>().FirstOrDefault(r => r.Site == site) ?? store.Add(new SiteReport { Site = site });
        x.AtUtc = now; x.Demo = false; x.Days = more.Days; x.Loads = more.Loads; x.LoadMinutes = more.LoadMinutes; x.PumpMinutes = more.PumpMinutes; x.LoadL15 = more.LoadL15; x.Interrupted = more.Interrupted; x.Waits = more.Waits; x.WaitMinutes = more.WaitMinutes; x.Bays = more.Bays; x.AtBays = more.AtBays;
        x.LossDays = more.LossDays; x.UnmeasuredDays = more.UnmeasuredDays; x.LossL = more.LossL; x.ThroughputL = more.ThroughputL; x.LossCause = more.LossCause; x.LossCauseL = more.LossCauseL; x.ProblemsNow = more.ProblemsNow; x.ProblemsToday = more.ProblemsToday;
        x.Problems = (more.Problems ?? new()).Take(SiteReporter.MaxProblems).Select(p => Cut(p, 300)).ToList(); x.Goods = (more.Goods ?? new()).Take(200).Select(g => new SiteGoods { Code = Cut(g.Code, 100), Name = Cut(g.Name, 200), AvailableL15 = g.AvailableL15 }).ToList();
    }

    // ---------- Pomoćnik i „Traži pažnju“ ----------
    private static string N(decimal? v) => v?.ToString("#,0.#", CultureInfo.InvariantCulture) ?? "-";
    public ToolAnswer Answer()
    {
        var view = View(); var compare = Compare(); var text = string.Join(" ", compare.Findings.Select(f => f.Text)); if (text.Length == 0) text = "Nema značajnih razlika, ili podataka nema dovoljno.";
        return new("Terminali", "/terminali", new() { "Terminal", "Javljanje", "U redu", "Utovara danas", "Utovar min", "Čekanje min", "Razlika L", "Problemi" },
            view.Sites.Select(s => new List<string> { s.Site.Name, s.Report?.Demo == true ? "primer" : s.Online ? "da" : "ne", N(s.Site.InQueue), N(s.Site.LoadsToday), N(s.Report?.LoadMinutes), N(s.Report?.WaitMinutes), N(s.Report?.LossL), N(s.Report?.ProblemsNow) }).ToList()) { Note = view.Sites.Count == 0 ? "Nijedan terminal se ne javlja ovom serveru." : text };
    }
    public IEnumerable<AttentionItem> Attention()
    {
        if (!_store.Set<CenterSite>().Any()) yield break; var rules = Rules(); var reports = Reports();
        foreach (var s in Sites().Where(s => !Online(s, reports.GetValueOrDefault(s.Code), rules))) yield return new(AttentionLevel.Now, "site-silent", $"Terminal {s.Name} se ne javlja centru.", "Proverite vezu i servis na terminalu; on za to vreme radi samostalno.", "/terminali");
        if (Suggestions().Count is > 0 and var n) yield return new(AttentionLevel.Today, "site-reroute", $"Naloga koji ne mogu da prođu na svom terminalu, a mogu na drugom: {n}.", "Pogledajte predlog i odlučite o preusmeravanju.", "/terminali/nalozi");
    }
}
