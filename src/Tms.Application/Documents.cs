using System.Net;
using System.Text;
using System.Text.Json;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Izrada dokumenata koji prate utovar, prijem i povraćaj (procedure, koraci 03, 07, 04 i 02).</summary>
public class DocumentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly IDocumentPrinter _printer;
    public DocumentService(ITmsStore store, Journal journal, Directory dir, IDocumentPrinter printer) { _store = store; _journal = journal; _dir = dir; _printer = printer; }

    private static string E(object? v) => WebUtility.HtmlEncode(v?.ToString() ?? "");
    private static string N(decimal? v, string format = "#,0.#") => v is null ? "" : v.Value.ToString(format, System.Globalization.CultureInfo.GetCultureInfo("sr-Latn-RS"));
    private static string D(DateTime? v) => v is null ? "" : v.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    private Document Create(DocumentType type, Shipment s, int? segment, string title, IEnumerable<(string Label, string? Value)> rows, string? tableHtml = null)
    {
        var sb = new StringBuilder();
        sb.Append($"<article class=\"doc\"><h1>{E(title)}</h1><table class=\"kv\">");
        foreach (var (label, value) in rows) sb.Append($"<tr><th>{E(label)}</th><td>{E(value)}</td></tr>");
        sb.Append("</table>").Append(tableHtml).Append($"<p class=\"foot\">Izrađeno: {D(_journal.Now)}</p></article>");
        return _store.Add(new Document { Type = type, ShipmentId = s.Id, SegmentNumber = segment, Title = title, Html = sb.ToString(), CreatedUtc = _journal.Now });
    }
    private static string Table(string[] head, IEnumerable<string[]> rows)
    {
        var sb = new StringBuilder("<table class=\"grid\"><tr>");
        foreach (var h in head) sb.Append($"<th>{E(h)}</th>");
        sb.Append("</tr>");
        foreach (var r in rows) { sb.Append("<tr>"); foreach (var c in r) sb.Append($"<td>{E(c)}</td>"); sb.Append("</tr>"); }
        return sb.Append("</table>").ToString();
    }
    private IEnumerable<(string, string?)> Header(Shipment s) => new (string, string?)[]
    {
        ("Broj naloga", s.Number), ("Broj iz ERP-a", s.ExternalId), ("Prevoznik", _dir.Name<Company>(s.CarrierId)),
        ("Vozilo", _dir.Registration(s)), ("Vozač", _dir.Name<Person>(s.DriverId))
    };

    /// <summary>Plan internog jednovremenog utovara po komorama i utakačkim rukama.</summary>
    public Document LoadingPlan(Shipment s, QueueEntry entry)
    {
        foreach (var old in _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type == DocumentType.LoadingPlan).ToList()) _store.Remove(old);
        var rows = entry.Plan.OrderBy(p => p.Sequence).ThenBy(p => p.CompartmentNo).Select(p =>
        {
            var seg = s.Segments.First(x => x.Number == p.SegmentNumber);
            return new[] { p.Sequence.ToString(), p.CompartmentNo.ToString(), _dir.Name<Product>(seg.ProductId), N(seg.OrderedQuantity), _dir.Name<Arm>(p.ArmId), seg.Number.ToString() };
        });
        return Create(DocumentType.LoadingPlan, s, null, $"Plan utovara {s.Number}",
            Header(s).Append(("Redni broj u redu", entry.QueueNumber.ToString())).Append(("Ostrvo", _dir.Name<Bay>(entry.BayId))),
            Table(new[] { "Redosled", "Komora", "Proizvod", "Količina L15", "Utakačka ruka", "Segment" }, rows));
    }

    /// <summary>Otpremnica po svakom originalnom nalogu, plus izjave o aditiviranju i markiranju.</summary>
    public List<Document> DeliveryDocuments(Shipment s)
    {
        foreach (var old in _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type != DocumentType.LoadingPlan).ToList()) _store.Remove(old);
        var docs = new List<Document>();
        var txs = _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList();
        foreach (var seg in s.Originals().Where(x => x.LoadedQuantity > 0).OrderBy(x => x.Number))
        {
            var order = _store.Find<Order>(seg.OrderId);
            var loadNo = seg.ControlNumber ?? seg.Number;
            var segTx = txs.Where(t => t.SegmentNumber == loadNo).ToList();
            var tanks = segTx.SelectMany(t => t.Draws).Select(d => _dir.Name<Tank>(d.TankId)).Distinct();
            var sublots = segTx.SelectMany(t => t.Draws).Select(d => _store.Find<Sublot>(d.SublotId)?.Number).Where(x => x is not null).Distinct();
            var product = _store.Find<Product>(seg.ProductId);
            docs.Add(Create(DocumentType.DeliveryNote, s, seg.Number, $"Otpremnica {s.Number}/{seg.Number}", Header(s).Concat(new (string, string?)[]
            {
                ("Kupac", _dir.Name<Company>(seg.PartnerId)), ("Primalac", _dir.Name<Company>(order?.ReceiverId)), ("Adresa isporuke", order?.DeliveryAddress),
                ("Porudžbina (ERP)", order?.ExternalId), ("Proizvod", product?.Name), ("Komora", seg.CompartmentNo.ToString()),
                ("Naručeno L15", N(seg.OrderedQuantity)), ("Utovareno L15", N(seg.LoadedQuantity)), ("Zapremina na temperaturi L", N(seg.LoadedGrossL)), ("Masa kg", N(seg.LoadedMassKg)),
                ("Gustina kg/m3", N(segTx.LastOrDefault()?.DensityKgM3)), ("Temperatura °C", N(segTx.LastOrDefault()?.TemperatureC)),
                ("Rezervoar", string.Join(", ", tanks)), ("Sublot", string.Join(", ", sublots)),
                ("Merenje", segTx.All(t => t.MeasurementValid) ? "validno" : "NEVALIDNO"), ("Završetak utovara", D(segTx.LastOrDefault()?.EndedUtc))
            })));
        }
        var materials = _store.Set<Material>().ToDictionary(m => m.Id);
        var loadedProducts = s.Originals().Where(x => x.LoadedQuantity > 0 && x.ProductId is not null).GroupBy(x => x.ProductId!.Value)
            .Select(g => (Product: _store.Find<Product>(g.Key)!, Qty: g.Sum(x => x.LoadedQuantity))).ToList();
        foreach (var (group, type, title) in new[] { (MaterialGroup.Additive, DocumentType.AdditiveStatement, "Izjava o aditiviranju"), (MaterialGroup.Marker, DocumentType.MarkingReport, "Izveštaj o izvršenom markiranju") })
        {
            var rows = loadedProducts.SelectMany(p => p.Product.Components.Where(c => c.IsAdditive && materials.TryGetValue(c.MaterialId, out var m) && m.Group == group)
                .Select(c => new[] { p.Product.Name, N(p.Qty), materials[c.MaterialId].Name, N(c.DosageMlPerM3), N(p.Qty / 1000m * c.DosageMlPerM3 / 1000m, "#,0.###") })).ToList();
            if (rows.Count > 0)
                docs.Add(Create(type, s, null, $"{title} {s.Number}", Header(s), Table(new[] { "Proizvod", "Količina L15", group == MaterialGroup.Marker ? "Marker" : "Aditiv", "Doziranje ml/m3", "Dodato L" }, rows)));
        }
        return docs;
    }

    /// <summary>Izveštaj o prijemu derivata iz AC, odnosno izveštaj o povraćaju robe.</summary>
    public Document ReceiptReport(Shipment s)
    {
        var isReturn = s.Type == ShipmentType.Return;
        var type = isReturn ? DocumentType.ReturnReport : DocumentType.ReceiptReport;
        foreach (var old in _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type == type).ToList()) _store.Remove(old);
        var txs = _store.Set<Transaction>().Where(t => t.ShipmentId == s.Id && !t.Reversed).ToList();
        var seg = s.Originals().First();
        var tank = _store.Find<Tank>(seg.TankId);
        var net = txs.Sum(t => t.NetVolumeL15); var mass = txs.Sum(t => t.MassKg);
        decimal? control = s.StartMeasurement is not null && s.EndMeasurement is not null ? s.EndMeasurement.VolumeL - s.StartMeasurement.VolumeL : null;
        string M(TankMeasurement? m) => m is null ? "" : $"{N(m.LevelMm)} mm, {N(m.TemperatureC)} °C, {N(m.Density15)} kg/m3";
        var rows = Header(s).Concat(new (string, string?)[]
        {
            (isReturn ? "Interni broj povraćaja" : "Interni broj prijema", s.InternalNumber), ("Isporučilac", isReturn ? null : _dir.Name<Company>(seg.PartnerId)),
            ("Broj otpremnice", s.SupplierDocumentNumber), ("Datum otpremnice", s.SupplierDocumentDate?.ToString("dd.MM.yyyy")),
            ("Vrsta robe", _dir.Name<Material>(seg.MaterialId)), ("Deklarisana zapremina L15", N(s.Originals().Sum(x => x.OrderedQuantity))),
            ("Deklarisana masa kg", N(s.Originals().Sum(x => x.DeclaredMassKg ?? 0))), ("Deklarisana gustina kg/m3", N(seg.DeclaredDensity)),
            ("Prijemni rezervoar", tank?.Name), ("Početak", D(txs.FirstOrDefault()?.StartedUtc)), ("Završetak", D(txs.LastOrDefault()?.EndedUtc)),
            ("Početne mere rezervoara", M(s.StartMeasurement)), ("Završne mere rezervoara", M(s.EndMeasurement)),
            ("Početna zapremina rezervoara L", N(s.StartMeasurement?.VolumeL)), ("Završna zapremina rezervoara L", N(s.EndMeasurement?.VolumeL)),
            ("Merilo - zapremina L15", N(net)), ("Merilo - masa kg", N(mass)), ("Merilo - gustina kg/m3", N(txs.LastOrDefault()?.DensityKgM3)),
            ("Kontrolna količina po rezervoaru L", N(control)), ("BRUTO masa kg", N(s.GrossWeighedKg)), ("TARA masa kg", N(s.TareWeighedKg)),
            ("NETO masa kg", N(s.GrossWeighedKg - s.TareWeighedKg)),
            ("Način knjiženja", s.Posting switch { PostingMode.Declared => "po deklarisanoj količini", PostingMode.Claim => "po reklamaciji", _ => isReturn ? (s.StockReversed ? "storno razduženja" : "bez promene stanja") : "" }),
            ("Knjižena zapremina L15", N(s.BookedVolumeL15)), ("Knjižena masa kg", N(s.BookedMassKg)), ("Napomena", s.Note), ("VSPO", s.ShiftLeader)
        });
        return Create(type, s, null, $"{(isReturn ? "Izveštaj o povraćaju robe" : "Izveštaj o prijemu derivata iz AC")} {s.Number}", rows);
    }

    /// <summary>Zapisnik o otpremi, odnosno prijemu naftnih derivata vagon cisternama, sa sva tri merenja (vaga, merilo, rezervoar).</summary>
    public Document RailReport(Shipment s, RailSummary summary)
    {
        foreach (var old in _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type == DocumentType.RailReport).ToList()) _store.Remove(old);
        var loading = s.Type == ShipmentType.RailLoading;
        string M(TankMeasurement? m) => m is null ? "" : $"{N(m.VolumeL)} L, {N(m.LevelMm)} mm, {N(m.TemperatureC)} °C";
        var first = s.Originals().First();
        var rows = new (string, string?)[]
        {
            ("Broj naloga", s.Number), ("Broj iz ERP-a", s.ExternalId), (loading ? "Interni broj" : "Broj prijema", s.InternalNumber), ("Kompozicija", _dir.Registration(s)), ("Prevoznik", _dir.Name<Company>(s.CarrierId)),
            (loading ? "Kupac" : "Isporučilac", _dir.Name<Company>(first.PartnerId)), ("Roba", loading ? _dir.Name<Product>(first.ProductId) : _dir.Name<Material>(first.MaterialId)),
            ("Rezervoar", _dir.Name<Tank>(s.MeasuredTankId)), ("Gustina na 15 °C kg/m3", $"{N(summary.Density15)} ({summary.DensitySource})"),
            ("1. Vaga (fiskalno) - neto kg", N(summary.WeighedNetTotalKg)), ("1. Vaga - zapremina L15", N(summary.WeighedVolumeTotalL15)),
            ("2. Merilo (kontrolno) L15", N(summary.MeteredTotalL15)), ("3. Rezervoar (kontrolno) L", N(summary.TankControlL)),
            ("Početne mere rezervoara", M(s.StartMeasurement)), ("Završne mere rezervoara", M(s.EndMeasurement)),
            ("Za knjiženje - masa kg", N(summary.PostMassTotalKg)), ("Za knjiženje - zapremina L15", N(summary.PostVolumeTotalL15)), ("VSPO", s.ShiftLeader), ("Napomena", s.Note)
        };
        var table = Table(new[] { "Red. br.", "Vagon", "Pozicija", "Dekl. neto kg", "Dekl. L15", "Bruto kg", "Tara kg", "Neto kg (vaga)", "L15 (vaga)", "Reklamacija", "Knjiži se kg", "Knjiži se L15" },
            summary.Wagons.Select(w => new[] { w.Sequence.ToString(), w.Wagon, w.Position ?? "", N(w.DeclaredNetKg), N(w.OrderedL15), N(w.WeighedGrossKg), N(w.WeighedTareKg), N(w.WeighedNetKg), N(w.WeighedVolumeL15),
                w.Claim switch { ClaimKind.Theft => "otuđenje", ClaimKind.Supplier => "prema isporučiocu", _ => "bez" } + (w.ClaimComment is null ? "" : $": {w.ClaimComment}"), N(w.PostMassKg), N(w.PostVolumeL15) }));
        return Create(DocumentType.RailReport, s, null, $"{(loading ? "Zapisnik o otpremi naftnih derivata VC" : "Zapisnik o prijemu naftnih derivata iz VC")} {s.Number}", rows, table);
    }

    public async Task PrintAsync(IEnumerable<Document> documents, CancellationToken ct = default)
    {
        foreach (var d in documents) { await _printer.PrintAsync(d, ct); d.Printed = true; }
    }
}

/// <summary>Izlazne poruke prema ERP-u. Svaka poruka se prvo zapisuje, pa šalje; neuspele se mogu ponoviti.</summary>
public class ErpOutbox
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IErpGateway _erp;
    public ErpOutbox(ITmsStore store, Journal journal, IErpGateway erp) { _store = store; _journal = journal; _erp = erp; }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<ErpPosting> PostAsync(string kind, Shipment s, object payload, CancellationToken ct = default)
    {
        var posting = _store.Add(new ErpPosting { Kind = kind, ShipmentId = s.Id, Payload = JsonSerializer.Serialize(payload, Json), CreatedUtc = _journal.Now });
        await SendAsync(posting, ct);
        return posting;
    }
    public async Task<ErpPosting> RetryAsync(int id, CancellationToken ct = default)
    {
        var p = _store.Get<ErpPosting>(id);
        if (p.Status == ErpPostingStatus.Sent) throw TmsException.Conflict("Poruka je već poslata.");
        await SendAsync(p, ct);
        return p;
    }
    private async Task SendAsync(ErpPosting p, CancellationToken ct)
    {
        p.Attempts++;
        ErpResult result;
        try { result = await _erp.SendAsync(p.Kind, p.Payload, ct); }
        catch (Exception ex) { result = new ErpResult(false, ex.Message); }
        p.Status = result.Success ? ErpPostingStatus.Sent : ErpPostingStatus.Failed;
        p.Error = result.Error; p.SentUtc = result.Success ? _journal.Now : null;
        _journal.Write(LogCategory.Erp, result.Success ? $"ERP: poslato '{p.Kind}'." : $"ERP: slanje '{p.Kind}' nije uspelo: {result.Error}", p.ShipmentId);
    }
}
