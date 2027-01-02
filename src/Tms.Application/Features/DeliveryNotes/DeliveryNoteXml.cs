using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Otpremnica pročitana iz XML-a sa portala.</summary>
public record DeliveryNoteRead(string Number, DateOnly IssuedOn, DeliveryPartyData Sender, DeliveryPartyData Receiver, DeliveryPartyData? Carrier, DeliveryPlace From, DeliveryPlace To, DeliveryTransport Transport, string? Vehicle, string? DriverFirstName, string? DriverLastName, string? OrderReference, string? Note, DateTime? StartUtc, DateTime? EndUtc, List<DeliveryNoteLine> Lines, string? Hazard);
public record DeliveryReceiptRead(string Number, string DespatchNumber, string? Note, DateOnly IssuedOn, List<DeliveryNoteLine> Lines);

/// <summary>
/// Poruke portala eOtpremnica (UBL 2.1), po javnom „Tehničkom uputstvu“ 1.6.0 i zvaničnim primerima. Redosled elemenata je deo formata.
/// Ovde se samo pravi i čita tekst; da li se išta šalje odlučuje <see cref="IDeliveryNoteGateway"/>.
/// </summary>
public static class DeliveryNoteXml
{
    private const string Ubl = "urn:oasis:names:specification:ubl:schema:xsd:";
    private static readonly XNamespace Cbc = Ubl + "CommonBasicComponents-2", Cac = Ubl + "CommonAggregateComponents-2", Cec = Ubl + "CommonExtensionComponents-2", Sbt = "http://mfin.gov.rs/srbdt/srbdtext";
    private static readonly XNamespace Despatch = Ubl + "DespatchAdvice-2", Receipt = Ubl + "ReceiptAdvice-2", Response = Ubl + "ApplicationResponse-2";

    private static XElement? B(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : new XElement(Cbc + name, value.Trim());
    private static XElement A(string name, params object?[] content) => new(Cac + name, content);
    /// <summary>Grupa koja se izostavlja kada je prazna: prazni elementi na portalu prave grešku.</summary>
    private static XElement? Some(string name, params object?[] content) => content.Any(c => c is not null) ? A(name, content) : null;
    private static XElement Endpoint(DeliveryPartyData p) => new(Cbc + "EndpointID", new XAttribute("schemeID", "9948"), p.TaxId ?? "");
    private static XElement? Public(DeliveryPartyData p) => string.IsNullOrEmpty(p.PublicSectorId) ? null : A("PartyIdentification", B("ID", "JBKJS:" + p.PublicSectorId));
    private static string N(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Time(DateTimeOffset t) => t.ToString("HH:mm:sszzz", CultureInfo.InvariantCulture);
    private static string Day(DateTimeOffset t) => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object?[] Party(DeliveryPartyData p) => new object?[]
    {
        Endpoint(p), Public(p), A("PartyName", B("Name", p.Name)), Address("PostalAddress", p.Street, p.City, p.PostalCode, p.Country, null),
        A("PartyTaxScheme", B("CompanyID", "RS" + p.TaxId), A("TaxScheme", B("ID", "VAT"))), A("PartyLegalEntity", B("RegistrationName", p.Name), B("CompanyID", p.RegistrationNumber)), Some("Contact", B("Telephone", p.Phone), B("ElectronicMail", p.Email))
    };
    private static XElement Address(string name, string? street, string? city, string? zone, string country, string? line) =>
        A(name, B("StreetName", street), B("CityName", city), B("PostalZone", zone), Some("AddressLine", B("Line", line)), A("Country", B("IdentificationCode", country)));
    private static XElement Extensions(params object?[] content) => new(Cec + "UBLExtensions", new XElement(Cec + "UBLExtension", new XElement(Cec + "ExtensionContent", new XElement(Sbt + "SrbDtExt", content))));
    private static XElement Method(DeliveryTransport t) => new(Sbt + "ShipmentMethod", new XElement(Cbc + "ShipmentMethodType", ((int)t).ToString(CultureInfo.InvariantCulture)));
    /// <summary>
    /// Opasna roba se navodi za celu otpremnicu. Nazivi polja su iz zvaničnog primera uz uputstvo; kod tunela nije opisan i ne šalje se.
    /// Kada ima više vrsta opasne robe, uz ostala polja u komentaru stoji UN broj na koji se odnose.
    /// </summary>
    private static XElement? Hazardous(DeliveryNote n)
    {
        var goods = n.Lines.Where(l => l.Hazard is { Hazardous: true }).Select(l => l.Hazard!).DistinctBy(h => (h.UnNumber, h.ShippingName, h.HazardClass, h.PackingGroup, h.HazardNumber)).ToList(); if (goods.Count == 0) return null;
        XElement? Field(string name, string? value, string? comment) => string.IsNullOrWhiteSpace(value) || value == "-" ? null : A("AdditionalHazardousProperty", B("Name", name), B("Value", value), B("Comment", comment));
        return new(Sbt + "HazardousGoods", A("Hazardous", B("IsHazardous", "1")), goods.Select(h =>
        {
            var un = $"UN{h.UnNumber}"; var which = goods.Count > 1 ? un : null;
            return new[] { string.IsNullOrWhiteSpace(h.UnNumber) ? null : Field("UN broj", un, h.ShippingName), Field("Klasa opasnosti", h.HazardClass, which), Field("Pakovanje – grupa opasnosti", h.PackingGroup, which), Field("Identifikacioni broj opasne materije", h.HazardNumber, which) };
        }));
    }
    private static string? ReadHazardous(XElement e)
    {
        var h = e.Descendants(Sbt + "HazardousGoods").FirstOrDefault(); var fields = h is null ? new() : h.Elements(Cac + "AdditionalHazardousProperty").Select(p => $"{V(p, "Name")}: {V(p, "Value")}{(V(p, "Comment") is { } c ? $" ({c})" : "")}").ToList();
        return fields.Count > 0 ? Cut(string.Join("; ", fields), 2000) : V(h, "Hazardous", "IsHazardous") == "1" ? "1" : null;
    }
    private static string Text(XElement root)
    {
        root.Add(new XAttribute(XNamespace.Xmlns + "cec", Cec), new XAttribute(XNamespace.Xmlns + "cac", Cac), new XAttribute(XNamespace.Xmlns + "cbc", Cbc), new XAttribute(XNamespace.Xmlns + "sbt", Sbt));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root.ToString();
    }
    /// <summary>Interna otpremnica je ona u kojoj su pošiljalac i primalac ista firma.</summary>
    private static string Type(DeliveryNote n) => n.Sender.TaxId == n.Receiver.TaxId ? "Int" : "Ext";
    private static XElement Item(DeliveryNoteLine l) => A("Item", B("Name", l.Name), A("SellersItemIdentification", B("ID", l.Code)),
        l.Excise ? Property("AKCIZE.KATEGORIJA", "NAFTA") : null, l.Excise ? Property("AKCIZE.NAFTA.GUSTINA", N(l.Density15 ?? 0)) : null);
    private static XElement Property(string name, string value) => A("AdditionalItemProperty", B("Name", name), B("Value", value));
    private static XElement Quantity(string name, decimal v) => new(Cbc + name, new XAttribute("unitCode", "LTR"), N(v));
    private static XElement Stage(DeliveryNote n) => A("ShipmentStage", B("ID", "1"), n.Carrier is null ? null : A("CarrierParty", Party(n.Carrier)), A("TransportMeans", A("RoadTransport", B("LicensePlateID", n.Vehicle))),
        Some("LoadingPortLocation", B("Description", Where(n.From))), Some("UnloadingPortLocation", B("Description", Where(n.To))), Some("DriverPerson", B("FirstName", n.DriverFirstName), B("FamilyName", n.DriverLastName)));
    private static string? Where(DeliveryPlace p) => string.IsNullOrWhiteSpace(p.City) ? null : string.IsNullOrWhiteSpace(p.Street) ? p.City : $"{p.City}, {p.Street}";

    public static string Note(DeliveryNote n, DateOnly today, DateTimeOffset start, DateTimeOffset end)
    {
        var mass = n.Lines.Sum(l => l.MassKg);
        return Text(new XElement(Despatch + "DespatchAdvice",
            Extensions(Method(n.Transport), string.IsNullOrWhiteSpace(n.PaperNumber) ? null : new XElement(Sbt + "OfflineZinNumber", B("ID", n.PaperNumber)), Hazardous(n)),
            B("CustomizationID", "urn:fdc:mfin.gov.rs:logistics:trns:despatch_advice:1:2025.12"), B("ProfileID", "urn:fdc:peppol.eu:logistics:bis:despatch_advice_only:1"), B("ID", n.Number), B("IssueDate", Day(today)), B("DespatchAdviceTypeCode", Type(n)), B("Note", n.Remark),
            Some("OrderReference", B("ID", n.OrderReference)), A("DespatchSupplierParty", A("Party", Party(n.Sender))), A("DeliveryCustomerParty", A("Party", Party(n.Receiver))),
            A("Shipment", B("ID", "1"), mass > 0 ? new XElement(Cbc + "GrossWeightMeasure", new XAttribute("unitCode", "KGM"), N(mass)) : null, new XElement(Cbc + "GrossVolumeMeasure", new XAttribute("unitCode", "LTR"), N(n.Lines.Sum(l => l.Quantity))), Stage(n),
                A("Delivery", Address("DeliveryAddress", n.To.Street, n.To.City, n.To.PostalCode, n.To.Country, n.To.Note), A("EstimatedDeliveryPeriod", B("EndDate", Day(end)), B("EndTime", Time(end))),
                    A("Despatch", B("ActualDespatchDate", Day(start)), B("ActualDespatchTime", Time(start)), Address("DespatchAddress", n.From.Street, n.From.City, n.From.PostalCode, n.From.Country, n.From.Note)))),
            n.Lines.Select((l, i) => A("DespatchLine", B("ID", (i + 1).ToString(CultureInfo.InvariantCulture)), Quantity("DeliveredQuantity", l.Quantity), A("OrderLineReference", B("LineID", "N/A")), Item(l)))));
    }

    public static string ReceiptOf(DeliveryNote n, string number, DateOnly today, DateTimeOffset arrived, string note) => Text(new XElement(Receipt + "ReceiptAdvice", new XAttribute(XNamespace.Xmlns + "ubl", Receipt), Extensions(Method(n.Transport)),
        B("CustomizationID", "urn:fdc:mfin.gov.rs:logistics:trns:receipt_advice:1:2025.12"), B("ProfileID", "urn:fdc:peppol.eu:logistics:bis:despatch_advice_w_receipt_advice:1"), B("ID", number), B("IssueDate", Day(today)), B("ReceiptAdviceTypeCode", Type(n)), B("Note", note),
        Some("OrderReference", B("ID", n.OrderReference)), A("DespatchDocumentReference", B("ID", n.Number), B("IssueDate", Day(n.IssuedOn ?? today)), A("IssuerParty", Endpoint(n.Sender), Public(n.Sender))),
        A("DeliveryCustomerParty", A("Party", Party(n.Receiver))), A("DespatchSupplierParty", A("Party", Party(n.Sender))),
        A("Shipment", B("ID", "1"), Stage(n), A("Delivery", B("ActualDeliveryDate", Day(arrived)), B("ActualDeliveryTime", Time(arrived)), Address("DeliveryAddress", n.To.Street, n.To.City, n.To.PostalCode, n.To.Country, n.To.Note), A("Despatch", Address("DespatchAddress", n.From.Street, n.From.City, n.From.PostalCode, n.From.Country, n.From.Note)))),
        n.Lines.Select((l, i) => A("ReceiptLine", B("ID", (i + 1).ToString(CultureInfo.InvariantCulture)), B("Note", l.Remark), Quantity("ReceivedQuantity", l.Received ?? 0), Quantity("RejectedQuantity", l.Rejected ?? 0), A("OrderLineReference", B("LineID", "N/A")), A("DespatchLineReference", B("LineID", l.Number.ToString(CultureInfo.InvariantCulture))), Item(l)))));

    /// <summary>Poruka o promeni: storno, početak prevoza, fizički prijem i odgovor na prijemnicu. Broj je jedinstven, pa nosi i redni broj pokušaja.</summary>
    public static string Change(DeliveryNote n, DeliveryMessageKind kind, int attempt, DateOnly today, string? note, DateTimeOffset at)
    {
        var (code, prefix) = kind switch { DeliveryMessageKind.Cancel => (1, "CANC"), DeliveryMessageKind.ReceiptAccepted => (3, "ACC"), DeliveryMessageKind.ReceiptRejected => (4, "REJ"), DeliveryMessageKind.PhysicalReceipt => (6, "FIZ"), DeliveryMessageKind.TransportStart => (7, "START"), _ => throw new ArgumentOutOfRangeException(nameof(kind)) };
        var ours = n.Outgoing ? n.Sender : n.Receiver; var theirs = n.Outgoing ? n.Receiver : n.Sender; var answer = kind is DeliveryMessageKind.ReceiptAccepted or DeliveryMessageKind.ReceiptRejected;
        return Text(new XElement(Response + "ApplicationResponse", kind == DeliveryMessageKind.TransportStart ? Extensions(new XElement(Sbt + "TransportationStart", B("StartDate", Day(at)), B("StartTime", Time(at)))) : null,
            B("CustomizationID", "urn:fdc:mfin.gov.rs:logistics:trns:application_response:1:2025.12"), B("ProfileID", "application:response"), B("ID", $"{prefix}-{n.Number}{(attempt > 1 ? $"-{attempt}" : "")}"), B("IssueDate", Day(today)), B("Note", note),
            A("SenderParty", Endpoint(ours), Public(ours)), A("ReceiverParty", Endpoint(theirs), Public(theirs)),
            A("DocumentResponse", A("Response", B("ResponseCode", code.ToString(CultureInfo.InvariantCulture))), A("DocumentReference", B("ID", answer ? n.ReceiptNumber : n.Number), B("IssueDate", Day((answer ? n.ReceiptIssuedOn : n.IssuedOn) ?? today)), A("IssuerParty", Endpoint(answer ? n.Receiver : n.Sender), Public(answer ? n.Receiver : n.Sender))))));
    }

    // ----- Čitanje. Elementi se traže po imenu; šta nedostaje ostaje prazno, a broj i datum su obavezni. -----
    private static XElement Load(string xml, string root)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 20_000_000 });
            var e = XDocument.Load(reader).Root!; if (e.Name.LocalName == root) return e;
        }
        catch (XmlException) { }
        throw new TmsException("Dokument sa portala nije u očekivanom obliku.");
    }
    private static XElement? At(XElement? e, params string[] path) { foreach (var p in path) e = e?.Elements().FirstOrDefault(x => x.Name.LocalName == p); return e; }
    private static string? V(XElement? e, params string[] path) { var s = At(e, path)?.Value.Trim(); return string.IsNullOrEmpty(s) ? null : s; }
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
    private static DateOnly Date(XElement e) => DateOnly.TryParseExact(V(e, "IssueDate") is { Length: >= 10 } s ? s[..10] : "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new TmsException("Dokument sa portala nije u očekivanom obliku.");
    private static string Id(XElement e) => V(e, "ID") is { } id ? Cut(id, 500) : throw new TmsException("Dokument sa portala nije u očekivanom obliku.");
    private static decimal? D(XElement? e, string name) => decimal.TryParse(V(e, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static DateTime? Moment(string? day, string? time) => day is null ? null : DateTimeOffset.TryParse($"{day}T{time ?? "00:00:00"}", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;
    private static DeliveryPartyData? ReadParty(XElement? p) => p is null ? null : new()
    {
        Name = V(p, "PartyLegalEntity", "RegistrationName") ?? V(p, "PartyName", "Name") ?? "", TaxId = V(p, "EndpointID"), RegistrationNumber = V(p, "PartyLegalEntity", "CompanyID"), PublicSectorId = V(p, "PartyIdentification", "ID")?.Replace("JBKJS:", ""),
        Street = V(p, "PostalAddress", "StreetName"), City = V(p, "PostalAddress", "CityName"), PostalCode = V(p, "PostalAddress", "PostalZone"), Country = V(p, "PostalAddress", "Country", "IdentificationCode") ?? "RS", Phone = V(p, "Contact", "Telephone"), Email = V(p, "Contact", "ElectronicMail")
    };
    private static DeliveryPlace Place(XElement? a) => new() { Street = V(a, "StreetName"), City = V(a, "CityName"), PostalCode = V(a, "PostalZone"), Country = V(a, "Country", "IdentificationCode") ?? "RS", Note = V(a, "AddressLine", "Line") };
    private static decimal Litres(XElement line, string name) { var v = D(line, name) ?? 0; return At(line, name)?.Attribute("unitCode")?.Value switch { "MTQ" => v * 1000, "HLT" => v * 100, _ => v }; }
    private static List<DeliveryNoteLine> Lines(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name).Select((l, i) =>
    {
        var item = At(l, "Item"); string? Prop(string key) => item?.Elements().Where(x => x.Name.LocalName == "AdditionalItemProperty").FirstOrDefault(x => V(x, "Name") == key) is { } p ? V(p, "Value") : null; var receipt = name == "ReceiptLine";
        return new DeliveryNoteLine
        {
            Number = int.TryParse(receipt ? V(l, "DespatchLineReference", "LineID") ?? V(l, "ID") : V(l, "ID"), out var n) ? n : i + 1, Name = V(item, "Name") ?? V(item, "Description") ?? "", Code = V(item, "SellersItemIdentification", "ID"),
            Quantity = receipt ? 0 : Litres(l, "DeliveredQuantity"), Received = receipt ? Litres(l, "ReceivedQuantity") : null, Rejected = receipt ? Litres(l, "RejectedQuantity") : null, Remark = V(l, "Note"),
            Excise = Prop("AKCIZE.KATEGORIJA") is not null, Density15 = decimal.TryParse(Prop("AKCIZE.NAFTA.GUSTINA"), NumberStyles.Number, CultureInfo.InvariantCulture, out var g) ? g : null
        };
    }).ToList();

    public static DeliveryNoteRead ReadNote(string xml)
    {
        var e = Load(xml, "DespatchAdvice"); var s = At(e, "Shipment"); var stage = At(s, "ShipmentStage"); var d = At(s, "Delivery"); var go = At(d, "Despatch"); var method = e.Descendants(Cbc + "ShipmentMethodType").FirstOrDefault()?.Value.Trim();
        return new(Id(e), Date(e), ReadParty(At(e, "DespatchSupplierParty", "Party")) ?? new(), ReadParty(At(e, "DeliveryCustomerParty", "Party")) ?? new(), ReadParty(At(stage, "CarrierParty")), Place(At(go, "DespatchAddress")), Place(At(d, "DeliveryAddress")),
            int.TryParse(method, out var m) && m is >= 1 and <= 5 ? (DeliveryTransport)m : DeliveryTransport.Carrier, V(stage, "TransportMeans", "RoadTransport", "LicensePlateID"), V(stage, "DriverPerson", "FirstName"), V(stage, "DriverPerson", "FamilyName"), V(e, "OrderReference", "ID"), V(e, "Note") is { } note ? Cut(note, 2000) : null,
            Moment(V(go, "ActualDespatchDate"), V(go, "ActualDespatchTime")), Moment(V(d, "EstimatedDeliveryPeriod", "EndDate"), V(d, "EstimatedDeliveryPeriod", "EndTime")), Lines(e, "DespatchLine"), ReadHazardous(e));
    }
    public static DeliveryReceiptRead ReadReceipt(string xml)
    {
        var e = Load(xml, "ReceiptAdvice"); var notes = string.Join(" ", e.Elements(Cbc + "Note").Select(x => x.Value.Trim()).Where(x => x.Length > 0));
        return new(Id(e), V(e, "DespatchDocumentReference", "ID") ?? "", notes.Length == 0 ? null : Cut(notes, 2000), Date(e), Lines(e, "ReceiptLine"));
    }
    /// <summary>Vrsta poruke i broj dokumenta na koji se odnosi; čita je simulacija.</summary>
    public static (string Root, string Number, int? Code) Head(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }); var e = XDocument.Load(reader).Root!; var r = At(e, "DocumentResponse");
        return (e.Name.LocalName, (r is null ? e.Name.LocalName == "ReceiptAdvice" ? V(e, "DespatchDocumentReference", "ID") : V(e, "ID") : V(r, "DocumentReference", "ID")) ?? "", int.TryParse(V(r, "Response", "ResponseCode"), out var c) ? c : null);
    }
}

/// <summary>EMCS poruke IE815 i IE818 po javno objavljenoj šemi DDNEA (XSD 3.23). Nacionalni sistem može tražiti svoje zaglavlje; slanje nije napisano.</summary>
public static class EmcsXml
{
    private const string Urn = "urn:publicid:-:EC:DGTAXUD:EMCS:PHASE4:", V = ":V3.23";
    public static string Write(EmcsDraft d, DateTimeOffset prepared, DateTimeOffset? dispatch)
    {
        XNamespace ie = Urn + d.Kind.ToString().ToUpperInvariant() + V, tms = Urn + "TMS" + V;
        static string N(decimal v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        XElement? E(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : new(ie + name, value.Trim());
        XElement Lang(string name, params object?[] content) => new(ie + name, new XAttribute("language", d.Language), content);
        object?[] Trader(EmcsTrader t, string id) => new object?[] { E(id, t.ExciseNumber), E("TraderName", t.Name), E("StreetName", t.Street), E("Postcode", t.PostalCode), E("City", t.City) };
        var national = "NDEA." + d.SenderCountry;
        var header = new XElement(ie + "Header", new XElement(tms + "MessageSender", national), new XElement(tms + "MessageRecipient", national), new XElement(tms + "DateOfPreparation", prepared.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), new XElement(tms + "TimeOfPreparation", prepared.ToString("HH:mm:ss", CultureInfo.InvariantCulture)), new XElement(tms + "MessageIdentifier", $"TMS-{d.Reference}-{prepared:yyyyMMddHHmmss}"));
        var body = d.Kind == EmcsKind.Ie815
            ? new XElement(ie + "SubmittedDraftOfEADESAD", new XElement(ie + "Attributes", E("SubmissionMessageType", "1")), Lang("ConsigneeTrader", Trader(d.Consignee, "Traderid")), Lang("ConsignorTrader", Trader(d.Consignor, "TraderExciseNumber")),
                d.DispatchWarehouse is null ? null : new XElement(ie + "PlaceOfDispatchTrader", E("ReferenceOfTaxWarehouse", d.DispatchWarehouse)), new XElement(ie + "CompetentAuthorityDispatchOffice", E("ReferenceNumber", d.DispatchOffice)),
                new XElement(ie + "HeaderEadEsad", E("DestinationTypeCode", d.DestinationType), E("JourneyTime", d.JourneyTime), E("TransportArrangement", d.TransportArrangement)), new XElement(ie + "TransportMode", E("TransportModeCode", d.TransportMode)), new XElement(ie + "MovementGuarantee", E("GuarantorTypeCode", d.GuarantorType)),
                new XElement(ie + "BodyEadEsad", E("BodyRecordUniqueReference", "1"), E("ExciseProductCode", d.ExciseProductCode), E("CnCode", d.CnCode), E("Quantity", N(d.Quantity, "0.###")), E("GrossMass", N(d.GrossMassKg, "0.######")), E("NetMass", N(d.NetMassKg, "0.######")), d.Density15 is { } density ? E("Density", N(density, "0.##")) : null,
                    string.IsNullOrWhiteSpace(d.Goods) ? null : Lang("CommercialDescription", d.Goods), new XElement(ie + "Package", E("KindOfPackages", d.PackageKind))),
                new XElement(ie + "EadEsadDraft", E("LocalReferenceNumber", d.Reference), E("InvoiceNumber", d.InvoiceNumber), E("OriginTypeCode", d.OriginType), E("DateOfDispatch", dispatch?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), E("TimeOfDispatch", dispatch?.ToString("HH:mm:ss", CultureInfo.InvariantCulture))),
                new XElement(ie + "TransportDetails", E("TransportUnitCode", d.TransportUnit), E("IdentityOfTransportUnits", d.Vehicle)))
            : new XElement(ie + "AcceptedOrRejectedReportOfReceiptExport", new XElement(ie + "Attributes"), Lang("ConsigneeTrader", Trader(d.Consignee, "Traderid")), new XElement(ie + "ExciseMovement", E("AdministrativeReferenceCode", d.Arc), E("SequenceNumber", d.Sequence.ToString(CultureInfo.InvariantCulture))),
                d.DestinationOffice is null ? null : new XElement(ie + "DestinationOffice", E("ReferenceNumber", d.DestinationOffice)), new XElement(ie + "ReportOfReceiptExport", E("DateOfArrivalOfExciseProducts", d.ArrivedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), E("GlobalConclusionOfReceipt", d.Conclusion.ToString(CultureInfo.InvariantCulture))),
                new XElement(ie + "BodyReportOfReceiptExport", E("BodyRecordUniqueReference", "1"), d.Received is { } r && r != d.Quantity ? new object?[] { E("IndicatorOfShortageOrExcess", r < d.Quantity ? "S" : "E"), E("ObservedShortageOrExcess", N(Math.Abs(d.Quantity - r), "0.###")) } : null, E("ExciseProductCode", d.ExciseProductCode), d.Refused > 0 ? E("RefusedQuantity", N(d.Refused.Value, "0.###")) : null,
                    string.IsNullOrWhiteSpace(d.ReasonCode) ? null : new XElement(ie + "UnsatisfactoryReason", E("UnsatisfactoryReasonCode", d.ReasonCode), string.IsNullOrWhiteSpace(d.ReasonText) ? null : Lang("ComplementaryInformation", d.ReasonText))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + new XElement(ie + d.Kind.ToString().ToUpperInvariant(), new XAttribute(XNamespace.Xmlns + "ie", ie), new XAttribute(XNamespace.Xmlns + "tms", tms), header, new XElement(ie + "Body", body));
    }
}
