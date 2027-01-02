using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Otisci i nasumične oznake za strane bez prijave.</summary>
public static class DriverSecrets
{
    /// <summary>32 nasumična bajta; ide u deo adrese posle '#', koji pregledač ne šalje serveru.</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

public enum SealState { Valid, Changed, Withdrawn, Unknown }

/// <summary>
/// Pečat za proveru: QR kod na dokumentu i otisak njegovog sadržaja. Proverava se zapis u servisu, a ne papir u ruci.
/// Ovo nije elektronski potpis ni pečat u smislu propisa.
/// </summary>
public static class DocumentSeals
{
    public static string Url(string root, string page, string secret) => $"{root.TrimEnd('/')}/{page}#{secret}";

    /// <summary>Dodaje QR kod na tek napravljen dokument. Bez javne adrese u podešavanjima dokument ostaje kakav je i bio.</summary>
    public static Document Stamp(ITmsStore store, Document d, Func<string, string> translate)
    {
        if (d.Type == DocumentType.LoadingPlan || d.ShipmentId == 0 || store.Set<DriverAppSettings>().OrderBy(x => x.Id).FirstOrDefault()?.PublicUrl is not { Length: > 0 } root) return d;
        var code = DriverSecrets.NewToken()[..22]; var (size, path) = QrCode.Svg(Url(root, "provera", code));
        const string end = "</article>"; var at = d.Html.LastIndexOf(end, StringComparison.Ordinal); if (at < 0) return d;
        d.Html = d.Html[..at] + $"<svg class=\"qr\" width=\"110\" height=\"110\" viewBox=\"0 0 {size} {size}\"><path d=\"{path}\"/></svg><p class=\"foot\">{System.Net.WebUtility.HtmlEncode(translate("Provera dokumenta: skenirajte kod. Kod nije elektronski potpis."))}</p>" + d.Html[at..];
        store.Add(new DocumentSeal { Code = code, DocumentId = d.Id, ShipmentId = d.ShipmentId, ContentHash = DriverSecrets.Hash(d.Html), IssuedUtc = d.CreatedUtc });
        return d;
    }

    /// <summary>Samo stanje: bez broja, robe, vozila i imena.</summary>
    public static SealState Check(ITmsStore store, string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || store.Set<DocumentSeal>().FirstOrDefault(s => s.Code == code) is not { } seal) return SealState.Unknown;
        if (store.Find<Document>(seal.DocumentId) is not { } d) return SealState.Withdrawn;
        return DriverSecrets.Hash(d.Html) == seal.ContentHash ? SealState.Valid : SealState.Changed;
    }
}

// ---------- Neutralan izvoz podataka o prevozu ----------
public record TransportParty(string Role, string? Name, string? Code, string? Address);
public record TransportGoods(int Line, int Compartment, string? Product, string? ProductCode, decimal OrderedL15, decimal LoadedL15, decimal? LoadedMassKg, string? Consignee, string? DeliveryAddress, string? OrderNumber);
public record TransportDocument(string Type, string Title, DateTime IssuedUtc, string? Sha256, IReadOnlyList<TransportSignature> Signatures);
public record TransportSignature(DateTime AtUtc, string ContentSha256, bool MatchesCurrentContent, string Kind);
public record TransportRecord(string Format, string Version, string Notice, DateTime CreatedUtc, string ShipmentNumber, string? ExternalNumber, string Status, IReadOnlyList<TransportParty> Parties, IReadOnlyList<string> Vehicles, string? Driver,
    DateTime? LoadedUtc, IReadOnlyList<TransportGoods> Goods, IReadOnlyList<TransportDocument> Documents, IReadOnlyList<string> Missing);

/// <summary>Podaci o jednoj otpremi u običnom JSON-u. Osnova za kasnije povezivanje (eFTI, eCMR); nije usklađen ni sa jednim propisom ni šemom.</summary>
public class TransportExport
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly TerminalService _terminal;
    public TransportExport(ITmsStore store, Journal journal, Directory dir, TerminalService terminal) { _store = store; _journal = journal; _dir = dir; _terminal = terminal; }
    public TransportRecord Build(int shipmentId)
    {
        var s = _store.Get<Shipment>(shipmentId); var t = _terminal.Current(); if (s.Type is not (ShipmentType.TruckLoading or ShipmentType.RailLoading)) throw new TmsException("Podaci o prevozu se izvoze samo za otpremu.");
        var carrier = _store.Find<Company>(s.CarrierId); var goods = new List<TransportGoods>(); var missing = new List<string>();
        foreach (var x in s.Originals().OrderBy(x => x.Number))
        {
            var order = _store.Find<Order>(x.OrderId); var p = _store.Find<Product>(x.ProductId);
            goods.Add(new(x.Number, x.CompartmentNo, p?.Name, p?.Code, x.OrderedQuantity, x.LoadedQuantity, x.LoadedMassKg > 0 ? x.LoadedMassKg : null, _store.Find<Company>(order?.ReceiverId ?? x.PartnerId)?.Name, order?.DeliveryAddress, order?.ExternalId));
        }
        if (string.IsNullOrWhiteSpace(t.Address)) missing.Add("goodsLoadingAddress"); if (carrier is null) missing.Add("carrier"); if (s.DriverId is null) missing.Add("driver"); if (goods.Any(g => string.IsNullOrWhiteSpace(g.DeliveryAddress))) missing.Add("deliveryAddress"); if (goods.Any(g => g.LoadedMassKg is null)) missing.Add("loadedMassKg");
        missing.Add("dangerousGoodsClassification");      // servis ne čuva UN broj i razred, pa se to uvek navodi kao nepoznato
        var signatures = _store.Set<DocumentSignature>().Where(x => x.ShipmentId == s.Id).ToList();
        var documents = _store.Set<Document>().Where(d => d.ShipmentId == s.Id && d.Type != DocumentType.LoadingPlan).OrderBy(d => d.Id).ToList().Select(d =>
        {
            var hash = d.AttachmentId is null ? DriverSecrets.Hash(d.Html) : null;
            return new TransportDocument(d.Type.ToString(), d.Title, d.CreatedUtc, hash, signatures.Where(x => x.DocumentId == d.Id).Select(x => new TransportSignature(x.AtUtc, x.ContentHash, x.ContentHash == hash, "drawn-on-screen")).ToList());
        }).ToList();
        var loaded = _store.Set<Transaction>().Where(x => x.ShipmentId == s.Id && !x.Reversed).Select(x => (DateTime?)x.EndedUtc).ToList().Max();
        return new("tms-transport-data", "1", "Neutral data export. Not certified against and not claimed to comply with eFTI, eCMR or any other scheme.", _journal.Now, s.Number, s.ExternalId, s.Status.ToString(),
            new[] { new TransportParty("loadingTerminal", t.Name, t.ExciseNumber, t.Address), new TransportParty("carrier", carrier?.Name, carrier?.ExternalId, null) }, s.ConsistId is null ? _dir.UnitsOf(s.VehicleId).Select(u => u.RegistrationNumber).ToList() : new List<string> { _dir.Registration(s) },
            _store.Find<Person>(s.DriverId)?.FullName, loaded, goods, documents, missing);
    }
}
