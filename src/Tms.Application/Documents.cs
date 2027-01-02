using System.Net;
using System.Text;
using System.Text.Json;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Izrada dokumenata koji prate utovar, prijem i povraćaj (procedure, koraci 03, 07, 04 i 02).</summary>
public class DocumentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly OutboundService _outbound;
    private readonly TerminalService _terminal; private readonly AttachmentService _attachments;
    public DocumentService(ITmsStore store, Journal journal, Directory dir, OutboundService outbound, TerminalService terminal, AttachmentService attachments)
    { _store = store; _journal = journal; _dir = dir; _outbound = outbound; _terminal = terminal; _attachments = attachments; }

    // Jezik i vremenska zona dokumenata su podešavanje terminala, a ne korisnika koji ih je pokrenuo: dokument ide vozaču i kupcu.
    private TerminalSettings? _settings;
    private string Language => (_settings ??= _terminal.Current()).DocumentLanguage;
    /// <summary>Tekst dokumenta na jeziku terminala.</summary>
    public string L(string text) => Localization.MessageCatalog.Translate(text, Language);
    private string EL(string text) => E(L(text));

    private static string E(object? v) => WebUtility.HtmlEncode(v?.ToString() ?? "");
    private string N(decimal? v, string format = "#,0.#") => v is null ? "" : v.Value.ToString(format, Culture);
    private System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.GetCultureInfo(Language == "sr" ? "sr-Latn-RS" : "en-GB");
    private string DateFormat => Language == "sr" ? "dd.MM.yyyy" : "dd MMM yyyy";
    private string D(DateTime? v) => v is null ? "" : _terminal.ToLocal(v.Value).ToString(DateFormat + " HH:mm", Culture);
    private string Day(DateTime? v) => v is null ? "" : v.Value.ToString(DateFormat, Culture);

    private Document Create(DocumentType type, Shipment s, int? segment, string title, IEnumerable<(string Label, string? Value)> rows, string? tableHtml = null)
    {
        var sb = new StringBuilder();
        sb.Append($"<article class=\"doc\"><h1>{EL(title)}</h1><table class=\"kv\">");
        foreach (var (label, value) in rows) sb.Append($"<tr><th>{EL(label)}</th><td>{E(value)}</td></tr>");
        sb.Append("</table>").Append(tableHtml).Append($"<p class=\"foot\">{EL("Izrađeno")}: {D(_journal.Now)}</p></article>");
        return DocumentSeals.Stamp(_store, _store.Add(new Document { Type = type, ShipmentId = s.Id, SegmentNumber = segment, Title = L(title), Html = sb.ToString(), CreatedUtc = _journal.Now }), L);
    }
    public string Table(string[] head, IEnumerable<string[]> rows)
    {
        var sb = new StringBuilder("<table class=\"grid\"><tr>");
        foreach (var h in head) sb.Append($"<th>{EL(h)}</th>");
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
            // U komori sa robom više vlasnika otpremnica navodi samo robu svog vlasnika.
            var draws = segTx.SelectMany(t => t.Draws).Where(d => order?.StockOwnerId is not { } owner || d.ForOwnerId == owner).ToList();
            var tanks = draws.Select(d => _dir.Name<Tank>(d.TankId)).Distinct();
            var sublots = draws.Select(d => _store.Find<Sublot>(d.SublotId)?.Number).Where(x => x is not null).Distinct();
            var product = _store.Find<Product>(seg.ProductId);
            docs.Add(Create(DocumentType.DeliveryNote, s, seg.Number, $"Otpremnica {s.Number}/{seg.Number}", Header(s).Concat(new (string, string?)[]
            {
                ("Kupac", _dir.Name<Company>(seg.PartnerId)), ("Primalac", _dir.Name<Company>(order?.ReceiverId)), ("Adresa isporuke", order?.DeliveryAddress),
                ("Porudžbina (ERP)", order?.ExternalId), ("Proizvod", product?.Name), ("Komora", seg.CompartmentNo.ToString()),
                ("Naručeno L15", N(seg.OrderedQuantity)), ("Utovareno L15", N(seg.LoadedQuantity)), ("Zapremina na temperaturi L", N(seg.LoadedGrossL)), ("Masa kg", N(seg.LoadedMassKg)),
                ("Gustina kg/m3", N(segTx.LastOrDefault()?.DensityKgM3)), ("Temperatura °C", N(segTx.LastOrDefault()?.TemperatureC)),
                ("Rezervoar", string.Join(", ", tanks)), ("Sublot", string.Join(", ", sublots)),
                ("Merenje", segTx.All(t => t.MeasurementValid) ? L("validno") : L("NEVALIDNO")), ("Završetak utovara", D(segTx.LastOrDefault()?.EndedUtc))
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
        // Priloženi fajlovi (izveštaj laboratorije, bezbednosni list) idu uz otpremu robe na koju se odnose.
        foreach (var a in _attachments.ForDelivery(txs.SelectMany(t => t.Draws).ToList()))
            docs.Add(_store.Add(new Document { Type = DocumentType.QualityCertificate, ShipmentId = s.Id, Title = a.FileName, AttachmentId = a.Id, CreatedUtc = _journal.Now }));
        return docs;
    }

    /// <summary>Izveštaj o prijemu derivata iz AC, odnosno izveštaj o povraćaju robe.</summary>
    public Document ReceiptReport(Shipment s, decimal allowedDeviationPercent = 0.15m)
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
            ("Broj otpremnice", s.SupplierDocumentNumber), ("Datum otpremnice", Day(s.SupplierDocumentDate)),
            ("Vrsta robe", _dir.Name<Material>(seg.MaterialId)), ("Deklarisana zapremina L15", N(s.Originals().Sum(x => x.OrderedQuantity))),
            ("Deklarisana masa kg", N(s.Originals().Sum(x => x.DeclaredMassKg ?? 0))), ("Deklarisana gustina kg/m3", N(seg.DeclaredDensity)),
            ("Prijemni rezervoar", tank?.Name), ("Početak", D(txs.FirstOrDefault()?.StartedUtc)), ("Završetak", D(txs.LastOrDefault()?.EndedUtc)),
            ("Početne mere rezervoara", M(s.StartMeasurement)), ("Završne mere rezervoara", M(s.EndMeasurement)),
            ("Početna zapremina rezervoara L", N(s.StartMeasurement?.VolumeL)), ("Završna zapremina rezervoara L", N(s.EndMeasurement?.VolumeL)),
            ("Merilo - zapremina L15", N(net)), ("Merilo - masa kg", N(mass)), ("Merilo - gustina kg/m3", N(txs.LastOrDefault()?.DensityKgM3)),
            ("Razlika merilo / deklarisano", isReturn ? null : Dev(Tms.Domain.Rules.DeviationCheck.Compare(s.Originals().Sum(x => x.OrderedQuantity), s.Originals().All(x => x.DeclaredMassKg is not null) ? s.Originals().Sum(x => x.DeclaredMassKg) : null, net, mass, allowedDeviationPercent))),
            ("Kontrolna količina po rezervoaru L", N(control)), ("BRUTO masa kg", N(s.GrossWeighedKg)), ("TARA masa kg", N(s.TareWeighedKg)),
            ("NETO masa kg", N(s.GrossWeighedKg - s.TareWeighedKg)),
            ("Način knjiženja", L(s.Posting switch { PostingMode.Declared => "po deklarisanoj količini", PostingMode.Claim => "po reklamaciji", _ => isReturn ? (s.StockReversed ? "storno razduženja" : "bez promene stanja") : "" })),
            ("Knjižena zapremina L15", N(s.BookedVolumeL15)), ("Knjižena masa kg", N(s.BookedMassKg)), ("Napomena", s.Note), ("VSPO", s.ShiftLeader)
        });
        return Create(type, s, null, $"{(isReturn ? "Izveštaj o povraćaju robe" : "Izveštaj o prijemu derivata iz AC")} {s.Number}", rows);
    }

    private string Dev(Tms.Domain.Rules.Deviation d) => d.DiffL15 is null ? "" : $"{N(d.DiffL15)} L15 / {N(d.DiffKg)} kg / {N(d.Percent, "0.00")} %{(d.ExceedsAllowed == true ? " - " + L("PREKO DOZVOLJENOG") : "")}";

    /// <summary>Izveštaj o prijemu aditiva iz IBC kontejnera (procedura Aditiviranje, korak 02.4).</summary>
    private Document Loose(DocumentType type, string title, IEnumerable<(string Label, string? Value)> rows, string html)
    {
        var d = Create(type, new Shipment(), null, title, rows, html); return d;
    }
    private string Percent(decimal? v) => v is null ? "" : N(v, "0.00") + " %";

    /// <summary>Zapisnik o pristajanju: tok događaja, zastoji, količine po stavkama i vreme stajanja.</summary>
    public Document VesselReport(VesselCall c, Domain.Rules.LaytimeResult? time, IReadOnlyList<CargoSummary> cargo)
    {
        var vessel = _store.Get<Vessel>(c.VesselId); var currency = _terminal.Current().Currency;
        var html = new StringBuilder($"<h2>{EL("Teret")}</h2>").Append(Table(new[] { "Roba", "Vlasnik", "Smer", "Najavljeno L15", "Obala L15", "Obala kg", "Brod L15", "Tovarni list", "Tovarni list L15", "Razlika" }, c.Cargo.Select(x =>
        {
            var s = cargo.First(y => y.Line == x.Line);
            return new[] { _dir.Name<Material>(x.MaterialId), _dir.Name<Company>(x.OwnerId), L(x.Direction == TransactionDirection.Receipt ? "Istovar" : "Utovar"), N(x.NominatedL15), N(s.ShoreL15), N(s.ShoreKg), N(s.ShipL15), x.BillOfLading ?? "", N(s.BillL15), Percent(s.ShoreToBill.Percent) };
        })));
        if (c.Stoppages.Count > 0) html.Append($"<h2>{EL("Zastoji")}</h2>").Append(Table(new[] { "Od", "Do", "Zbog koga", "Razlog", "Ulazi u vreme" }, c.Stoppages.OrderBy(s => s.FromUtc).Select(s => new[] { D(s.FromUtc), D(s.ToUtc), L(Party(s.Party)), s.Reason, N(s.CountsPercent) + " %" })));
        if (c.Checklist.Count > 0) html.Append($"<h2>{EL("Kontrolna lista")}</h2>").Append(Table(new[] { "Br.", "Pitanje", "Odgovor", "Ko", "Kada", "Napomena" }, c.Checklist.Select(i => new[] { i.No.ToString(), i.Text, L(i.Answer switch { CheckAnswer.Yes => "da", CheckAnswer.No => "ne", CheckAnswer.NotApplicable => "ne odnosi se", _ => "bez odgovora" }), i.By ?? "", D(i.AtUtc), i.Note ?? "" })));
        return Loose(DocumentType.VesselReport, $"Zapisnik o pristajanju {c.Number}", new (string, string?)[]
        {
            ("Brod", vessel.Name), ("IMO ili registarski broj", vessel.RegistrationNumber), ("Putovanje", c.Voyage), ("Agent", c.Agent), ("Vez", _dir.Name<Berth>(c.BerthId)), ("Brod je spreman", D(c.ReadyUtc)), ("Vezan", D(c.BerthedUtc)),
            ("Creva priključena", D(c.HosesOnUtc)), ("Creva skinuta", D(c.HosesOffUtc)), ("Isplovio", D(c.DepartedUtc)), ("Vreme stajanja teče od", D(time?.StartUtc)), ("Dozvoljeno h", N(time?.AllowedHours, "0.00")), ("Iskorišćeno h", N(time?.UsedHours, "0.00")),
            ("Prekostojnica", time is null ? null : $"{N(time.DemurrageHours, "0.00")} h, {N(time.Demurrage, "#,0.00")} {currency}"), ("Nagrada za ušteđeno vreme", time is null ? null : $"{N(time.SavedHours, "0.00")} h, {N(time.Despatch, "#,0.00")} {currency}")
        }, html.ToString());
    }
    private static string Party(StoppageParty p) => p switch { StoppageParty.Terminal => "terminal", StoppageParty.Vessel => "brod", StoppageParty.Weather => "vreme", _ => "drugo" };

    /// <summary>Štampa akciznog dokumenta: podaci koji prate robu. Pravnu snagu ima zapis u sistemu nadležnog organa.</summary>
    public Document Excise(ExciseDocument d, Domain.Rules.CountryPack pack)
    {
        var s = _store.Find<Shipment>(d.ShipmentId); var terminal = _terminal.Current(); var partner = _dir.Name<Company>(d.PartnerId); var loading = d.Direction == TransactionDirection.Dispatch;
        return Loose(DocumentType.ExciseDocument, $"Akcizni dokument {d.Number}", new (string, string?)[]
        {
            ("Vrsta dokumenta", L(pack.Document)), ("Oznaka", d.OfficialNumber ?? L("bez oznake")), ("Pošiljalac", loading ? terminal.Name : partner), ("Akcizni broj pošiljaoca", d.ConsignorNumber), ("Primalac", loading ? partner : terminal.Name), ("Akcizni broj primaoca", d.ConsigneeNumber),
            ("Nalog", s?.Number), ("Vozilo", s is null ? null : _dir.Registration(s)), ("Roba", d.ProductId is not null ? _dir.Name<Product>(d.ProductId) : _dir.Name<Material>(d.MaterialId)), ("Poreska oznaka", d.FiscalCode), ("Količina L15", N(d.QuantityL15)), ("Masa kg", N(d.MassKg)), ("Primljeno L15", N(d.ReceivedL15)), ("Napomena", d.Note)
        }, "");
    }
    public static string Bio(BioKind k) => k switch { BioKind.Fame => "Biodizel (FAME)", BioKind.Hvo => "HVO", BioKind.Ethanol => "Etanol", BioKind.Etbe => "ETBE", _ => "drugo" };
    public Document BioCertificate(BioClaim c, IReadOnlyList<(BioLot Lot, decimal Quantity)> parts) => Loose(DocumentType.BioCertificate, $"Potvrda o poreklu biogoriva {c.Number}", new (string, string?)[]
        {
            ("Datum", c.Day.ToString("dd.MM.yyyy.", System.Globalization.CultureInfo.InvariantCulture)), ("Vlasnik robe", _dir.Name<Company>(c.OwnerId)), ("Kupac", _dir.Name<Company>(c.PartnerId)), ("Biogorivo", L(Bio(c.Kind))), ("Količina L15", N(c.QuantityL15)), ("Energija MJ", N(c.EnergyMj)),
            ("Emisija g CO2eq/MJ", N(c.GhgGPerMj, "0.00")), ("Ušteda prema fosilnom gorivu", Percent(BioService.Saving(c.GhgGPerMj))), ("Napomena", c.Note)
        }, Table(new[] { "Primljena potvrda", "Sirovina", "Zemlja porekla", "Šema", "Količina L15", "g CO2eq/MJ", "Računa se dvostruko" }, parts.Select(p => new[] { p.Lot.Number, p.Lot.Feedstock, p.Lot.Country ?? "", p.Lot.Scheme ?? "", N(p.Quantity), N(p.Lot.GhgGPerMj, "0.00"), L(p.Lot.DoubleCounting ? "da" : "ne") })));

    /// <summary>Listić o predaji robe cevovodom.</summary>
    public Document BatchReport(PipelineBatch b, IReadOnlyList<BulkMovement> movements, Domain.Rules.Deviation difference) =>
        Loose(DocumentType.BatchReport, $"Predaja robe cevovodom {b.Number}", new (string, string?)[]
        {
            ("Cevovod", _dir.Name<Pipeline>(b.PipelineId)), ("Oznaka kod prevoznika", b.CarrierNumber), ("Smer", L(b.Direction == TransactionDirection.Receipt ? "Prijem" : "Otprema")), ("Roba", _dir.Name<Material>(b.MaterialId)), ("Vlasnik", _dir.Name<Company>(b.OwnerId)),
            ("Najavljeno L15", N(b.NominatedL15)), ("Naše merenje L15", N(movements.Sum(m => m.BookedL15))), ("Listić prevoznika", b.CarrierTicket), ("Listić prevoznika L15", N(b.CarrierL15)), ("Razlika", Percent(difference.Percent)), ("Napomena", b.Note)
        }, Table(new[] { "Broj", "Rezervoar", "Od", "Do", "Po rezervoaru L15", "Po merilu L15", "Proknjiženo L15", "Masa kg", "Gustina kg/m3", "Listić" }, movements.Select(m => new[] { m.Number, _dir.Name<Tank>(m.TankId), D(m.StartedUtc), D(m.EndedUtc), N(m.TankL15), N(m.MeterL15), N(m.BookedL15), N(m.BookedKg), N(m.Density15), m.TicketNumber ?? "" })));

    public Document AdditiveReceiptReport(AdditiveReceipt r)
    {
        var material = _store.Find<Material>(r.MaterialId);
        string M(TankMeasurement? m) => m is null ? "" : $"{N(m.VolumeL)} L, {N(m.LevelMm)} mm, {N(m.TemperatureC)} °C, {N(m.Density15)} kg/m3";
        decimal? density = r.DeclaredMassKg is not null && r.DeclaredVolumeL > 0 ? Math.Round(r.DeclaredMassKg.Value / r.DeclaredVolumeL * 1000m, 1) : null;
        var sb = new StringBuilder($"<article class=\"doc\"><h1>{EL("Izveštaj o prijemu aditiva " + r.Number)}</h1><table class=\"kv\">");
        foreach (var (label, value) in new (string, string?)[]
        {
            ("Šifra aditiva", material?.Code), ("Naziv aditiva", material?.Name), ("Broj otpremnice", r.SupplierDocumentNumber), ("Datum otpremnice", Day(r.SupplierDocumentDate)),
            ("Deklarisana zapremina L", N(r.DeclaredVolumeL)), ("Deklarisana masa kg", N(r.DeclaredMassKg)), ("Deklarisana gustina kg/m3", N(density, "#,0.0")), ("Datum prijema", D(r.End?.AtUtc)),
            ("Prijemni rezervoar", _dir.Name<Tank>(r.TankId)), ("Početne mere", M(r.Start)), ("Završne mere", M(r.End)), ("Primljena zapremina L", N(r.ReceivedVolumeL)),
            ("Razlika (deklarisano - primljeno) L", N(r.DeclaredVolumeL - r.ReceivedVolumeL)), ("Napomena", r.Note), ("Operater", r.Operator)
        }) sb.Append($"<tr><th>{EL(label)}</th><td>{E(value)}</td></tr>");
        sb.Append($"</table><p class=\"foot\">{EL("Izrađeno")}: {D(_journal.Now)}. {EL("Prijem aditiva se u ERP knjiži ručno.")}</p></article>");
        return _store.Add(new Document { Type = DocumentType.AdditiveReceiptReport, ShipmentId = 0, AdditiveReceiptId = r.Id, Title = L("Izveštaj o prijemu aditiva " + r.Number), Html = sb.ToString(), CreatedUtc = _journal.Now });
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
            ("Rezervoar", _dir.Name<Tank>(s.MeasuredTankId)), ("Gustina na 15 °C kg/m3", $"{N(summary.Density15)} ({L(summary.DensitySource)})"),
            ("Deklarisano / naručeno", $"{N(summary.DeclaredTotalL15)} L15 / {N(summary.DeclaredTotalKg)} kg"), ("Dozvoljeno odstupanje", $"{N(summary.AllowedL15)} L15 / {N(summary.AllowedKg)} kg"),
            ("1. Vaga (fiskalno)", $"{N(summary.WeighedVolumeTotalL15)} L15 / {N(summary.WeighedNetTotalKg)} kg"), ("   razlika u odnosu na deklarisano", Dev(summary.Scale)),
            ("2. Merni skid (kontrolno)", $"{N(summary.Meter.MeasuredL15)} L15 / {N(summary.Meter.MeasuredKg)} kg"), ("   razlika u odnosu na deklarisano", Dev(summary.Meter)),
            ("3. Rezervoar (kontrolno) L", N(summary.TankControlL)), ("Gustina u rezervoaru pre prijema kg/m3", N(summary.TankDensityBefore)), ("Računska gustina u rezervoaru posle prijema kg/m3", N(summary.TankDensityAfterComputed)),
            ("Početne mere rezervoara", M(s.StartMeasurement)), ("Završne mere rezervoara", M(s.EndMeasurement)),
            ("Za knjiženje - masa kg", N(summary.PostMassTotalKg)), ("Za knjiženje - zapremina L15", N(summary.PostVolumeTotalL15)), ("VSPO", s.ShiftLeader), ("Napomena", s.Note)
        };
        var table = Table(new[] { "Red. br.", "Vagon", "Pozicija", "Dekl. neto kg", "Dekl. L15", "Bruto kg", "Tara kg", "Neto kg (vaga)", "L15 (vaga)", "Reklamacija", "Knjiži se kg", "Knjiži se L15" },
            summary.Wagons.Select(w => new[] { w.Sequence.ToString(), w.Wagon, w.Position ?? "", N(w.DeclaredNetKg), N(w.OrderedL15), N(w.WeighedGrossKg), N(w.WeighedTareKg), N(w.WeighedNetKg), N(w.WeighedVolumeL15),
                L(w.Claim switch { ClaimKind.Theft => "otuđenje", ClaimKind.Supplier => "prema isporučiocu", _ => "bez" }) + (w.ClaimComment is null ? "" : $": {w.ClaimComment}"), N(w.PostMassKg), N(w.PostVolumeL15) }));
        return Create(DocumentType.RailReport, s, null, $"{(loading ? "Zapisnik o otpremi naftnih derivata VC" : "Zapisnik o prijemu naftnih derivata iz VC")} {s.Number}", rows, table);
    }

    /// <summary>Predaje dokumente na štampu; stvarna štampa ide posle potvrde operacije, pa pokvaren štampač ne zaustavlja rad. Vraća koliko ih je poslato.</summary>
    public int Print(IEnumerable<Document> documents) => documents.Where(d => d.AttachmentId is null).ToList().Count(d => _outbound.Print(d) > 0);
}

/// <summary>
/// Izlazne poruke prema ERP-u. Poruka se u okviru poslovne operacije samo zapisuje; šalje je pozadinski takt
/// tek kada je operacija potvrđena, pa ERP nikada ne dobija poruku o nečemu što je u bazi poništeno.
/// Neuspelo slanje se ponavlja sa sve većim razmakom. Isporuka je "bar jednom", zato svaka poruka nosi svoj ključ.
/// </summary>
public class ErpOutbox
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IErpGateway _erp;
    private readonly OutboundService _outbound;
    public ErpOutbox(ITmsStore store, Journal journal, IErpGateway erp, OutboundService outbound) { _store = store; _journal = journal; _erp = erp; _outbound = outbound; }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public Task<ErpPosting> PostAsync(string kind, Shipment? s, object payload, CancellationToken ct = default)
    {
        var posting = _store.Add(new ErpPosting { Kind = kind, ShipmentId = s?.Id, Payload = JsonSerializer.Serialize(payload, Json), CreatedUtc = _journal.Now, NextAttemptUtc = _journal.Now });
        _journal.Write(LogCategory.Erp, $"ERP: poruka '{kind}' je pripremljena za slanje.", s?.Id);
        return Task.FromResult(posting);
    }

    /// <summary>Operater traži ponovno slanje neuspele poruke; šalje je sledeći takt.</summary>
    public ErpPosting Retry(int id)
    {
        var p = _store.Get<ErpPosting>(id);
        if (p.Status == ErpPostingStatus.Sent) throw TmsException.Conflict("Poruka je već poslata.");
        p.Status = ErpPostingStatus.Pending; p.NextAttemptUtc = _journal.Now;
        return p;
    }

    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(600, 10 * Math.Pow(2, Math.Max(0, attempts - 1))));

    /// <summary>Šalje poruke kojima je došlo vreme. Vraća broj poslatih.</summary>
    public async Task<int> SendPendingAsync(CancellationToken ct = default)
    {
        var now = _journal.Now;
        var due = _store.Set<ErpPosting>().Where(p => p.Status != ErpPostingStatus.Sent && p.NextAttemptUtc <= now).OrderBy(p => p.Id).Take(20).ToList();
        var sent = 0;
        foreach (var p in due)
        {
            p.Attempts++;
            ErpResult result;
            try { result = await _erp.SendAsync(p.Kind, p.Payload, $"TMS-{p.Id}", ct); }
            catch (Exception ex) { result = new ErpResult(false, ex.Message); }
            if (result.Success) { p.Status = ErpPostingStatus.Sent; p.SentUtc = _journal.Now; p.Error = null; sent++; }
            else { p.Status = ErpPostingStatus.Failed; p.Error = result.Error; p.NextAttemptUtc = _journal.Now + Backoff(p.Attempts); }
            _journal.Write(LogCategory.Erp, result.Success ? $"ERP: poslato '{p.Kind}'." : $"ERP: slanje '{p.Kind}' nije uspelo ({p.Attempts}. pokušaj): {result.Error}", p.ShipmentId);
            if (p.Attempts == 3 && !result.Success) _outbound.Internal(NotificationKind.ErpFailed, $"ERP ne prima poruke ({p.Kind})", new[] { $"Poruka '{p.Kind}' za ERP nije poslata ni iz trećeg pokušaja.", $"Greška: {result.Error}" }, new { posting = p.Id, kind = p.Kind, error = result.Error }, $"erp-{p.Id}");
        }
        return sent;
    }
}
