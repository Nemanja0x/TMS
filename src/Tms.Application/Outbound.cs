using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tms.Application.Localization;
using Tms.Domain;

namespace Tms.Application;

public record OutboundFile(string Name, string Html);
/// <summary>Sve što je potrebno da se poruka pošalje bez pristupa skladištu: slanje ide van kapije, da ne zaustavlja rad.</summary>
public record OutboundJob(int Id, OutboundChannel Channel, string Target, string Subject, string Body, string? Secret, NotificationKind? Kind, int Copies, IReadOnlyList<OutboundFile> Documents, string MessageId);

/// <param name="Lines">Tekst za e-poštu, red po red; prevodi se na jezik primaoca.</param>
/// <param name="Data">Isti sadržaj za program (webhook).</param>
public record NoticeContent(string Subject, IReadOnlyList<string> Lines, object Data, IReadOnlyList<int>? DocumentIds = null);

public class OutboundClock { public DateTime? NextCleanupUtc { get; set; } }

/// <summary>
/// Obaveštenja i štampa. Operacija samo upiše poruku; pozadinska petlja je šalje kada je operacija potvrđena i ponavlja dok ne uspe.
/// Isporuka je „bar jednom", zato svaka poruka nosi stalnu oznaku.
/// </summary>
public class OutboundService
{
    /// <summary>Posle ovoliko pokušaja (oko jednog dana) poruka čeka da je neko ponovo pošalje.</summary>
    public const int MaxAttempts = 150;
    public const int KeepSentDays = 90;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly Audit _audit; private readonly OutboundClock _clock;
    private readonly CenterOutbox _center;
    public OutboundService(ITmsStore store, Journal journal, Directory dir, TerminalService terminal, Audit audit, OutboundClock clock, CenterOutbox center)
    { _center = center; _store = store; _journal = journal; _dir = dir; _terminal = terminal; _audit = audit; _clock = clock; }

    // ----- Podešavanje -----
    public List<NotificationRule> Rules() => _store.Set<NotificationRule>().OrderBy(r => r.Id).ToList();
    public List<PrinterDevice> Printers() => _store.Set<PrinterDevice>().OrderBy(p => p.Id).ToList();

    /// <summary>Čuva pravilo. Ključ se ne može pročitati: prazan <paramref name="secret"/> ostavlja postojeći.</summary>
    public NotificationRule Save(NotificationRule r, string? secret)
    {
        Guard.Required(r.Name, "Naziv"); Guard.Required(r.Target, "Adresa"); r.Target = r.Target.Trim();
        if (r.Kinds.Count == 0) throw new TmsException("Izaberite bar jedan događaj.");
        r.Kinds = r.Kinds.Distinct().ToList();
        if (r.CompanyId is { } company) _store.Get<Company>(company);
        if (!TerminalService.Languages.Contains(r.Language)) throw new TmsException("Taj jezik nije podržan.");
        switch (r.Channel)
        {
            case OutboundChannel.Webhook:
                if (!Uri.TryCreate(r.Target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new TmsException("Adresa webhook-a mora biti puna adresa (https://...).");
                break;
            case OutboundChannel.Email:
                if (Addresses(r.Target).Count == 0 || Addresses(r.Target).Any(a => !System.Net.Mail.MailAddress.TryCreate(a, out _))) throw new TmsException("Adresa e-pošte nije ispravna.");
                break;
            default: throw new TmsException("Štampa se podešava kod štampača.");
        }
        var old = r.Id == 0 ? null : _store.Get<NotificationRule>(r.Id);
        r.Secret = r.Channel != OutboundChannel.Webhook ? null : string.IsNullOrWhiteSpace(secret) ? old?.Secret : secret.Trim();
        if (r.Secret is { Length: < 16 }) throw new TmsException("Ključ za potpis mora imati bar 16 znakova.");
        return Upsert(r, old, r.Name);
    }
    public static List<string> Addresses(string target) => target.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public PrinterDevice Save(PrinterDevice p)
    {
        Guard.Required(p.Name, "Naziv"); Guard.Required(p.Address, "Adresa"); p.Address = p.Address.Trim();
        if (!Uri.TryCreate(p.Address, UriKind.Absolute, out var uri) || uri.Scheme is not ("ipp" or "ipps" or "tcp") || uri.Host.Length == 0) throw new TmsException("Adresa štampača mora biti oblika ipp://štampač/ipp/print ili tcp://štampač:9100.");
        if (p.Copies is < 1 or > 9) throw new TmsException("Broj primeraka mora biti od 1 do 9.");
        p.Types = p.Types.Distinct().ToList();
        return Upsert(p, p.Id == 0 ? null : _store.Get<PrinterDevice>(p.Id), p.Name);
    }
    private T Upsert<T>(T e, T? old, string label) where T : Entity
    {
        if (old is null) { _store.Add(e); _audit.Created(e); _journal.Write(LogCategory.Operator, $"Dodato: {Names.Of<T>()} '{label}'."); return e; }
        Concurrency.Check(old, e.Version);
        var changes = Audit.Diff(old, e); _store.Update(e); var saved = _store.Get<T>(e.Id); _audit.Updated(saved, changes);
        _journal.Write(LogCategory.Operator, $"Izmenjeno: {Names.Of<T>()} '{label}'.");
        return saved;
    }
    public void Delete<T>(int id) where T : Entity
    {
        var e = _store.Get<T>(id); _audit.Deleted(e); _store.Remove(e);
        _journal.Write(LogCategory.Operator, $"Obrisano: {Names.Of<T>()} '{(e as NotificationRule)?.Name ?? (e as PrinterDevice)?.Name}'.");
    }
    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    // ----- Zapis poruke -----
    /// <summary>
    /// Upisuje po jednu poruku za svako pravilo koje prati događaj. <paramref name="content"/> dobija kompaniju iz pravila
    /// i vraća samo ono što ona sme da vidi, ili ništa ako je se događaj ne tiče.
    /// </summary>
    public int Notify(NotificationKind kind, Func<int?, NoticeContent?> content, int? shipmentId = null, string? once = null)
    {
        var made = 0;
        foreach (var rule in _store.Set<NotificationRule>().Where(r => r.Active).OrderBy(r => r.Id).ToList().Where(r => r.Kinds.Contains(kind)))
        {
            if (once is not null && _store.Set<OutboundMessage>().Any(m => m.RuleId == rule.Id && m.Once == once)) continue;
            if (content(rule.CompanyId) is not { } c) continue;
            Write(rule, kind, c, shipmentId, once); made++;
        }
        return made;
    }
    private OutboundMessage Write(NotificationRule rule, NotificationKind? kind, NoticeContent c, int? shipmentId, string? once)
    {
        string L(string s) => MessageCatalog.Translate(s, rule.Language);
        var now = _journal.Now; var terminal = _terminal.Current().Name;
        var body = rule.Channel == OutboundChannel.Webhook
            ? JsonSerializer.Serialize(new { @event = kind?.ToString() ?? "Test", occurredUtc = now, terminal, data = c.Data }, Json)
            : string.Join("\n", c.Lines.Select(L).Append("").Append(terminal));
        return _store.Add(new OutboundMessage
        {
            Channel = rule.Channel, Target = rule.Target, RuleId = rule.Id, Kind = kind, Subject = L(c.Subject), Body = body, ShipmentId = shipmentId, Once = once, CreatedUtc = now, NextAttemptUtc = now,
            DocumentIds = rule.AttachDocuments && rule.Channel == OutboundChannel.Email ? c.DocumentIds?.ToList() ?? new() : new()
        });
    }

    /// <summary>Šalje dokument na štampače koji tu vrstu dobijaju sami. Bez takvog štampača dokument čeka da ga neko odštampa iz naloga.</summary>
    public int Print(Document d)
    {
        var printers = _store.Set<PrinterDevice>().Where(p => p.Active).OrderBy(p => p.Id).ToList().Where(p => p.Types.Count == 0 || p.Types.Contains(d.Type)).ToList();
        foreach (var p in printers) Print(d, p);
        return printers.Count;
    }
    public OutboundMessage Print(int documentId, int printerId)
    {
        var d = _store.Get<Document>(documentId);
        if (d.AttachmentId is not null) throw TmsException.Conflict("Ovaj dokument je priložen fajl; odštampajte ga iz pregledača.");
        return Print(d, _store.Get<PrinterDevice>(printerId));
    }
    private OutboundMessage Print(Document d, PrinterDevice p) => _store.Add(new OutboundMessage
    {
        Channel = OutboundChannel.Print, Target = p.Address, PrinterId = p.Id, Subject = d.Title, DocumentIds = { d.Id }, Copies = p.Copies, ShipmentId = d.ShipmentId, CreatedUtc = _journal.Now, NextAttemptUtc = _journal.Now
    });

    public OutboundMessage Test(int ruleId) => Write(_store.Get<NotificationRule>(ruleId), null, new("Probna poruka", new[] { "Ovo je probna poruka. Obaveštenja će stizati na ovu adresu." }, new { test = true }), null, null);

    // ----- Slanje -----
    public List<OutboundMessage> List(OutboundStatus? status, int take = 200) => _store.Set<OutboundMessage>().Where(m => status == null || m.Status == status).OrderByDescending(m => m.Id).Take(Math.Clamp(take, 1, 1000)).ToList();

    public OutboundMessage Retry(int id)
    {
        var m = _store.Get<OutboundMessage>(id);
        if (m.Status == OutboundStatus.Sent) throw TmsException.Conflict("Poruka je već poslata.");
        // Adresa se uzima iz sadašnjeg podešavanja: najčešći razlog ponavljanja je upravo ispravljena adresa.
        m.Target = _store.Find<NotificationRule>(m.RuleId)?.Target ?? _store.Find<PrinterDevice>(m.PrinterId)?.Address ?? m.Target;
        m.Status = OutboundStatus.Pending; m.Attempts = 0; m.NextAttemptUtc = _journal.Now; m.Error = null;
        return m;
    }
    public OutboundMessage GiveUp(int id)
    {
        var m = _store.Get<OutboundMessage>(id);
        if (m.Status == OutboundStatus.Sent) throw TmsException.Conflict("Poruka je već poslata.");
        m.Status = OutboundStatus.GivenUp;
        _journal.Write(LogCategory.Operator, $"Odustalo se od slanja poruke '{m.Subject}'.", m.ShipmentId);
        return m;
    }

    /// <summary>Uzima poruke kojima je došlo vreme. Sledeći pokušaj se zakazuje odmah, pa se poruka ne gubi ni ako servis stane usred slanja.</summary>
    public List<OutboundJob> TakeDue(int max = 10)
    {
        var now = _journal.Now;
        var due = _store.Set<OutboundMessage>().Where(m => (m.Status == OutboundStatus.Pending || m.Status == OutboundStatus.Failed) && m.NextAttemptUtc <= now).OrderBy(m => m.NextAttemptUtc).ThenBy(m => m.Id).Take(max).ToList();
        return due.Select(m =>
        {
            m.Attempts++; m.NextAttemptUtc = now + ErpOutbox.Backoff(m.Attempts) + TimeSpan.FromSeconds(60);
            var documents = m.DocumentIds.Select(id => _store.Find<Document>(id)).Where(d => d is { AttachmentId: null }).Select(d => new OutboundFile(d!.Title, d.Html)).ToList();
            return new OutboundJob(m.Id, m.Channel, m.Target, m.Subject, m.Body, _store.Find<NotificationRule>(m.RuleId)?.Secret, m.Kind, m.Copies, documents, $"TMS-N{m.Id}");
        }).ToList();
    }
    public void Report(int id, string? error)
    {
        if (_store.Find<OutboundMessage>(id) is not { } m || m.Status is OutboundStatus.Sent or OutboundStatus.GivenUp) return;
        var what = m.Channel == OutboundChannel.Print ? "štampa" : m.Channel == OutboundChannel.Email ? "e-pošta" : "webhook";
        if (error is null)
        {
            m.Status = OutboundStatus.Sent; m.SentUtc = _journal.Now; m.Error = null;
            if (m.Channel == OutboundChannel.Print) foreach (var d in m.DocumentIds.Select(x => _store.Find<Document>(x)).Where(d => d is not null)) d!.Printed = true;
            return;
        }
        m.Error = error.Length > 500 ? error[..500] : error; m.Status = m.Attempts >= MaxAttempts ? OutboundStatus.GivenUp : OutboundStatus.Failed;
        m.NextAttemptUtc = _journal.Now + ErpOutbox.Backoff(m.Attempts);
        // U dnevnik ide prvi neuspeh i odustajanje, a ne svaki pokušaj.
        if (m.Attempts == 1 || m.Status == OutboundStatus.GivenUp) _journal.Write(LogCategory.System, $"Slanje nije uspelo ({what}, '{m.Subject}'): {m.Error}", m.ShipmentId);
    }
    public void Tick()
    {
        var now = _journal.Now;
        if (now < (_clock.NextCleanupUtc ?? now)) return;
        _clock.NextCleanupUtc = now.AddHours(6); var cutoff = now.AddDays(-KeepSentDays);
        _store.RemoveWhere<OutboundMessage>(m => m.Status == OutboundStatus.Sent && m.SentUtc < cutoff && m.Once == null);
    }

    // ----- Sadržaj po događaju -----
    private static string N(decimal v) => v.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Kupac dobija samo svoje stavke i dokumente; prevoznik ceo nalog, bez imena kupaca.</summary>
    public void Shipment(NotificationKind kind, Shipment s)
    {
        if (kind == NotificationKind.ShipmentCompleted) _center.Completed(s);
        var number = s.Number; var registration = _dir.Registration(s);
        Notify(kind, companyId =>
        {
            var segments = s.Originals().ToList();
            if (companyId is { } c && s.CarrierId != c) segments = segments.Where(x => _store.Find<Order>(x.OrderId) is { } o && (o.PartnerId == c || o.ReceiverId == c || o.StockOwnerId == c)).ToList();
            if (companyId is not null && segments.Count == 0) return null;
            var items = segments.Select(x => new
            {
                segment = x.Number, order = _store.Find<Order>(x.OrderId)?.ExternalId, product = _store.Find<Product>(x.ProductId)?.Name ?? _store.Find<Material>(x.MaterialId)?.Name, compartment = x.CompartmentNo, orderedL15 = x.OrderedQuantity, loadedL15 = x.LoadedQuantity
            }).ToList();
            var numbers = segments.Select(x => (int?)x.Number).ToHashSet();
            var documents = _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type != DocumentType.LoadingPlan).OrderBy(d => d.Id).ToList()
                .Where(d => companyId is null || d.SegmentNumber is not null && numbers.Contains(d.SegmentNumber)).Select(d => d.Id).ToList();
            var lines = new List<string> { kind == NotificationKind.ShipmentCompleted ? $"Nalog {number} je završen." : kind == NotificationKind.VehicleCalled ? $"Vozilo {registration} je pozvano na terminal (nalog {number})." : $"Nalog {number} je otkazan.", $"Vozilo: {registration}" };
            if (kind == NotificationKind.ShipmentCompleted) lines.AddRange(items.Select(i => $"- {i.product}: {N(i.loadedL15)} L15"));
            return new NoticeContent(lines[0].TrimEnd('.'), lines, new { shipmentNumber = number, externalId = s.ExternalId, type = s.Type, status = s.Status, vehicle = registration, items }, documents);
        }, s.Id);
    }
    public void Statement(NotificationKind kind, ServiceStatement s) => Notify(kind, companyId => companyId is { } c && c != s.CustomerId ? null :
        new NoticeContent(kind == NotificationKind.StatementIssued ? $"Obračun usluga {s.Number}" : $"Poništen obračun {s.Number}", new[]
        {
            kind == NotificationKind.StatementIssued ? $"Izdat je obračun usluga {s.Number}." : $"Obračun {s.Number} je poništen. Razlog: {s.CancelReason}",
            $"Period: {s.PeriodFrom:yyyy-MM-dd} do {s.PeriodTo:yyyy-MM-dd}", $"Ukupno: {N(s.Total)} {s.Currency}"
        }, StatementData(s)));
    public object StatementData(ServiceStatement s) => new
    {
        number = s.Number, customer = _store.Find<Company>(s.CustomerId)?.ExternalId, periodFrom = s.PeriodFrom, periodTo = s.PeriodTo, currency = s.Currency, net = s.Net, tax = s.Tax, total = s.Total, cancelled = s.Status == StatementStatus.Cancelled,
        lines = s.Lines.Select(l => new { service = l.Service, quantity = l.Quantity, amount = l.Amount })
    };
    /// <summary>Upozorenje za ljude na terminalu; kompanije ga ne dobijaju.</summary>
    public void Internal(NotificationKind kind, string subject, IReadOnlyList<string> lines, object data, string? once = null) => Notify(kind, companyId => companyId is null ? new NoticeContent(subject, lines, data) : null, null, once);
}

public class NoticeClock { public DateTime? NextUtc { get; set; } }

/// <summary>Upozorenja koja ne izaziva nijedna radnja, nego protok vremena: rokovi. Proverava se jednom na sat, a svaki rok se javlja jednom.</summary>
public class NoticeService
{
    private readonly OutboundService _outbound; private readonly MeterService _meters; private readonly Journal _journal; private readonly NoticeClock _clock; private readonly CredentialService _credentials; private readonly ExciseService _excise; private readonly TerminalService _terminal;
    public NoticeService(OutboundService outbound, MeterService meters, Journal journal, NoticeClock clock, CredentialService credentials, ExciseService excise, TerminalService terminal) { _credentials = credentials; _excise = excise; _terminal = terminal; _outbound = outbound; _meters = meters; _journal = journal; _clock = clock; }

    public void Tick()
    {
        _outbound.Tick();
        var now = _journal.Now; if (now < (_clock.NextUtc ?? now)) return;
        _clock.NextUtc = now.AddHours(1);
        foreach (var m in _meters.Overview().Where(m => m.Meter.Active && m.State is MeterState.DueSoon or MeterState.Expired))
            _outbound.Internal(NotificationKind.MeterDue, m.State == MeterState.Expired ? $"Merilo {m.Meter.Name}: rok za baždarenje je prošao" : $"Merilo {m.Meter.Name}: bliži se rok za baždarenje",
                new[] { m.State == MeterState.Expired ? $"Merilu {m.Meter.Name} je prošao rok za baždarenje." : $"Merilu {m.Meter.Name} se bliži rok za baždarenje.", $"Rok: {m.DueDay:yyyy-MM-dd}" },
                new { meter = m.Meter.Name, state = m.State, due = m.DueDay, volumeLeftL = m.VolumeLeftL }, $"meter-{m.Meter.Id}-{m.Last?.Id}-{m.State}");
        // Dozvole: prevoznik dobija svoje, jednom kada rok počne da ističe i jednom kada istekne.
        foreach (var v in _credentials.Overview().Where(v => v.State is CredentialState.DueSoon or CredentialState.Expired))
            _outbound.Notify(NotificationKind.DeadlineDue, company => company is not null && company != v.CarrierId ? null : new NoticeContent(CredentialService.Describe(v), new[] { $"Rok: {v.ValidUntil:yyyy-MM-dd}" }, new { type = v.Type, subject = v.Name, state = v.State.ToString(), validUntil = v.ValidUntil }, Array.Empty<int>()), null, $"credential-{v.CredentialId}-{v.State}");
        foreach (var d in _excise.Overdue(DateOnly.FromDateTime(_terminal.ToLocal(now)).AddDays(1)))
            _outbound.Internal(NotificationKind.DeadlineDue, $"Akcizni dokument {d.Number}: bliži se rok za izveštaj o prijemu", new[] { $"Rok: {d.ReportDue:yyyy-MM-dd}" }, new { document = d.Number, d.OfficialNumber, due = d.ReportDue }, $"excise-{d.Id}");
    }
}
