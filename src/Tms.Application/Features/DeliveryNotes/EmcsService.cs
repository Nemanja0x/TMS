using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record EmcsView(EmcsDraft Draft, string Document, string? OfficialNumber, List<DeliveryGap> Gaps);
public record EmcsSource(int Id, string Number, TransactionDirection Direction, string Partner, string Goods, decimal QuantityL15, string? OfficialNumber, int? DraftId);

/// <summary>Priprema EMCS poruka uz postojeće akcizne dokumente. Akcizni dokument ostaje jedini zapis o robi; ovde je samo ono što poruka traži povrh njega.</summary>
public class EmcsService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal; private readonly IEmcsGateway _gateway;
    public EmcsService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal, IEmcsGateway gateway) { _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; _gateway = gateway; }

    private DateTimeOffset Local(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), _terminal.Zone);
    private string Goods(ExciseDocument d) => d.ProductId is not null ? _dir.Name<Product>(d.ProductId) : _dir.Name<Material>(d.MaterialId);
    public List<EmcsSource> Sources()
    {
        var drafts = _store.Set<EmcsDraft>().ToList();
        return _store.Set<ExciseDocument>().Where(d => d.Status != ExciseStatus.Cancelled).OrderByDescending(d => d.Id).Take(200).ToList().Select(d => new EmcsSource(d.Id, d.Number, d.Direction, _dir.Name<Company>(d.PartnerId), Goods(d), d.QuantityL15, d.OfficialNumber, drafts.FirstOrDefault(x => x.ExciseDocumentId == d.Id)?.Id)).ToList();
    }
    public EmcsView View(int id) { var d = _store.Get<EmcsDraft>(id); var x = _store.Get<ExciseDocument>(d.ExciseDocumentId); return new(d, x.Number, x.OfficialNumber, EmcsRules.Gaps(d)); }

    private EmcsTrader Trader(int? companyId, string? number)
    {
        var p = _store.Set<DeliveryParty>().FirstOrDefault(x => x.CompanyId == companyId)?.Data; return new() { ExciseNumber = number, Name = p?.Name ?? (companyId is null ? _terminal.Current().Name : _dir.Name<Company>(companyId)), Street = p?.Street, City = p?.City, PostalCode = p?.PostalCode };
    }
    /// <summary>Otprema daje nacrt dokumenta (IE815), prijem izveštaj (IE818). Šifre se prepisuju iz poslednjeg nacrta iste vrste i robe, jer ih je tamo uneo čovek.</summary>
    public EmcsView Prepare(int exciseId)
    {
        var x = _store.Get<ExciseDocument>(exciseId); if (x.Status == ExciseStatus.Cancelled) throw TmsException.Conflict("Akcizni dokument je poništen."); if (_store.Set<EmcsDraft>().FirstOrDefault(d => d.ExciseDocumentId == exciseId) is { } old) return View(old.Id);
        var kind = x.Direction == TransactionDirection.Dispatch ? EmcsKind.Ie815 : EmcsKind.Ie818; var last = _store.Set<EmcsDraft>().Where(d => d.Kind == kind).OrderByDescending(d => d.Id).ToList() is var all && all.FirstOrDefault(d => d.ProductId == x.ProductId && x.ProductId != null) is { } same ? same : all.FirstOrDefault(); var sameGoods = last is not null && last.ProductId == x.ProductId && x.ProductId is not null;
        var s = _store.Find<Shipment>(x.ShipmentId); var left = _store.Set<Transaction>().Where(t => t.ShipmentId == x.ShipmentId && !t.Reversed).OrderByDescending(t => t.EndedUtc).Select(t => (DateTime?)t.EndedUtc).FirstOrDefault();
        var d = new EmcsDraft
        {
            Kind = kind, ExciseDocumentId = x.Id, ProductId = x.ProductId, Reference = x.Number, CreatedUtc = _journal.Now, Goods = Goods(x), Quantity = x.QuantityL15, NetMassKg = Math.Round(x.MassKg, 3), GrossMassKg = Math.Round(x.MassKg, 3), Density15 = x.MassKg > 0 && x.QuantityL15 > 0 ? Math.Round(x.MassKg / x.QuantityL15 * 1000, 1) : null,
            Consignor = kind == EmcsKind.Ie815 ? Trader(null, x.ConsignorNumber) : Trader(x.PartnerId, x.ConsignorNumber), Consignee = kind == EmcsKind.Ie815 ? Trader(x.PartnerId, x.ConsigneeNumber) : Trader(null, x.ConsigneeNumber),
            Vehicle = s is null ? null : _dir.Registration(s) is { Length: > 35 } long1 ? long1[..35] : s is null ? null : _dir.Registration(s), DispatchUtc = left, InvoiceNumber = s?.Number, Arc = x.OfficialNumber, ArrivedOn = kind == EmcsKind.Ie818 && left is { } at ? DateOnly.FromDateTime(_terminal.ToLocal(at)) : null, Received = x.ReceivedL15,
            Language = last?.Language ?? (_terminal.Current().DocumentLanguage is "sr" ? "en" : _terminal.Current().DocumentLanguage), SenderCountry = last?.SenderCountry, DispatchWarehouse = last?.DispatchWarehouse, DispatchOffice = last?.DispatchOffice, DestinationOffice = last?.DestinationOffice, DestinationType = last?.DestinationType, GuarantorType = last?.GuarantorType, OriginType = last?.OriginType,
            TransportArrangement = last?.TransportArrangement, TransportMode = last?.TransportMode, TransportUnit = last?.TransportUnit, JourneyTime = last?.JourneyTime, PackageKind = last?.PackageKind, ExciseProductCode = sameGoods ? last!.ExciseProductCode : null, CnCode = sameGoods ? last!.CnCode : null
        };
        _store.Add(d); _audit.Created(d); _journal.Write(LogCategory.Operator, $"Pripremljeni su podaci za EMCS uz akcizni dokument {x.Number}."); return View(d.Id);
    }
    public EmcsView Update(EmcsDraft input)
    {
        var d = _store.Get<EmcsDraft>(input.Id); Concurrency.Check(d, input.Version); input.Kind = d.Kind; input.ExciseDocumentId = d.ExciseDocumentId; input.ProductId = d.ProductId; input.Reference = d.Reference; input.CreatedUtc = d.CreatedUtc; input.Quantity = d.Quantity;
        var changes = Audit.Diff(d, input); _store.Update(input); _audit.Updated(_store.Get<EmcsDraft>(d.Id), changes); return View(d.Id);
    }
    public string Xml(int id)
    {
        var d = _store.Get<EmcsDraft>(id); if (EmcsRules.Gaps(d) is { Count: > 0 } gaps) throw new TmsException("Podaci za EMCS poruku nisu potpuni.", 400, gaps.Select(g => g.Text));
        return EmcsXml.Write(d, Local(_journal.Now), d.DispatchUtc is { } at ? Local(at) : null);
    }
    public async Task SendAsync(int id, CancellationToken ct = default) { _gateway.EnsureReady(); await _gateway.SendAsync(_store.Get<EmcsDraft>(id), Xml(id), ct); }
}
