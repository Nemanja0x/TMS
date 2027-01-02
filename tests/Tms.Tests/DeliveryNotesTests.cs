using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure.Production;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Elektronske otpremnice i EMCS poruke (docs/otpremnice.md). Portal je ovde uvek izmišljen.</summary>
public class DeliveryNotesTests
{
    private static Shipment Truck(TestWorld w) => w.Store.Set<Shipment>().OrderBy(s => s.Id).First(s => s.Type == ShipmentType.TruckLoading && s.Status == ShipmentStatus.Created && s.DriverId != null);
    private static async Task Load(TestWorld w, Shipment s)
    {
        foreach (var x in s.Loadable().ToList()) await w.Get<LoadingService>().ManualAsync(s.Id, x.Number, w.Store.Set<Arm>().First(a => a.ProductId == x.ProductId).Id, new ManualQuantity(x.OrderedQuantity, x.OrderedQuantity, x.OrderedQuantity * 0.835m, 835, 15, true));
        Equal(ShipmentStatus.Loaded, s.Status);
    }
    private static DeliveryPartyData Data(string name, int i) => new() { Name = name, TaxId = $"{900000000 + i}", RegistrationNumber = $"{90000000 + i}", Street = "Ulica 1", City = "Primer", PostalCode = "10000" };
    private static void Parties(TestWorld w, DeliveryNoteService s) { foreach (var p in s.Parties()) s.Save(new DeliveryParty { CompanyId = p.CompanyId, Version = p.Version, Data = Data(p.Data.Name, p.CompanyId ?? 0) }); }
    /// <summary>Utovaren kamion sa potpunom otpremnicom.</summary>
    private static async Task<(DeliveryNoteService Service, DeliveryNote Note, Shipment Shipment)> Ready(TestWorld w)
    {
        var s = Truck(w); await Load(w, s); var service = w.Get<DeliveryNoteService>(); var all = service.Create(s.Id); foreach (var x in all.Skip(1)) w.Store.Remove(x); var n = all[0]; Parties(w, service); Empty(DeliveryNoteRules.Gaps(n)); return (service, n, s);
    }
    private static async Task Pump(TestWorld w, int times = 3) { for (var i = 0; i < times; i++) { await w.Get<DeliveryNotePump>().RunOnceAsync(); w.Clock.Now = w.Clock.Now.AddSeconds(6); } }

    /// <summary>Portal za probu kvarova: poruku primi, a vezu prekine; ili je odbije.</summary>
    private sealed class Flaky : IDeliveryNoteGateway
    {
        public int Sent; public bool LoseAnswer, Down; public string? Refuse; public readonly List<string> Ids = new(); public readonly List<DeliveryEvent> Events = new(); public readonly Dictionary<string, string> Xml = new();
        public bool Simulated => false; public string? Problem => null; public void EnsureReady() { }
        public Task SubmitAsync(string requestId, string xml, CancellationToken ct = default) { if (Down) throw new TmsException("nema veze"); Sent++; Ids.Add(requestId); if (LoseAnswer) { LoseAnswer = false; throw new TmsException("veza je pukla"); } return Task.CompletedTask; }
        public Task<DeliveryRequestResult?> ResultAsync(string requestId, DateOnly day, CancellationToken ct = default) { if (Down) throw new TmsException("nema veze"); return Task.FromResult(!Ids.Contains(requestId) ? null : Refuse is { } code ? new DeliveryRequestResult(DeliveryRequestState.Failed, null, code, "odgovor portala") : new DeliveryRequestResult(DeliveryRequestState.Done, "P-" + Ids.IndexOf(requestId), null, null)); }
        public Task<List<DeliveryEvent>> EventsAsync(bool outgoing, DateOnly day, CancellationToken ct = default) => Down ? throw new TmsException("nema veze") : Task.FromResult(outgoing ? Events.ToList() : new());
        public Task<string> XmlAsync(bool outgoing, bool receipt, string documentId, CancellationToken ct = default) => Task.FromResult(Xml[documentId]);
        public Task<byte[]?> ViewAsync(string documentId, CancellationToken ct = default) => Task.FromResult<byte[]?>(Encoding.ASCII.GetBytes("%PDF-1.4 proba"));
    }

    [Fact(DisplayName = "otpremnica: nastaje sama iz utovara, jednom, i kaže šta nedostaje")]
    public async Task Nastanak()
    {
        using var w = new TestWorld(); var service = w.Get<DeliveryNoteService>(); var s = Truck(w); Throws<TmsException>(() => service.Create(s.Id)); await Load(w, s); service.Sweep(); Empty(w.Store.Set<DeliveryNote>());   // podrazumevano isključeno
        service.Save(new DeliveryNoteSettings { Enabled = true }); var second = w.Store.Set<Shipment>().OrderBy(x => x.Id).Where(x => x.Type == ShipmentType.TruckLoading && x.Status == ShipmentStatus.Created).First(); w.Clock.Now = w.Clock.Now.AddMinutes(1);
        foreach (var t in w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id)) t.EndedUtc = w.Now; service.Sweep(); service.Sweep();
        var notes = w.Store.Set<DeliveryNote>().Where(n => n.ShipmentId == s.Id).ToList(); NotEmpty(notes); Equal(s.Originals().Sum(x => x.LoadedQuantity), notes.Sum(n => n.Lines.Sum(l => l.Quantity))); Throws<TmsException>(() => service.Create(s.Id)); NotEqual(second.Id, 0);
        var n = notes[0]; var v = service.View(n.Id); Contains(v.Gaps, g => g.Field == "receiver" && g.Text.Contains("PIB")); Contains("send", v.Actions); var stop = Throws<TmsException>(() => service.Send(n.Id, new())); Equal(v.Gaps.Count, stop.Details.Count); Equal(835m, n.Lines[0].Density15);
        Contains(service.Attention(), a => a.Code == "delivery-incomplete" && a.Route == $"/e-otpremnice/{n.Id}"); Parties(w, service); Empty(service.View(n.Id).Gaps); Contains(service.Attention(), a => a.Code == "delivery-unsent");
    }

    [Fact(DisplayName = "otpremnica: u simulaciji prolazi ceo put i nosi oznaku probe")]
    public async Task Put()
    {
        using var w = new TestWorld(); var (service, n, _) = await Ready(w); service.Send(n.Id, new()); Equal(DeliveryNoteStatus.Sending, n.Status); Throws<TmsException>(() => service.Send(n.Id, new())); Throws<TmsException>(() => service.Cancel(n.Id, new(Note: "x")));
        await Pump(w); Equal(DeliveryNoteStatus.Sent, n.Status); True(n.Simulated); StartsWith("PROBA-", n.OfficialId); Contains(n.History, h => h.Text.Contains("Simulacija")); service.Start(n.Id, new()); await Pump(w); NotNull(n.StartedUtc);
        service.Trial(n.Id, "partial"); await Pump(w); Equal(DeliveryNoteStatus.Partial, n.Status); NotNull(n.ConfirmedUtc); True(n.Lines[0].Rejected > 0); var v = service.View(n.Id); Contains("Odbijeno je", v.Explanation!.Why); Equal(DeliveryDeadlineKind.Answer, v.Deadline!.Kind); Equal(DateOnly.FromDateTime(n.ReceiptUtc!.Value).AddDays(30), v.Deadline.DueOn);
        var steps = n.History.Count; await Pump(w); Equal(steps, n.History.Count);      // ista promena se ne obrađuje dva puta
        Throws<TmsException>(() => service.Answer(n.Id, false, new())); service.Answer(n.Id, false, new(Note: "nije tačno")); await Pump(w); Equal(DeliveryNoteStatus.Rejected, n.Status); Contains("niste prihvatili", service.View(n.Id).Explanation!.Why); Contains(service.Attention(), a => a.Code == "delivery-rejected");
    }

    [Fact(DisplayName = "ponovno slanje: izgubljen odgovor ne pravi drugu otpremnicu, a oznaka zahteva ostaje ista")]
    public async Task BezDupliranja()
    {
        var portal = new Flaky { LoseAnswer = true }; using var w = new TestWorld(s => s.AddSingleton<IDeliveryNoteGateway>(portal)); var (service, n, s) = await Ready(w); service.Send(n.Id, new()); var xml = w.Store.Set<DeliveryMessage>().Single().Xml;
        await Pump(w, 1); Equal(DeliveryNoteStatus.Sending, n.Status); Contains("veza je pukla", service.View(n.Id).Waiting); w.Clock.Now = w.Clock.Now.AddMinutes(1); await Pump(w, 1);
        Equal((DeliveryNoteStatus.Sent, "P-0", 1), (n.Status, n.OfficialId, portal.Sent)); Equal(xml, w.Store.Set<DeliveryMessage>().Single().Xml); False(n.Simulated);
        w.Clock.Now = w.Clock.Now.AddMinutes(2); await Pump(w, 1); NotNull(n.ViewAttachmentId); Contains(w.Get<AttachmentService>().For(nameof(Shipment), s.Id), a => a.FileName.StartsWith("e-otpremnica"));
        // Portal dole: čeka se i pokušava ponovo sa istom oznakom; upozorenje posle 15 minuta.
        portal.Down = true; service.Cancel(n.Id, new(Note: "pogrešan kupac")); await Pump(w, 1); var m = w.Store.Set<DeliveryMessage>().OrderBy(x => x.Id).Last(); var id = m.RequestId; w.Clock.Now = w.Clock.Now.AddMinutes(20); await Pump(w, 1); True(m.Attempts >= 2); Contains(service.Attention(), a => a.Code == "delivery-stuck"); Contains(service.Attention(), a => a.Code == "delivery-read"); Equal(DeliveryNoteStatus.Sent, n.Status);
        portal.Down = false; w.Clock.Now = w.Clock.Now.AddMinutes(20); await Pump(w, 1); w.Clock.Now = w.Clock.Now.AddMinutes(2); await Pump(w, 1); Equal(id, portal.Ids[^1]); Equal((DeliveryNoteStatus.Cancelled, 2), (n.Status, portal.Sent)); DoesNotContain(service.Attention(), a => a.Code == "delivery-read"); NotEmpty(service.Create(s.Id));
    }

    [Fact(DisplayName = "greška: pravila kažu zašto i šta da se uradi, a ispravljena otpremnica ide kao nova poruka")]
    public async Task Greska()
    {
        var portal = new Flaky { Refuse = "ReceiverCompanyStatusNotActive" }; using var w = new TestWorld(s => s.AddSingleton<IDeliveryNoteGateway>(portal)); var (service, n, _) = await Ready(w); service.Send(n.Id, new()); await Pump(w); Equal(DeliveryNoteStatus.Error, n.Status);
        var v = service.View(n.Id); Equal("Primalac nije aktivan na portalu.", v.Explanation!.Why); Contains(service.Attention(), a => a.Code == "delivery-error" && a.Level == AttentionLevel.Now && a.Text.Contains("nije aktivan")); True(new[] { "edit", "send", "paper", "cancel" }.All(v.Actions.Contains));
        portal.Refuse = null; var fix = Audit.Copy(n); fix.Vehicle = "PR 777-BB"; fix.Lines[0].Quantity = 1; service.Update(fix); Equal("PR 777-BB", n.Vehicle); NotEqual(1, n.Lines[0].Quantity);      // količina se ne menja rukom
        service.Send(n.Id, new()); await Pump(w); Equal(DeliveryNoteStatus.Sent, n.Status); Equal(2, portal.Ids.Distinct().Count()); Null(n.ErrorCode);
        // Odbijena radnja posle slanja ne ruši stanje otpremnice.
        portal.Refuse = "InvalidDespatchAdviceStatus"; service.Cancel(n.Id, new(Note: "greška")); await Pump(w); Equal((DeliveryNoteStatus.Sent, DeliveryMessageKind.Cancel), (n.Status, n.ErrorIn!.Value)); Contains("ne dozvoljava", service.View(n.Id).Explanation!.Why);
        foreach (var code in new[] { "DocumentNumberAlreadyExists", "ReceiverCompanyNotFoundByVatIdentifier", "SenderNotActiveCarrier", "XmlInvalid SHIPMENT-25", "XmlInvalid DATE-03", "XmlInvalid PARTY-16", "XmlInvalid ABC-99", "nesto novo" }) { n.ErrorCode = code; n.ErrorText = null; var e = DeliveryNoteRules.Explain(n)!; foreach (var text in new[] { e.Why, e.Advice }) NotEqual(text, MessageCatalog.Translate(text, "en")); }
        n.ErrorCode = "nesto novo"; Contains("ne prepoznaje", DeliveryNoteRules.Explain(n)!.Why);
    }

    [Fact(DisplayName = "papirna zamena: izdaje se i dok portal ne radi, ima rok i kasnije se unosi sa svojim brojem")]
    public async Task Papirna()
    {
        var portal = new Flaky { Down = true }; using var w = new TestWorld(s => s.AddSingleton<IDeliveryNoteGateway>(portal)); var (service, n, _) = await Ready(w); service.Send(n.Id, new()); await Pump(w, 1); Contains("paper", service.View(n.Id).Actions);
        Throws<TmsException>(() => service.Paper(n.Id, new("123", "nema interneta", null))); service.Paper(n.Id, new("ab 123456789", "nema interneta", null)); Equal((DeliveryNoteStatus.Paper, "AB123456789", true), (n.Status, n.PaperNumber, n.Issued));
        Equal(new DateOnly(2026, 3, 11), service.View(n.Id).Deadline!.DueOn); Contains(service.Attention(), a => a.Code == "delivery-due"); w.Clock.Now = w.Clock.Now.AddDays(3); Contains(service.Attention(), a => a.Code == "delivery-late" && a.Level == AttentionLevel.Now);
        portal.Down = false; service.Send(n.Id, new()); Contains("<sbt:OfflineZinNumber>", w.Store.Set<DeliveryMessage>().OrderBy(m => m.Id).Last().Xml); await Pump(w); Equal(DeliveryNoteStatus.Sent, n.Status); NotNull(n.PaperEnteredUtc); DoesNotContain(service.Attention(), a => a.Code == "delivery-late"); Equal(1, portal.Sent);
    }
    [Fact(DisplayName = "papirna zamena: ako je portal prvu poruku ipak primio, ne šalje se druga")]
    public async Task PapirnaPaStigla()
    {
        var portal = new Flaky { LoseAnswer = true }; using var w = new TestWorld(s => s.AddSingleton<IDeliveryNoteGateway>(portal)); var (service, n, _) = await Ready(w); service.Send(n.Id, new()); await Pump(w, 1); service.Paper(n.Id, new("AB123456789", "prekid", null));
        portal.Events.Add(new("e1", DeliveryEventKind.Created, w.Now, "P-0", n.Number, null, null, false)); w.Clock.Now = w.Clock.Now.AddMinutes(2); await Pump(w, 1); Equal((DeliveryNoteStatus.Sent, "P-0", 1), (n.Status, n.OfficialId, portal.Sent)); NotNull(n.PaperEnteredUtc);
    }

    [Fact(DisplayName = "ulazna: potvrda prijema i prijemnica sa rokovima koji se podešavaju")]
    public async Task Ulazna()
    {
        using var w = new TestWorld(); var service = w.Get<DeliveryNoteService>(); var supplier = w.Company("2002"); service.Save(new DeliveryParty { CompanyId = supplier.Id, Data = Data(supplier.Name, 7) });
        var sent = new DeliveryNote { Number = "DOB-1", Direction = TransactionDirection.Dispatch, Sender = Data(supplier.Name, 7), Receiver = Data("T", 0), Carrier = Data("Prevoz", 3), Vehicle = "AA 11", From = new() { Street = "A", City = "B" }, To = new() { Street = "C", City = "D" }, Lines = { new() { Number = 1, Name = "Dizel", Code = "D", Quantity = 10_000, Density15 = 835 }, new() { Number = 2, Name = "Benzin", Code = "B", Quantity = 5_000, Density15 = 750 } } };
        w.Get<IDeliveryNoteTrial>().Incoming(sent); await Pump(w); var n = w.Store.Set<DeliveryNote>().Single(); Equal((TransactionDirection.Receipt, DeliveryNoteStatus.Sent, supplier.Id, 2, 835m), (n.Direction, n.Status, n.PartnerId!.Value, n.Lines.Count, n.Lines[0].Density15!.Value)); Null(service.View(n.Id).Deadline);
        // Prijem počinje u petak: tri radna dana preskaču vikend.
        var s = w.Store.Add(new Shipment { Number = "P-9", Type = ShipmentType.TruckReceipt, Status = ShipmentStatus.InProgress, SupplierDocumentNumber = "DOB-1", CreatedUtc = w.Now, StartMeasurement = new TankMeasurement { AtUtc = new DateTime(2026, 3, 13, 9, 0, 0, DateTimeKind.Utc) }, Segments = { new Segment { Number = 1, PartnerId = supplier.Id, MaterialId = w.Tank("T1").MaterialId, LoadedQuantity = 9_950, OrderedQuantity = 10_000 } } });
        w.Clock.Now = new(2026, 3, 13, 10, 0, 0, TimeSpan.Zero); service.Sweep(); Equal(s.Id, n.ShipmentId); Equal(new DateOnly(2026, 3, 18), service.View(n.Id).Deadline!.DueOn); DoesNotContain(service.Attention(), a => a.Code == "delivery-due"); w.Clock.Now = w.Clock.Now.AddDays(4); Contains(service.Attention(), a => a.Code == "delivery-due");
        Throws<TmsException>(() => service.Receipt(n.Id, new())); service.Confirm(n.Id, new()); await Pump(w); Equal(DeliveryNoteStatus.Received, n.Status); Equal(DateOnly.FromDateTime(n.ConfirmedUtc!.Value).AddDays(8), service.View(n.Id).Deadline!.DueOn); service.Save(new DeliveryNoteSettings { ReceiptDays = 2 }); Equal(DateOnly.FromDateTime(n.ConfirmedUtc!.Value).AddDays(2), service.View(n.Id).Deadline!.DueOn);
        Throws<TmsException>(() => service.Receipt(n.Id, new(Lines: new() { new(1, 10_000, 0, null) }))); Throws<TmsException>(() => service.Receipt(n.Id, new(Lines: new() { new(1, 10, 20, "x"), new(2, 0, 0, null) }))); Throws<TmsException>(() => service.Receipt(n.Id, new(Lines: new() { new(1, 10_000, 100, null), new(2, 5_000, 0, null) })));
        service.Receipt(n.Id, new(Lines: new() { new(1, 9_950, 100, "voda"), new(2, 5_000, 0, null) })); var xml = w.Store.Set<DeliveryMessage>().OrderBy(m => m.Id).Last().Xml; var read = DeliveryNoteXml.ReadReceipt(xml); Equal(("DOB-1", 100m, 9_950m), (read.DespatchNumber, read.Lines[0].Rejected!.Value, read.Lines[0].Received!.Value)); await Pump(w); Equal(DeliveryNoteStatus.Partial, n.Status); Null(service.View(n.Id).Deadline);
    }
    [Fact(DisplayName = "ulazna: ručno upisana otpremnica nudi izmereno, a kasnije stigla sa portala je samo dopunjava")]
    public async Task UlaznaRucno()
    {
        using var w = new TestWorld(); var service = w.Get<DeliveryNoteService>(); var supplier = w.Company("2002"); var s = w.Store.Add(new Shipment { Number = "P-8", Type = ShipmentType.TruckReceipt, Status = ShipmentStatus.Processed, CreatedUtc = w.Now, Segments = { new Segment { Number = 1, PartnerId = supplier.Id, MaterialId = w.Tank("T1").MaterialId, LoadedQuantity = 9_900, OrderedQuantity = 10_000 } } });
        var n = service.AddIncoming(new DeliveryNote { Number = "DOB-2", ShipmentId = s.Id }); Equal(9_900, service.View(n.Id).Measured.Single().QuantityL15); Equal(10_000, n.Lines.Single().Quantity); Throws<TmsException>(() => service.AddIncoming(new DeliveryNote { Number = "DOB-2", ShipmentId = s.Id }));
        w.Get<IDeliveryNoteTrial>().Incoming(new DeliveryNote { Number = "DOB-2", Sender = Data("Drugo ime", 99), Receiver = Data("T", 0), Lines = { new() { Number = 1, Name = "Dizel", Quantity = 10_000 } } }); await Pump(w); Equal(n.Id, w.Store.Set<DeliveryNote>().Single().Id); NotNull(n.OfficialId);
        service.Confirm(n.Id, new(Manual: true)); service.Receipt(n.Id, new(Manual: true, Lines: new() { new(1, 9_900, 0, null) })); Equal(DeliveryNoteStatus.Accepted, n.Status); Contains("ručno", n.History[^1].Text); Empty(w.Store.Set<DeliveryMessage>());
    }

    [Fact(DisplayName = "izlaz vozila čeka otpremnicu samo kada je to uključeno, a odbijanje se beleži")]
    public async Task Izlaz()
    {
        using var w = new TestWorld(); var (service, n, s) = await Ready(w); var field = w.Get<FieldEventService>(); foreach (var q in w.Store.Set<QueueEntry>().Where(q => q.ShipmentId == s.Id).ToList()) w.Store.Remove(q); var entry = w.Store.Add(new QueueEntry { ShipmentId = s.Id, QueueNumber = 1, EnteredUtc = w.Now, Status = QueueStatus.Loaded });
        var vehicle = w.Store.Get<Vehicle>(s.VehicleId!.Value); var unit = w.Store.Get<TransportUnit>(vehicle.TruckId); unit.TagSerial = "TAG-OTP"; Null(service.ExitBlock(s)); service.Save(new DeliveryNoteSettings { ExitWaits = true });
        var stop = await ThrowsAsync<TmsException>(() => field.OnCardReadAsync(CardReader.ExitGate, "TAG-OTP", null)); Equal((409, true), (stop.StatusCode, stop.KeepChanges)); Equal(QueueStatus.Loaded, entry.Status); Contains(w.Store.Set<LogEntry>(), l => l.Message.Contains("nije pušteno") && l.ShipmentId == s.Id); NotEqual(stop.Message, MessageCatalog.Translate(stop.Message, "en"));
        service.Send(n.Id, new()); NotNull(service.ExitBlock(s)); await Pump(w); Null(service.ExitBlock(s)); await field.OnCardReadAsync(CardReader.ExitGate, "TAG-OTP", null); Equal(QueueStatus.Completed, entry.Status);
    }

    [Fact(DisplayName = "vagoni: nacrt nastaje, slanje se ne izmišlja, oznaka se upisuje ručno")]
    public void Vagoni()
    {
        using var w = new TestWorld(); var service = w.Get<DeliveryNoteService>(); var s = w.Store.Set<Shipment>().First(x => x.Type == ShipmentType.RailLoading); s.Status = ShipmentStatus.Loaded; foreach (var x in s.Segments) { x.LoadedQuantity = 60_000; x.LoadedMassKg = 50_000; }
        var n = service.Create(s.Id)[0]; Equal(TransportMode.Rail, n.Mode); False(string.IsNullOrEmpty(n.Vehicle)); Parties(w, service); Contains("drumski prevoz", Throws<TmsException>(() => service.Send(n.Id, new())).Message); Equal(DeliveryNoteStatus.Draft, n.Status);
        service.Send(n.Id, new(Manual: true, OfficialId: "abc-1")); Equal((DeliveryNoteStatus.Sent, "abc-1", false), (n.Status, n.OfficialId, n.Simulated));
    }

    [Fact(DisplayName = "XML otpremnice: obavezni delovi su tu, a pročitan daje iste podatke")]
    public async Task Xml()
    {
        using var w = new TestWorld(); var (service, n, _) = await Ready(w); var text = service.Preview(n.Id); var root = XDocument.Parse(text).Root!; Equal("DespatchAdvice", root.Name.LocalName); string One(string name) => root.Descendants().First(x => x.Name.LocalName == name).Value;
        Equal(("2026-03-10", "Ext", "2", "NAFTA"), (One("IssueDate"), One("DespatchAdviceTypeCode"), One("ShipmentMethodType"), root.Descendants().First(x => x.Value == "AKCIZE.KATEGORIJA").ElementsAfterSelf().First().Value)); EndsWith("+00:00", One("ActualDespatchTime"));
        Equal(new[] { "UBLExtensions", "CustomizationID", "ProfileID", "ID", "IssueDate", "DespatchAdviceTypeCode" }, root.Elements().Take(6).Select(x => x.Name.LocalName)); DoesNotContain(root.Descendants(), x => !x.HasElements && string.IsNullOrWhiteSpace(x.Value));
        var back = DeliveryNoteXml.ReadNote(text); Equal((n.Number, n.Sender.TaxId, n.Receiver.Name, n.Vehicle, n.Lines.Count, n.Lines[0].Quantity), (back.Number, back.Sender.TaxId, back.Receiver.Name, back.Vehicle, back.Lines.Count, back.Lines[0].Quantity));
        Throws<TmsException>(() => DeliveryNoteXml.ReadNote("<!DOCTYPE x [<!ENTITY a \"b\">]><DespatchAdvice>&a;</DespatchAdvice>")); Throws<TmsException>(() => DeliveryNoteXml.ReadNote("<Drugo/>"));
    }

    [Fact(DisplayName = "produkcija bez ključa: 501 i ručni upis, bez lažnog uspeha; EMCS se samo priprema")]
    public async Task BezKljuca()
    {
        using var w = new TestWorld(settings: new() { ["Integration:DeliveryNotes"] = "Production" }); var (service, n, s) = await Ready(w); NotNull(service.State().Problem); False(service.State().Simulated); Throws<IntegrationNotImplementedException>(() => service.Send(n.Id, new())); Equal(DeliveryNoteStatus.Draft, n.Status); Empty(w.Store.Set<DeliveryMessage>()); await Pump(w); Equal(DeliveryNoteStatus.Draft, n.Status);
        service.Send(n.Id, new(Manual: true, OfficialId: "guid-1")); Equal((DeliveryNoteStatus.Sent, false), (n.Status, n.Simulated)); Throws<IntegrationNotImplementedException>(() => service.Cancel(n.Id, new(Note: "x"))); Throws<TmsException>(() => service.Trial(n.Id, "accept"));
        var x = w.Store.Add(new ExciseDocument { Number = "A-1", Direction = TransactionDirection.Dispatch, ShipmentId = s.Id, PartnerId = n.PartnerId!.Value, ProductId = s.Originals().First().ProductId, QuantityL15 = 10_000, MassKg = 8_350, ConsignorNumber = "XX00000000001", ConsigneeNumber = "XX00000000002" });
        var emcs = w.Get<EmcsService>(); var v = emcs.Prepare(x.Id); Equal(v.Draft.Id, emcs.Prepare(x.Id).Draft.Id); Equal(EmcsKind.Ie815, v.Draft.Kind); Contains(v.Gaps, g => g.Field == "cnCode"); Throws<TmsException>(() => emcs.Xml(v.Draft.Id)); var d = Audit.Copy(v.Draft); Fill(d); d.Quantity = 5; v = emcs.Update(d); Empty(v.Gaps); Equal(10_000, v.Draft.Quantity);
        var xml = XDocument.Parse(emcs.Xml(v.Draft.Id)); Equal("IE815", xml.Root!.Name.LocalName); Contains(xml.Descendants(), e => e.Name.LocalName == "CnCode" && e.Value == "12345678"); await ThrowsAsync<IntegrationNotImplementedException>(() => emcs.SendAsync(v.Draft.Id));
        var y = w.Store.Add(new ExciseDocument { Number = "A-2", Direction = TransactionDirection.Dispatch, ShipmentId = s.Id, PartnerId = n.PartnerId.Value, ProductId = x.ProductId, QuantityL15 = 1, MassKg = 1 }); Equal("12345678", emcs.Prepare(y.Id).Draft.CnCode);      // šifru je uneo čovek za istu robu
        var r = new EmcsDraft { Kind = EmcsKind.Ie818, Reference = "A-3", SenderCountry = "XX", ExciseProductCode = "E000", Consignee = new() { Name = "T", Street = "U", City = "M", PostalCode = "1" }, Arc = "26XXPROBA000000000010", ArrivedOn = new(2026, 3, 10), Conclusion = 4, Quantity = 100, Received = 95, Refused = 5 }; Empty(EmcsRules.Gaps(r)); Contains("<ie:IndicatorOfShortageOrExcess>S<", EmcsXml.Write(r, w.Clock.Now, null));
    }
    internal static void Fill(EmcsDraft d) { d.SenderCountry = "XX"; d.ExciseProductCode = "E000"; d.CnCode = "12345678"; d.DispatchOffice = "XX000001"; d.DestinationType = "1"; d.OriginType = "1"; d.TransportArrangement = "1"; d.TransportMode = "3"; d.TransportUnit = "2"; d.GuarantorType = "1"; d.JourneyTime = "H12"; d.PackageKind = "VL"; }

    private static DeliveryHazardData Diesel(bool confirmed = true) => new() { Hazardous = true, UnNumber = "UN 1202", ShippingName = "PRIMER GORIVA", HazardClass = "3", PackingGroup = "III", TunnelCode = "D/E", HazardNumber = "30", Confirmed = confirmed };

    [Fact(DisplayName = "opasna roba: nepoznato samo upozorava, opasna bez podataka zaustavlja, a podatke potvrđuje čovek")]
    public async Task OpasnaRoba()
    {
        using var w = new TestWorld(); var (service, n, _) = await Ready(w); while (n.Lines.Count > 1) n.Lines.RemoveAt(1); var product = n.Lines[0].ProductId!.Value; Empty(w.Store.Set<DeliveryHazard>());
        // Nepoznato: otpremnica je potpuna, ali stoji upozorenje.
        var v = service.View(n.Id); Empty(v.Gaps); Contains(v.Remarks, r => r.Contains("nije rečeno da li je opasna")); Contains(service.Attention(), a => a.Code == "delivery-hazard"); DoesNotContain("HazardousGoods", service.Preview(n.Id)); var row = service.Hazards()[0]; Equal((product, true, false), (row.Hazard.ProductId!.Value, row.Used, row.Hazard.Data.Confirmed)); Null(row.Hazard.Data.Hazardous);
        // Opasna, a prazna: piše svako polje koje nedostaje i slanje staje.
        var h = service.Save(new DeliveryHazard { ProductId = product, Data = new() { Hazardous = true } }); v = service.View(n.Id); Equal(6, v.Gaps.Count(g => g.Field == "hazard")); Empty(v.Remarks); DoesNotContain(service.Attention(), a => a.Code == "delivery-hazard"); var stop = Throws<TmsException>(() => service.Send(n.Id, new())); Equal(6, stop.Details.Count); foreach (var g in v.Gaps) NotEqual(g.Text, MessageCatalog.Translate(g.Text, "en"));
        service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = Diesel(false) }); Equal("Stavka 1: podaci o opasnoj robi nisu potvrđeni.", service.View(n.Id).Gaps.Single().Text); Null(h.ConfirmedUtc);
        service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = Diesel(), Source = "bezbednosni list" }); Empty(service.View(n.Id).Gaps); Equal(("1202", w.Now), (h.Data.UnNumber, h.ConfirmedUtc!.Value)); service.Send(n.Id, new()); await Pump(w); Equal(DeliveryNoteStatus.Sent, n.Status);
        // Kasnija izmena ne dira poslatu otpremnicu. Roba koja nije opasna ne nosi ostatke podataka.
        service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = new() { Hazardous = false, UnNumber = "1202", Confirmed = true } }); Null(h.Data.UnNumber); Equal("1202", n.Lines[0].Hazard!.UnNumber); Contains("UN1202", service.Preview(n.Id));
        Throws<TmsException>(() => service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = new() { Hazardous = true, UnNumber = "12" } })); Throws<TmsException>(() => service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = new() { Confirmed = true } })); Throws<TmsException>(() => service.Save(new DeliveryHazard { ProductId = product, Version = h.Version, Data = new() { Hazardous = true, PackingGroup = "IV" } })); Throws<TmsException>(() => service.Save(new DeliveryHazard()));
    }

    [Fact(DisplayName = "opasna roba u XML-u: nazivi iz zvaničnog primera i redosled iz uputstva, a kod tunela se ne šalje")]
    public void OpasnaRobaXml()
    {
        var n = new DeliveryNote { Number = "N", Direction = TransactionDirection.Dispatch, PaperNumber = "AB123456789", Sender = Data("A", 1), Receiver = Data("B", 2), Lines = { new() { Number = 1, Name = "D", Code = "1", Quantity = 1, Hazard = Diesel() }, new() { Number = 2, Name = "V", Code = "2", Quantity = 1, Hazard = new() { Hazardous = false, Confirmed = true } }, new() { Number = 3, Name = "N", Code = "3", Quantity = 1 } } }; n.Lines[0].Hazard!.UnNumber = "1202";
        var at = new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero); string Write() => DeliveryNoteXml.Note(n, new(2026, 3, 10), at, at.AddHours(1)); List<(string?, string?, string?)> Fields(string xml) => XDocument.Parse(xml).Descendants().Where(x => x.Name.LocalName == "AdditionalHazardousProperty").Select(p => { string? V(string name) => p.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value; return (V("Name"), V("Value"), V("Comment")); }).ToList();
        var text = Write(); Equal(new[] { "ShipmentMethod", "OfflineZinNumber", "HazardousGoods" }, XDocument.Parse(text).Descendants().First(x => x.Name.LocalName == "SrbDtExt").Elements().Select(x => x.Name.LocalName)); var goods = XDocument.Parse(text).Descendants().First(x => x.Name.LocalName == "HazardousGoods"); Equal("Hazardous", goods.Elements().First().Name.LocalName); Equal("1", goods.Descendants().First(x => x.Name.LocalName == "IsHazardous").Value);
        Equal(new (string?, string?, string?)[] { ("UN broj", "UN1202", "PRIMER GORIVA"), ("Klasa opasnosti", "3", null), ("Pakovanje – grupa opasnosti", "III", null), ("Identifikacioni broj opasne materije", "30", null) }, Fields(text)); DoesNotContain("D/E", text); Contains("UN broj: UN1202 (PRIMER GORIVA)", DeliveryNoteXml.ReadNote(text).Hazard);
        // Dve vrste: komentar kaže na koji UN broj se polje odnosi. Crta znači da grupe nema.
        n.Lines[1].Hazard = new() { Hazardous = true, UnNumber = "1965", ShippingName = "DRUGI PRIMER", HazardClass = "2.1", PackingGroup = "-", TunnelCode = "B/D", Confirmed = true }; n.Lines[2].Hazard = n.Lines[0].Hazard!.Copy(); Equal(new (string?, string?, string?)[] { ("UN broj", "UN1202", "PRIMER GORIVA"), ("Klasa opasnosti", "3", "UN1202"), ("Pakovanje – grupa opasnosti", "III", "UN1202"), ("Identifikacioni broj opasne materije", "30", "UN1202"), ("UN broj", "UN1965", "DRUGI PRIMER"), ("Klasa opasnosti", "2.1", "UN1965") }, Fields(Write()));
        foreach (var l in n.Lines) l.Hazard = null; text = Write(); DoesNotContain("Hazardous", text); Null(DeliveryNoteXml.ReadNote(text).Hazard);
    }

    [Fact(DisplayName = "adapter za portal: zahtev po uputstvu, ishod, greške i promene, na lažnom serveru")]
    public async Task Adapter()
    {
        var port = 20_000 + Random.Shared.Next(20_000); using var server = new HttpListener(); server.Prefixes.Add($"http://127.0.0.1:{port}/"); server.Start(); var seen = new List<(string Method, string Url, string? Key, string Body)>(); var replies = new Queue<(int Status, string Body)>();
        var loop = Task.Run(async () => { while (server.IsListening) { HttpListenerContext c; try { c = await server.GetContextAsync(); } catch { return; } using var r = new StreamReader(c.Request.InputStream); seen.Add((c.Request.HttpMethod, c.Request.RawUrl!, c.Request.Headers["Api-key"], await r.ReadToEndAsync())); var (status, body) = replies.Dequeue(); c.Response.StatusCode = status; var bytes = Encoding.UTF8.GetBytes(body); c.Response.OutputStream.Write(bytes); c.Response.Close(); } });
        EOtpremnicaGateway Gate(string url, string key) => new(Options.Create(new DeliveryNoteOptions { Url = url, ApiKey = key, TimeoutSeconds = 5 })); NotNull(Gate("", "k").Problem); NotNull(Gate("http://portal.example", "k").Problem); NotNull(Gate("https://portal.example", "").Problem); var g = Gate($"http://127.0.0.1:{port}", "proba"); Null(g.Problem);
        replies.Enqueue((200, "")); await g.SubmitAsync("r-1", "<a/>"); var post = seen[0]; Equal(("POST", "/public/documents/requests", "proba"), (post.Method, post.Url, post.Key)); Contains("RequestId", post.Body); Contains("r-1", post.Body); Contains("name=File", post.Body.Replace("\"", "")); Contains("text/xml", post.Body); Contains("<a/>", post.Body);
        replies.Enqueue((400, "{\"code\":\"XmlInvalid\",\"message\":\"loš XML\"}")); var refused = await ThrowsAsync<DeliveryRefusedException>(() => g.SubmitAsync("r-2", "<a/>")); Equal(("XmlInvalid", "loš XML"), (refused.Code, refused.Message)); replies.Enqueue((401, "")); Contains("ključ", (await ThrowsAsync<TmsException>(() => g.SubmitAsync("r-2", "<a/>"))).Message); replies.Enqueue((503, "")); await ThrowsAsync<TmsException>(() => g.SubmitAsync("r-2", "<a/>"));
        var day = new DateOnly(2026, 3, 10); replies.Enqueue((200, "{\"items\":[],\"totalCount\":0,\"pageIndex\":0}")); Null(await g.ResultAsync("r-1", day)); Equal("/public/documents/requests/changes?date=2026-03-10&page=0&requestId=r-1", seen[^1].Url);
        replies.Enqueue((200, "{\"items\":[{\"id\":\"1\",\"type\":\"DocumentRequest.Pending\",\"requestId\":\"r-1\",\"data\":{\"status\":\"Pending\"}},{\"id\":\"2\",\"type\":\"DocumentRequest.Succeeded\",\"requestId\":\"r-1\",\"data\":{\"status\":\"Succeeded\",\"documentId\":\"g-1\"}}],\"totalCount\":2}")); Equal(new DeliveryRequestResult(DeliveryRequestState.Done, "g-1", null, null), await g.ResultAsync("r-1", day));
        replies.Enqueue((200, "{\"items\":[{\"id\":\"3\",\"type\":\"DocumentRequest.Failed\",\"requestId\":\"r-1\",\"data\":{\"status\":\"Failed\",\"businessMessages\":[{\"code\":\"XmlInvalid\",\"xmlValidationCode\":\"SHIPMENT-25\",\"details\":\"prošlo\",\"path\":\"/x\"}]}}],\"totalCount\":1}")); var failed = (await g.ResultAsync("r-1", day))!; Equal((DeliveryRequestState.Failed, "XmlInvalid SHIPMENT-25", "prošlo /x"), (failed.State, failed.Code, failed.Text));
        replies.Enqueue((200, "{\"items\":[{\"id\":\"a\",\"type\":\"DespatchSupplier.DeliveryConfirmed\",\"date\":\"2026-03-10T10:00:00Z\",\"data\":{\"despatchAdvice\":{\"id\":\"g-1\",\"documentNumber\":\"EO-1\",\"status\":\"Delivered\"}}}],\"totalCount\":2}")); replies.Enqueue((200, "{\"items\":[{\"id\":\"b\",\"type\":\"DespatchSupplier.ReceiptAdviceCreated\",\"date\":\"2026-03-10T11:00:00Z\",\"data\":{\"receiptAdvice\":{\"id\":\"p-1\",\"documentNumber\":\"PR-1\",\"isAutogenerated\":true},\"despatchAdvice\":{\"id\":\"g-1\",\"documentNumber\":\"EO-1\"}}}],\"totalCount\":2}"));
        var events = await g.EventsAsync(true, day); Equal(new[] { DeliveryEventKind.Confirmed, DeliveryEventKind.ReceiptCreated }, events.Select(e => e.Kind)); Equal(("p-1", true, "g-1"), (events[1].ReceiptId, events[1].Automatic, events[1].NoteId)); Contains("page=1", seen[^1].Url);
        replies.Enqueue((200, "<x/>")); Equal("<x/>", await g.XmlAsync(false, false, "g-1")); Equal("/public/documents/customers/despatch-advices/g-1/xml/download", seen[^1].Url); replies.Enqueue((404, "")); Null(await g.ViewAsync("g-1")); server.Stop(); await loop;
    }

    [Fact(DisplayName = "pomoćnik: upit „otpremnice“ daje stanje, razlog i predlog bez modela")]
    public async Task Pomocnik()
    {
        using var w = new TestWorld(); var (service, n, s) = await Ready(w); n.Vehicle = null; var tools = w.Get<AssistantTools>(); var all = Permissions.All.Select(p => p.Key).ToList(); var a = tools.ByWords("Koje otpremnice nisu poslate?", all)!; Equal("Elektronske otpremnice", a.Title); Contains(a.Rows, r => r[0] == n.Number && r[2] == "nacrt" && r[6].Contains("Registracija vozila")); Contains("simulacija", a.Note);
        a = tools.Run("otpremnice", JsonSerializer.SerializeToElement(new { trazi = s.Number, samo_otvorene = true }), all); Equal($"/e-otpremnice/{n.Id}", a.Route); Empty(tools.Run("otpremnice", JsonSerializer.SerializeToElement(new { trazi = "nema-ga" }), all).Rows); Contains(w.Get<AttentionService>().List(), i => i.Route == $"/e-otpremnice/{n.Id}");
        foreach (var i in service.Attention()) { NotEqual(i.Text, MessageCatalog.Translate(i.Text, "en")); NotEqual(i.Advice, MessageCatalog.Translate(i.Advice, "en")); }
    }

    [Fact(DisplayName = "rute: stanje, prevod, verzija i 501 za EMCS")]
    public async Task Api()
    {
        const string password = "Probna-Lozinka-Testa-2026"; using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Seed:Language", "sr").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", password).UseSetting("Security:Password:ChangeOnFirstLogin", "false"));
        var c = service.CreateClient(); c.DefaultRequestHeaders.Add("X-Tms-Client", "test"); c.DefaultRequestHeaders.Add("Accept-Language", "en"); Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password })).StatusCode);
        async Task<JsonElement> Get(string path) { var r = await c.GetAsync("/api" + path); Equal(HttpStatusCode.OK, r.StatusCode); return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement; } True((await Get("/delivery-notes/state")).GetProperty("simulated").GetBoolean());
        var list = (await Get("/delivery-notes")).EnumerateArray().ToList(); Equal(4, list.Count); var error = list.First(x => x.GetProperty("status").GetString() == "Error"); var view = await Get($"/delivery-notes/{error.GetProperty("id").GetInt32()}"); Equal("The receiver is not active in the portal.", view.GetProperty("explanation").GetProperty("why").GetString()); Equal("The draft was made from the loading.", view.GetProperty("note").GetProperty("history")[0].GetProperty("text").GetString());
        var xml = await c.GetAsync($"/api/delivery-notes/{error.GetProperty("id").GetInt32()}/xml"); Equal("application/xml", xml.Content.Headers.ContentType!.MediaType); Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/delivery-notes/{error.GetProperty("id").GetInt32()}", new { number = "x" })).StatusCode); True((await Get("/delivery-notes/parties")).GetArrayLength() >= 3); await Get("/emcs"); var hazard = (await Get("/delivery-notes/hazards")).EnumerateArray().First(x => x.GetProperty("hazard").GetProperty("example").GetBoolean()); False(hazard.GetProperty("hazard").GetProperty("data").GetProperty("confirmed").GetBoolean());
    }
}
