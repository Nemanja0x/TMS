using System.Globalization;
using Tms.Domain;

namespace Tms.Application;

public enum AttentionLevel { Now, Today, Soon }
/// <param name="Text">Šta se dešava.</param>
/// <param name="Advice">Šta čovek može da uradi.</param>
/// <param name="Route">Ekran na kome se to radi.</param>
public record AttentionItem(AttentionLevel Level, string Code, string Text, string Advice, string Route);

/// <summary>
/// Šta na terminalu sada traži čoveka, iz svih delova sistema na jednom mestu i po hitnosti. Računa se po pravilima iz podataka,
/// pa radi i bez AI modela; model dobija ovaj spisak kao činjenice, a ne pravi ga sam.
/// </summary>
public class AttentionService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly StockService _stock; private readonly QualityService _quality;
    private readonly MeterService _meters; private readonly CredentialService _credentials; private readonly ExciseService _excise; private readonly QueueService _queue; private readonly BalanceService _balance; private readonly EquipmentService _equipment; private readonly IEnumerable<IFeature> _features;
    public AttentionService(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, StockService stock, QualityService quality, MeterService meters, CredentialService credentials, ExciseService excise, QueueService queue, BalanceService balance, EquipmentService equipment, IEnumerable<IFeature> features)
    { _store = store; _journal = journal; _dir = dir; _terminal = terminal; _stock = stock; _quality = quality; _meters = meters; _credentials = credentials; _excise = excise; _queue = queue; _balance = balance; _equipment = equipment; _features = features; }

    public const int LongWaitMinutes = 60, LongAtBayMinutes = 120, RequestHours = 4;
    private static string N(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);

    public List<AttentionItem> List()
    {
        var items = new List<AttentionItem>(); var now = _journal.Now;
        void Add(AttentionLevel level, string code, string text, string advice, string route) => items.Add(new(level, code, text, advice, route));

        // ----- Red čekanja -----
        var open = _queue.Open(); var waiting = open.Where(e => e.Status == QueueStatus.Waiting).ToList(); var settings = _store.Set<QueueSettings>().OrderBy(s => s.Id).FirstOrDefault();
        if (waiting.Count > 0 && settings?.Running == false) Add(AttentionLevel.Now, "queue-stopped", $"Automatsko pozivanje je zaustavljeno, a čeka vozila: {waiting.Count}.", "Uključite automatiku ili pozovite vozila ručno.", "/red");
        foreach (var e in waiting)
        {
            var minutes = (int)(now - e.EnteredUtc).TotalMinutes; var vehicle = _store.Find<Shipment>(e.ShipmentId) is { } s ? _dir.Registration(s) : "-";
            if (e.WaitingReason is { } r && !r.StartsWith("Čeka", StringComparison.Ordinal)) Add(AttentionLevel.Now, "queue-blocked", $"Vozilo {vehicle} ne može biti pozvano. {r}", "Proverite ruke i proizvode na ostrvima.", "/red");
            else if (minutes >= LongWaitMinutes) Add(AttentionLevel.Now, "queue-long", $"Vozilo {vehicle} čeka {minutes} min.", "Pogledajte predlog redosleda poziva.", "/red");
        }
        foreach (var e in open.Where(e => e.CalledUtc is not null))
        {
            var minutes = (int)(now - e.CalledUtc!.Value).TotalMinutes; var s = _store.Find<Shipment>(e.ShipmentId); var vehicle = s is null ? "-" : _dir.Registration(s);
            if (e.Status == QueueStatus.Called && minutes >= Math.Max(15, settings?.CallTimeoutMinutes ?? 0)) Add(AttentionLevel.Now, "queue-called", $"Vozilo {vehicle} je pozvano pre {minutes} min i nije ušlo.", "Pozovite vozača ili uklonite vozilo iz reda.", "/red");
            else if (e.Status is QueueStatus.AtBay or QueueStatus.Loading && minutes >= LongAtBayMinutes) Add(AttentionLevel.Now, "bay-long", $"Vozilo {vehicle} je na ostrvu već {minutes} min.", "Proverite na licu mesta zašto utovar traje.", $"/nalozi/{e.ShipmentId}");
        }

        // ----- Nalozi i termini: problem se vidi pre nego što vozilo stigne -----
        foreach (var s in _store.Set<Shipment>().Where(s => s.Status == ShipmentStatus.Error).OrderByDescending(s => s.Id).Take(20).ToList())
            Add(AttentionLevel.Now, "shipment-error", $"Nalog {s.Number} je u grešci{(string.IsNullOrWhiteSpace(s.ErrorText) ? "." : ": " + s.ErrorText)}", "Otvorite nalog i ispravite ga.", $"/nalozi/{s.Id}");
        var horizon = now.AddHours(24);
        foreach (var a in _store.Set<Appointment>().Where(a => a.Status == AppointmentStatus.Booked && a.EndUtc >= now && a.StartUtc < horizon && a.ShipmentId != null).OrderBy(a => a.StartUtc).Take(100).ToList())
        {
            if (_store.Find<Shipment>(a.ShipmentId) is not { Type: ShipmentType.TruckLoading } s || s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded)) continue;
            if (_credentials.Problems(s).FirstOrDefault() is { } problem) Add(AttentionLevel.Today, "appointment-problem", $"Vozilo {_dir.Registration(s)} ima termin {_terminal.ToLocal(a.StartUtc):dd.MM. HH:mm}, a neće moći u red. {problem}", "Javite prevozniku pre polaska.", $"/nalozi/{s.Id}");
        }
        var oldRequest = now.AddHours(-RequestHours); var requests = _store.Set<LoadRequest>().Where(r => r.Status == LoadRequestStatus.Submitted).OrderBy(r => r.Id).ToList();
        if (requests.Count > 0) Add(requests.Any(r => r.CreatedUtc <= oldRequest) ? AttentionLevel.Today : AttentionLevel.Soon, "requests", $"Zahtevi kupaca koji čekaju odgovor: {requests.Count}.", "Prihvatite ih ili odbijte sa razlogom.", "/zahtevi");

        // ----- Zalihe i kvalitet -----
        var tanks = _store.Set<Tank>().OrderBy(t => t.Id).ToList(); var booked = tanks.ToDictionary(t => t.Id, t => _stock.Booked(t.Id));
        foreach (var (material, needed) in Needed())
        {
            var have = tanks.Where(t => t.MaterialId == material && t.InService).Sum(t => booked[t.Id]);
            if (needed > have) Add(have <= 0 ? AttentionLevel.Now : AttentionLevel.Today, "stock-short", $"Robe {_dir.Name<Material>(material)} nema dovoljno za otvorene naloge: treba {N(needed)}, na stanju je {N(have)} L15.", "Proverite najavljene prijeme ili pomerite naloge.", "/zalihe");
        }
        foreach (var t in tanks.Where(t => t.InService && t.CapacityL > 0 && booked[t.Id] > t.CapacityL * 0.95m)) Add(AttentionLevel.Today, "tank-full", $"Rezervoar {t.Name} je pun {booked[t.Id] / t.CapacityL * 100m:0} %.", "Ne planirajte prijem u njega bez provere slobodnog prostora.", "/zalihe");
        foreach (var t in tanks.Where(t => t.InService)) if (_quality.TankState(t) is { CanLoad: false } q) Add(AttentionLevel.Now, "quality", q.Reason ?? $"Iz rezervoara {t.Name} se ne može točiti.", "Unesite rezultate ispitivanja i donesite odluku.", "/kvalitet");
        // Isti rezervoar danima ima istu razliku: jedna stavka sa poslednjim danom, a ne po jedna za svaki dan.
        foreach (var g in _balance.Open(200).GroupBy(b => b.TankId).OrderBy(g => g.Key))
        {
            var b = g.MaxBy(x => x.Day)!; var text = $"Rezervoar {_dir.Name<Tank>(b.TankId)}, {b.Day:dd.MM.yyyy.}: razlika {N(b.Difference ?? 0)} L je veća od dozvoljene ({N(b.Allowed)} L).";
            Add(AttentionLevel.Today, "balance", g.Count() == 1 ? text : $"{text} Nepregledanih dana: {g.Count()}.", "Pogledajte predlog uzroka i zaključite pregled.", "/bilans?strana=otvoreno");
        }

        // ----- Rokovi -----
        foreach (var m in _meters.Overview().Where(m => m.Meter.Active && m.State is MeterState.DueSoon or MeterState.Expired))
            Add(m.State == MeterState.Expired ? AttentionLevel.Today : AttentionLevel.Soon, "meter", m.State == MeterState.Expired ? $"Merilu {m.Meter.Name} je prošao rok za baždarenje." : $"Merilu {m.Meter.Name} se bliži rok za baždarenje.", "Zakažite baždarenje.", "/merila");
        var expiring = _credentials.Overview().Where(v => v.State is CredentialState.DueSoon or CredentialState.Expired).ToList();
        foreach (var v in expiring.Take(5)) Add(AttentionLevel.Soon, "credential", CredentialService.Describe(v), "Zatražite novi dokument od prevoznika.", "/dozvole");
        if (expiring.Count > 5) Add(AttentionLevel.Soon, "credential-more", $"Još dozvola kojima ističe rok: {expiring.Count - 5}.", "Zatražite nove dokumente od prevoznika.", "/dozvole");
        foreach (var d in _excise.Overdue(DateOnly.FromDateTime(_terminal.ToLocal(now)).AddDays(1)).Take(5)) Add(AttentionLevel.Today, "excise", $"Akcizni dokument {d.Number}: bliži se rok za izveštaj o prijemu", "Unesite izveštaj o prijemu.", "/akciza");

        // ----- Veze sa drugim sistemima -----
        foreach (var d in _equipment.Overview().Where(d => d.Equipment.Active && d.Live))
        {
            if (d.Equipment.VerifiedUtc is null) Add(AttentionLevel.Today, "device-unverified", $"Uređaj {d.Equipment.Name} nije potvrđen i ne koristi se.", "Uporedite očitavanje sa pokazivačem na uređaju.", "/uredjaji");
            if (d.State is { Online: false, Error: { } error, SinceUtc: { } since } && since < now.AddMinutes(-1)) Add(AttentionLevel.Now, "device-offline", $"Uređaj {d.Equipment.Name} se ne javlja. {error}", "Proverite napajanje i mrežu uređaja; do tada radite po papiru.", "/uredjaji");
        }
        var erp = _store.Set<ErpPosting>().Count(p => p.Status == ErpPostingStatus.Failed); if (erp > 0) Add(AttentionLevel.Today, "erp", $"Poruke koje ERP nije primio: {erp}.", "Proverite grešku i pošaljite ih ponovo.", "/dnevnik");
        var mail = _store.Set<OutboundMessage>().Count(m => m.Status == OutboundStatus.GivenUp); if (mail > 0) Add(AttentionLevel.Today, "outbound", $"Obaveštenja koja nisu poslata: {mail}.", "Proverite adresu i pošaljite ih ponovo.", "/obavestenja");
        var proposals = _store.Set<AiProposal>().Count(p => p.Status == AiProposalStatus.Open); if (proposals > 0) Add(AttentionLevel.Soon, "proposals", $"Predlozi pomoćnika koji čekaju odluku: {proposals}.", "Prihvatite ih ili odbijte.", "/pomocnik");
        foreach (var feature in _features) items.AddRange(feature.Attention());
        return items.OrderBy(i => i.Level).ToList();
    }

    /// <summary>Koliko čega treba za otvorene naloge, po materijalu, bez onoga što je već utočeno.</summary>
    private Dictionary<int, decimal> Needed()
    {
        var needed = new Dictionary<int, decimal>();
        foreach (var x in _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.RailLoading) && (s.Status == ShipmentStatus.Created || s.Status == ShipmentStatus.InProgress || s.Status == ShipmentStatus.PartiallyLoaded)).ToList().SelectMany(s => s.Originals()))
        {
            var left = x.OrderedQuantity - x.LoadedQuantity; if (left <= 0 || x.Status == SegmentStatus.Done || _store.Find<Product>(x.ProductId) is not { } p) continue;
            foreach (var c in p.Components.Where(c => !c.IsAdditive)) needed[c.MaterialId] = needed.GetValueOrDefault(c.MaterialId) + left * c.Percent / 100m;
        }
        return needed;
    }
}
