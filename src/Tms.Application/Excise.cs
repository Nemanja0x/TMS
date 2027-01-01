using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record ExciseDocumentInput(string? OfficialNumber, string? ConsignorNumber, string? ConsigneeNumber, string? Note);
public record ExciseReceipt(decimal? ReceivedL15, string? Note);
/// <param name="Released">Izdato u promet: akciza se duguje.</param>
/// <param name="Suspended">Otišlo u odloženom plaćanju.</param>
public record ExciseLine(int ProductId, string Product, string? FiscalCode, FiscalUnit Unit, decimal Released, decimal Suspended, decimal? Rate, decimal? Duty);
public record ExciseReturn(DateOnly From, DateOnly To, string Pack, string Currency, List<ExciseLine> Lines, decimal Duty, decimal ReceivedSuspendedL15, List<string> Warnings);

/// <summary>Akciza: prateći dokumenti za robu u odloženom plaćanju i obračun za period, po pravilima izabranog paketa zemlje.</summary>
public class ExciseService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly TerminalService _terminal; private readonly IExciseGateway _gateway; private readonly DocumentService _documents;
    public ExciseService(ITmsStore store, Journal journal, Directory dir, Records records, TerminalService terminal, IExciseGateway gateway, DocumentService documents) { _store = store; _journal = journal; _dir = dir; _records = records; _terminal = terminal; _gateway = gateway; _documents = documents; }
    public CountryPack Pack => CountryPacks.Get(_terminal.Current().CountryPack);
    private DateOnly Day(DateTime utc) => DateOnly.FromDateTime(_terminal.ToLocal(utc));

    public ExciseRate Save(ExciseRate r)
    {
        _store.Get<Product>(r.ProductId); Guard.Required(r.FiscalCode, "Poreska oznaka"); if (r.RatePer1000 < 0) throw new TmsException("Stopa ne može biti negativna.");
        if (r.ValidFrom == default) throw new TmsException("Datum početka važenja je obavezan.");
        if (_store.Set<ExciseRate>().Any(x => x.Id != r.Id && x.ProductId == r.ProductId && x.ValidFrom == r.ValidFrom)) throw TmsException.Conflict("Za taj proizvod već postoji stopa od istog dana.");
        return _records.Save(r);
    }
    public void DeleteRate(int id) => _records.Delete<ExciseRate>(id);
    private ExciseRate? Rate(int? productId, DateOnly day) => _store.Set<ExciseRate>().Where(r => r.ProductId == productId && r.ValidFrom <= day).OrderByDescending(r => r.ValidFrom).FirstOrDefault();

    /// <summary>
    /// Poziva se kada je nalog utovaren, odnosno kada je prijem proknjižen: za svaku robu i partnera po porudžbini sa odloženom akcizom nastaje dokument.
    /// </summary>
    public void OnCompleted(Shipment s)
    {
        if (_store.Set<ExciseDocument>().Any(d => d.ShipmentId == s.Id && d.Status != ExciseStatus.Cancelled)) return;
        var loading = s.Type is ShipmentType.TruckLoading or ShipmentType.RailLoading; if (!loading && s.Type is not (ShipmentType.TruckReceipt or ShipmentType.RailReceipt)) return;
        foreach (var g in s.Originals().Select(x => (X: x, Order: _store.Find<Order>(x.OrderId))).Where(x => x.Order is { DutySuspended: true }).GroupBy(x => (x.Order!.PartnerId, x.X.ProductId, x.X.MaterialId)))
        {
            var quantity = loading ? g.Sum(x => x.X.LoadedQuantity) : g.Sum(x => x.X.LoadedQuantity > 0 ? x.X.LoadedQuantity : x.X.OrderedQuantity); if (quantity <= 0) continue;
            var t = _terminal.Current(); var partner = _store.Find<Company>(g.Key.PartnerId); var day = Day(_journal.Now);
            var d = _store.Add(new ExciseDocument { Number = $"A-{_store.Set<ExciseDocument>().Count() + 1:000000}", Direction = loading ? TransactionDirection.Dispatch : TransactionDirection.Receipt, ShipmentId = s.Id, PartnerId = g.Key.PartnerId, ProductId = g.Key.ProductId, MaterialId = g.Key.MaterialId,
                QuantityL15 = quantity, MassKg = g.Sum(x => x.X.LoadedMassKg), FiscalCode = Rate(g.Key.ProductId, day)?.FiscalCode, ConsignorNumber = loading ? t.ExciseNumber : partner?.ExciseNumber, ConsigneeNumber = loading ? partner?.ExciseNumber : t.ExciseNumber, CreatedUtc = _journal.Now,
                ReceivedL15 = loading ? null : quantity, ReportDue = !loading && Pack.ReceiptDays > 0 ? CountryPacks.AddWorkingDays(day, Pack.ReceiptDays) : null });
            _journal.Write(LogCategory.Workflow, $"Nalog {s.Number}: otvoren akcizni dokument {d.Number}.", s.Id);
        }
    }

    private ExciseDocument Open(int id) { var d = _store.Get<ExciseDocument>(id); if (d.Status is ExciseStatus.Received or ExciseStatus.Cancelled) throw TmsException.Conflict("Akcizni dokument je zaključen."); return d; }
    private void Validate(ExciseDocument d)
    {
        var pack = Pack;
        foreach (var number in new[] { d.ConsignorNumber, d.ConsigneeNumber }.Where(n => !string.IsNullOrEmpty(n))) if (!CountryPacks.Valid(pack.OperatorPattern, number!)) throw new TmsException($"Akcizni broj '{number}' nije ispravnog oblika.");
        if (d.OfficialNumber is null) return;
        if (!CountryPacks.Valid(pack.NumberPattern, d.OfficialNumber)) throw new TmsException($"Oznaka '{d.OfficialNumber}' nije ispravnog oblika.");
        if (_store.Set<ExciseDocument>().Any(x => x.Id != d.Id && x.OfficialNumber == d.OfficialNumber && x.Direction == d.Direction && x.ShipmentId != d.ShipmentId && x.Status != ExciseStatus.Cancelled)) throw TmsException.Conflict($"Oznaka '{d.OfficialNumber}' je već na drugom dokumentu.");
    }

    /// <summary>Ručni upis oznake i akciznih brojeva; sa oznakom je dokument prihvaćen.</summary>
    public ExciseDocument Update(int id, ExciseDocumentInput input)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
        var d = Open(id); var next = Audit.Copy(d); next.OfficialNumber = Clean(input.OfficialNumber); next.ConsignorNumber = Clean(input.ConsignorNumber); next.ConsigneeNumber = Clean(input.ConsigneeNumber); next.Note = input.Note?.Trim();
        Validate(next); var before = Audit.Copy(d);
        d.OfficialNumber = next.OfficialNumber; d.ConsignorNumber = next.ConsignorNumber; d.ConsigneeNumber = next.ConsigneeNumber; d.Note = next.Note; d.Status = d.OfficialNumber is null ? ExciseStatus.Draft : ExciseStatus.Accepted;
        _records.Changed(before, d, $"Akcizni dokument {d.Number}: oznaka {d.OfficialNumber ?? "-"}.");
        return d;
    }
    /// <summary>Traži oznaku od sistema nadležnog organa. Dok veza sa tim sistemom nije napisana, oznaka se upisuje ručno.</summary>
    public async Task<ExciseDocument> SubmitAsync(int id, CancellationToken ct = default)
    {
        var d = Open(id); if (d.Direction != TransactionDirection.Dispatch) throw TmsException.Conflict("Dokument za primljenu robu otvara pošiljalac; upišite njegovu oznaku.");
        if (d.OfficialNumber is not null) throw TmsException.Conflict("Dokument već ima oznaku.");
        if (Pack.OperatorPattern is not null && (string.IsNullOrEmpty(d.ConsignorNumber) || string.IsNullOrEmpty(d.ConsigneeNumber))) throw new TmsException("Upišite akcizne brojeve pošiljaoca i primaoca.");
        Validate(d); var number = await _gateway.SubmitAsync(d, Pack, ct); var before = Audit.Copy(d);
        d.OfficialNumber = number; d.Status = ExciseStatus.Accepted; _records.Changed(before, d, $"Akcizni dokument {d.Number}: oznaka {number}.");
        return d;
    }
    /// <summary>Kraj kretanja robe: kod prijema je poslat izveštaj o prijemu, kod otpreme je primalac potvrdio.</summary>
    public ExciseDocument Receive(int id, ExciseReceipt input)
    {
        var d = Open(id); if (d.Status != ExciseStatus.Accepted) throw TmsException.Conflict("Dokument još nema oznaku.");
        if (input.ReceivedL15 is < 0) throw new TmsException("Količina ne može biti negativna.");
        var before = Audit.Copy(d); d.ReceivedL15 = input.ReceivedL15 ?? d.ReceivedL15 ?? d.QuantityL15; d.Note = input.Note?.Trim() ?? d.Note; d.ReportedUtc = _journal.Now; d.Status = ExciseStatus.Received;
        _records.Changed(before, d, $"Akcizni dokument {d.Number}: potvrđen prijem {d.ReceivedL15:0} L15.");
        return d;
    }
    public ExciseDocument Cancel(int id, string? reason)
    {
        var d = Open(id); Guard.Required(reason, "Razlog"); var before = Audit.Copy(d); d.Status = ExciseStatus.Cancelled; d.Note = reason!.Trim();
        _records.Changed(before, d, $"Akcizni dokument {d.Number} poništen. Razlog: {d.Note}");
        return d;
    }
    public Document Print(int id) { var d = _store.Get<ExciseDocument>(id); return _documents.Excise(d, Pack); }

    /// <summary>Roba koja je otišla ili stigla u odloženom plaćanju, a dokument nema oznaku ili izveštaj o prijemu kasni.</summary>
    public List<ExciseDocument> Overdue(DateOnly today) => _store.Set<ExciseDocument>().Where(d => d.ReportDue != null && d.ReportDue <= today && d.Status != ExciseStatus.Received && d.Status != ExciseStatus.Cancelled).ToList();

    public ExciseReturn Return(DateOnly from, DateOnly to)
    {
        if (to < from) throw new TmsException("Kraj perioda je pre početka."); if (to.DayNumber - from.DayNumber > 366) throw new TmsException("Period može biti najviše godinu dana.");
        DateTime a = _terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)); var pack = Pack; var warnings = new List<string>();
        var tx = _store.Set<Transaction>().Where(t => !t.Reversed && t.Direction == TransactionDirection.Dispatch && t.ShipmentId != 0 && t.ProductId != null && t.EndedUtc >= a && t.EndedUtc < b).ToList(); var shipments = new Dictionary<int, Shipment>(); var parts = new List<(int Product, DateOnly Day, bool Suspended, decimal L15)>();
        foreach (var t in tx)
        {
            if (!shipments.TryGetValue(t.ShipmentId, out var s)) shipments[t.ShipmentId] = s = _store.Get<Shipment>(t.ShipmentId);
            var seg = s.Segments.FirstOrDefault(x => x.Number == t.SegmentNumber); var items = seg is null ? new List<Segment>() : seg.IsControl ? s.Segments.Where(x => x.ControlNumber == seg.Number).ToList() : new() { seg };
            // Komora sa više naloga: količina se deli srazmerno naručenom, jer jedan kupac može biti u odloženom plaćanju, a drugi ne.
            var total = items.Sum(x => x.OrderedQuantity); if (total <= 0) { parts.Add((t.ProductId!.Value, Day(t.EndedUtc), false, t.NetVolumeL15)); continue; }
            foreach (var x in items) parts.Add((t.ProductId!.Value, Day(t.EndedUtc), _store.Find<Order>(x.OrderId)?.DutySuspended == true, t.NetVolumeL15 * x.OrderedQuantity / total));
        }
        // Brod i cevovod nose materijal, a ne proizvod: u obračun ulaze tek kada se za njih upiše proizvod, pa se ovde samo najavljuju.
        var bulk = _store.Set<BulkMovement>().Where(m => m.Status == BulkStatus.Completed && m.Direction == TransactionDirection.Dispatch && m.EndedUtc >= a && m.EndedUtc < b).ToList(); if (bulk.Count > 0) warnings.Add($"Otprema brodom i cevovodom ({bulk.Sum(m => m.BookedL15 ?? 0):0} L15) nije u ovom obračunu.");
        var lines = new List<ExciseLine>();
        foreach (var g in parts.GroupBy(p => (p.Product, Rate: Rate(p.Product, p.Day)?.Id)).OrderBy(g => g.Key.Product).ThenBy(g => g.Key.Rate))
        {
            var product = _store.Get<Product>(g.Key.Product); var rate = _store.Find<ExciseRate>(g.Key.Rate); var group = product.Components.Where(c => !c.IsAdditive).OrderByDescending(c => c.Percent).Select(c => _store.Find<Material>(c.MaterialId)?.Group).FirstOrDefault() ?? MaterialGroup.Diesel;
            decimal Unit(bool suspended) => Math.Round(CountryPacks.Convert(g.Where(p => p.Suspended == suspended).Sum(p => p.L15), pack.Unit, group, product.Density15), 1);
            var released = Unit(false); lines.Add(new(product.Id, product.Name, rate?.FiscalCode, pack.Unit, released, Unit(true), rate?.RatePer1000, rate is null ? null : Math.Round(released * rate.RatePer1000 / 1000m, 2)));
            if (rate is null) warnings.Add($"Za proizvod {product.Name} nije upisana stopa.");
        }
        var documents = _store.Set<ExciseDocument>().Where(d => d.CreatedUtc >= a && d.CreatedUtc < b && d.Status != ExciseStatus.Cancelled).ToList();
        if (documents.Count(d => d.Status == ExciseStatus.Draft) is > 0 and var drafts) warnings.Add($"Bez oznake nadležnog organa je dokumenata: {drafts}.");
        return new ExciseReturn(from, to, pack.Name, _terminal.Current().Currency, lines, lines.Sum(l => l.Duty ?? 0), documents.Where(d => d.Direction == TransactionDirection.Receipt).Sum(d => d.ReceivedL15 ?? d.QuantityL15), warnings);
    }
}
