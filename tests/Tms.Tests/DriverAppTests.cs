using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Vozač na telefonu, raspored po komorama, provera dokumenta i rad bez posade (docs/vozac-i-rad-bez-posade.md).</summary>
public class DriverAppTests
{
    private static Shipment Ship(TestWorld w, string registration) { var u = w.Store.Set<TransportUnit>().First(x => x.RegistrationNumber == registration); var v = w.Store.Set<Vehicle>().First(x => x.TruckId == u.Id); return w.Store.Set<Shipment>().First(s => s.VehicleId == v.Id && s.Type == ShipmentType.TruckLoading); }
    private static Shipment First(TestWorld w) => Ship(w, w.Store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1001").RegistrationNumber);
    private static Shipment Second(TestWorld w) => Ship(w, w.Store.Set<TransportUnit>().First(u => u.TagSerial == "TAG-1002").RegistrationNumber);
    private static DriverTrip Open(TestWorld w, Shipment s) => w.Get<DriverLinkService>().Open(w.Get<DriverLinkService>().Create(s.Id, null).Token, "10.0.0.1");
    private static void Safety(TestWorld w, string text = "Nosite opremu.") { var l = w.Get<DriverLinkService>(); var s = Audit.Copy(l.Settings()); s.SafetyText = text; l.Save(s); }

    // ---------- Veza ----------
    [Fact(DisplayName = "veza za vozača: u bazi je samo otisak, nova opoziva staru, a istekla i opozvana ne rade")]
    public void Veza()
    {
        using var w = new TestWorld(); var links = w.Get<DriverLinkService>(); var s = First(w);
        var (link, token) = links.Create(s.Id, null, 2);
        True(token.Length >= 43 && link.TokenHash != token && !w.Store.Set<LogEntry>().ToList().Any(l => l.Message.Contains(token)) && !JsonSerializer.Serialize(w.Store.Set<AuditEntry>().ToList()).Contains(token), "token je ostao zapisan");
        True(!JsonSerializer.Serialize(w.Store.Set<AuditEntry>().ToList()).Contains(link.TokenHash), "otisak tokena je u istoriji izmena");
        Eq(s.Id, links.Open(token, "a").Shipment!.Id);
        var (_, second) = links.Create(s.Id, null, 2); Throws<TmsException>(() => links.Open(token, "a"), "nije važeća"); Eq(s.Id, links.Open(second, "a").Shipment!.Id);
        w.Clock.Now = w.Clock.Now.AddHours(3); Throws<TmsException>(() => links.Open(second, "a"), "nije važeća");
        var (third, token3) = links.Create(s.Id, null); links.Revoke(third.Id, third.Version); Throws<TmsException>(() => links.Open(token3, "a"), "nije važeća");
    }

    [Fact(DisplayName = "veza za vozača: kada se na nalogu promeni vozač, stara veza ne pokazuje ništa")]
    public void DrugiVozac()
    {
        using var w = new TestWorld(); var links = w.Get<DriverLinkService>(); var s = First(w); var (_, token) = links.Create(s.Id, null);
        s.DriverId = Second(w).DriverId; Throws<TmsException>(() => links.Open(token, "a"), "nije važeća");
    }

    [Fact(DisplayName = "veza za vozača: posle previše nepoznatih tokena adresa se zaustavlja, a druga adresa radi")]
    public void Pogadjanje()
    {
        using var w = new TestWorld(); var links = w.Get<DriverLinkService>(); var (_, token) = links.Create(First(w).Id, null);
        for (var i = 0; i < 20; i++) Throws<TmsException>(() => links.Open("pogresan" + i, "5.5.5.5"), "nije važeća");
        Throws<TmsException>(() => links.Open(token, "5.5.5.5"), "Previše"); True(links.Open(token, "6.6.6.6").Shipment is not null, "druga adresa je zaustavljena");
    }

    // ---------- Strana vozača ----------
    [Fact(DisplayName = "strana vozača: PIN se traži pre svake radnje i deli blokadu sa čekaonicom")]
    public void Pin()
    {
        using var w = new TestWorld(); Safety(w); var s = First(w); var trip = Open(w, s); var trips = w.Get<DriverTripService>();
        True(trips.View(trip, "sr").PinRequired, "PIN nije tražen");
        for (var i = 0; i < 5; i++) Throws<TmsException>(() => trips.ConfirmSafety(trip, "0000", 1, "sr"), "PIN");
        Throws<TmsException>(() => trips.ConfirmSafety(trip, "1234", 1, "sr"), "blokiran"); Eq(0, w.Store.Set<SafetyAcknowledgement>().Count());
        w.Clock.Now = w.Clock.Now.AddMinutes(6); trips.ConfirmSafety(trip, "1234", 1, "sr");
        var seen = trips.View(trip, "sr").Safety!; True(seen.ConfirmedAt is not null, "potvrda nije upisana");
        Safety(w, "Nov tekst."); True(trips.View(trip, "sr").Safety is { Version: 2, ConfirmedAt: null }, "stara potvrda važi za nov tekst");
    }

    [Fact(DisplayName = "strana vozača: vidi samo svoju vožnju, a red, procenu i ostrvo dobija iz pravog reda")]
    public async Task Red()
    {
        using var w = new TestWorld(); var queue = w.Get<QueueService>(); var trips = w.Get<DriverTripService>(); var a = First(w); var b = Second(w); queue.Settings().Running = false;
        var mine = Open(w, a); var other = Open(w, b);
        await ThrowsAsync(() => trips.CheckInAsync(mine, "1234"), "nije uključena");
        var settings = Audit.Copy(w.Get<DriverLinkService>().Settings()); settings.CheckInFromPhone = true; w.Get<DriverLinkService>().Save(settings);
        await queue.ConfirmAsync(a.Id, "1234"); await trips.CheckInAsync(other, "4321");
        var v = trips.View(other, "sr"); True(v.Queue is { Ahead: 1, Status: QueueStatus.Waiting, WaitMinutes: null }, "dok red stoji nema procene");
        var text = JsonSerializer.Serialize(v); True(!text.Contains(a.Number) && !text.Contains(w.Store.Get<Person>(a.DriverId!.Value).LastName), "vide se podaci drugog vozila");
        queue.Settings().Running = true; await queue.DispatchAsync();
        True(trips.View(mine, "sr").Queue is { Bay: not null }, "pozvano vozilo ne vidi ostrvo"); True(trips.Ask(mine, "Gde da idem?", "sr").Lines[0].Contains("ostrvo"), "odgovor bez ostrva");
    }

    [Fact(DisplayName = "strana vozača: pregled cisterne ide kroz postojeći pregled, a odgovor operatera 'ne' vozač ne menja")]
    public void Pregled()
    {
        using var w = new TestWorld(); var op = w.Get<IOperatorContext>(); var s = First(w); var trip = Open(w, s); var trips = w.Get<DriverTripService>(); var credentials = w.Get<CredentialService>();
        foreach (var t in w.Store.Set<ChecklistTemplate>().Where(t => t.Purpose == ChecklistPurpose.Truck).ToList()) w.Store.Remove(t);
        w.Store.Add(new ChecklistTemplate { Name = "Pregled", Purpose = ChecklistPurpose.Truck, Active = true, Questions = { new ChecklistQuestion { Text = "Ventili zatvoreni" }, new ChecklistQuestion { Text = "Aparat na mestu" } } });
        trips.StartCheck(trip, "1234"); trips.AnswerCheck(trip, "1234", 1, new(CheckAnswer.Yes, null)); True(credentials.Check(s.Id)!.Items[0].By!.Contains("telefon"), "ne vidi se da je odgovorio vozač");
        op.Name = "Operater"; credentials.Answer(s.Id, 2, new(CheckAnswer.No, "Curi")); Throws<TmsException>(() => trips.AnswerCheck(trip, "1234", 2, new(CheckAnswer.Yes, null)), "Operater");
        Eq("U pregledu cisterne ostalo je pitanja: 1.", trips.Ask(trip, "Da li je pregled gotov?", "sr").Lines[0]);
    }

    [Theory(DisplayName = "pitanje vozača: odgovor nastaje iz podataka o vožnji, na srpskom, engleskom i nemačkom pitanju")]
    [InlineData("Koliko robe ide u koju komoru?", "Komora 1")]
    [InlineData("How much goes into each compartment?", "Komora 1")]
    [InlineData("Wie lange muss ich warten?", "Niste u redu")]
    [InlineData("Када ми је термин?", "Na ovo nemam odgovor")]
    [InlineData("Kada mi je termin?", "nema zakazanog termina")]
    [InlineData("Ko je pobedio sinoć?", "Na ovo nemam odgovor")]
    public void Pitanje(string question, string expected) { using var w = new TestWorld(); True(w.Get<DriverTripService>().Ask(Open(w, First(w)), question, "sr").Lines[0].Contains(expected), w.Get<DriverTripService>().Ask(Open(w, First(w)), question, "sr").Lines[0]); }

    // ---------- Dokumenti ----------
    private static async Task<(Shipment Shipment, DriverTrip Trip)> Loaded(TestWorld w)
    {
        var s = First(w); var links = w.Get<DriverLinkService>(); var x = Audit.Copy(links.Settings()); x.PublicUrl = "https://terminal.example"; links.Save(x); var trip = Open(w, s); var queue = w.Get<QueueService>(); var field = w.Get<FieldEventService>();
        var e = await queue.ConfirmAsync(s.Id, "1234"); await field.OnPlateReadAsync(w.Get<Tms.Application.Directory>().Registration(s)); await field.OnCardReadAsync(CardReader.Island, "TAG-1001", e.BayId);
        foreach (var c in s.Loadable().Select(g => g.CompartmentNo).ToList()) await w.Get<LoadingService>().StartAsync(e.BayId!.Value, c, null);
        var plant = w.Get<Tms.Infrastructure.Simulation.SimulatedPlant>(); for (var i = 0; i < 400 && plant.Runs.Count > 0; i++) foreach (var ticket in plant.Advance(1)) await w.Get<IFieldEvents>().OnMeterTicketAsync(ticket);
        Eq(ShipmentStatus.Loaded, s.Status); return (s, trip);
    }
    private static readonly List<List<int>> Strokes = new() { new() { 10, 10, 50, 80, 90, 20, 130, 90 }, new() { 200, 100, 300, 60 } };

    [Fact(DisplayName = "dokument: potpis važi za sadržaj koji je prikazan, a javna provera vidi izmenu i povlačenje")]
    public async Task PotpisIProvera()
    {
        using var w = new TestWorld(); var (s, trip) = await Loaded(w); var trips = w.Get<DriverTripService>(); var files = trips.View(trip, "sr").Documents; True(files.Count > 0 && files.All(f => f.SignedAt is null), "nema dokumenata za vozača");
        var d = trips.File(trip, files[0].Id); var hash = DriverSecrets.Hash(d.Html);
        Throws<TmsException>(() => trips.Sign(trip, d.Id, new("1234", "stari", Strokes)), "promenjen"); Throws<TmsException>(() => trips.Sign(trip, d.Id, new("1234", hash, new())), "prazan"); Throws<TmsException>(() => trips.Sign(trip, d.Id, new("1234", hash, new() { Enumerable.Repeat(900, 20).ToList() })), "nije ispravan");
        var signed = trips.Sign(trip, d.Id, new("1234", hash, Strokes)); True(signed.Drawing.StartsWith("M10 10L50 80") && signed.PinChecked && signed.ContentHash == hash, "potpis nije upisan"); Throws<TmsException>(() => trips.Sign(trip, d.Id, new("1234", hash, Strokes)), "već potpisan");
        Throws<TmsException>(() => trips.File(trip, w.Store.Set<Document>().First(x => x.Type == DocumentType.LoadingPlan).Id), "ne postoji");
        var seal = w.Store.Set<DocumentSeal>().First(x => x.DocumentId == d.Id); True(d.Html.Contains("class=\"qr\""), "na dokumentu nema koda");
        Eq(SealState.Valid, DocumentSeals.Check(w.Store, seal.Code)); Eq(SealState.Unknown, DocumentSeals.Check(w.Store, "nepoznato"));
        True(Encoding.Latin1.GetString(new PdfRenderer(new PrintingOptions()).Render(d.Title, d.Html)).StartsWith("%PDF"), "dokument sa kodom ne može u PDF");
        var record = w.Get<TransportExport>().Build(s.Id); True(record.Notice.Contains("Not certified") && record.Documents.First(x => x.Sha256 == hash).Signatures.Single().MatchesCurrentContent && record.Missing.Contains("dangerousGoodsClassification"), "izvoz nije potpun");
        d.Html = d.Html.Replace("Otpremnica", "Otpremnica!"); Eq(SealState.Changed, DocumentSeals.Check(w.Store, seal.Code)); w.Store.Remove(d); Eq(SealState.Withdrawn, DocumentSeals.Check(w.Store, seal.Code));
    }

    [Fact(DisplayName = "dokument: bez javne adrese ostaje isti kao ranije, bez koda")]
    public void BezAdrese() { using var w = new TestWorld(); var d = w.Get<DocumentService>().ReceiptReport(w.Store.Set<Shipment>().First(s => s.Type == ShipmentType.TruckReceipt)); True(!d.Html.Contains("<svg") && !w.Store.Set<DocumentSeal>().Any(), "kod je dodat"); }

    // ---------- QR ----------
    [Fact(DisplayName = "QR kod: ispravljanje grešaka i oznaka formata slažu se sa poznatim primerima")]
    public void QrPrimeri()
    {
        True(QrCode.Correction(new byte[] { 32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17 }, 10).SequenceEqual(new byte[] { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 }), "Reed-Solomon");
        Eq(Convert.ToInt32("101010000010010", 2), QrCode.Format(0)); Eq(Convert.ToInt32("100000011001110", 2), QrCode.Format(5));
    }
    [Theory(DisplayName = "QR kod: čitač iz testa vraća isti tekst za sve veličine")]
    [InlineData(5)] [InlineData(26)] [InlineData(42)] [InlineData(60)] [InlineData(80)] [InlineData(100)] [InlineData(120)] [InlineData(150)] [InlineData(178)] [InlineData(213)]
    public void QrCitanje(int length) { var text = string.Concat(Enumerable.Range(0, length).Select(i => (char)(33 + i * 7 % 90))); Eq(text, Read(QrCode.Encode(text))); }
    [Fact(DisplayName = "QR kod: predugačak tekst se odbija")]
    public void QrPredugacak() => Assert.Throws<DomainException>(() => QrCode.Encode(new string('a', 214)));

    /// <summary>Nezavisno čitanje: format iz koda, skidanje maske, slaganje blokova i bajtovi. Nema ispravljanja grešaka.</summary>
    private static string Read(bool[,] m)
    {
        var n = m.GetLength(0); var v = (n - 17) / 4; var format = 0; for (var i = 0; i < 8; i++) if (m[8, n - 1 - i]) format |= 1 << i; for (var i = 8; i < 15; i++) if (m[n - 15 + i, 8]) format |= 1 << i;
        var mask = (format ^ 0x5412) >> 10 & 7; Eq(0, (format ^ 0x5412) >> 13); var marks = v == 1 ? Array.Empty<int>() : v < 7 ? new[] { 6, n - 7 } : new[] { 6, (n - 1) / 2, n - 7 };
        bool Function(int r, int c) => r == 6 || c == 6 || r < 9 && c < 9 || r < 9 && c >= n - 8 || r >= n - 8 && c < 9 || v >= 7 && (r < 6 && c >= n - 11 || c < 6 && r >= n - 11)
            || marks.Any(a => marks.Any(b => !(a == 6 && b == 6 || a == 6 && b == n - 7 || a == n - 7 && b == 6) && Math.Abs(a - r) <= 2 && Math.Abs(b - c) <= 2));
        var bits = new List<bool>(); var up = true;
        for (var c = n - 1; c > 0; c -= 2) { if (c == 6) c--; for (var k = 0; k < n; k++) foreach (var x in new[] { c, c - 1 }) { var r = up ? n - 1 - k : k; if (!Function(r, x)) bits.Add(m[r, x] ^ QrCode.Masked(mask, r, x)); } up = !up; }
        var words = Enumerable.Range(0, bits.Count / 8).Select(i => Enumerable.Range(0, 8).Sum(k => bits[i * 8 + k] ? 128 >> k : 0)).ToList();
        var (blocks, small, large) = new[] { (1, 16, 0), (1, 28, 0), (1, 44, 0), (2, 32, 0), (2, 43, 0), (4, 27, 0), (4, 31, 0), (4, 38, 2), (5, 36, 2), (5, 43, 1) }[v - 1]; var sizes = Enumerable.Range(0, blocks).Select(i => small + (i >= blocks - large ? 1 : 0)).ToArray();
        var parts = sizes.Select(_ => new List<int>()).ToArray(); var at = 0; for (var i = 0; i < sizes.Max(); i++) for (var b = 0; b < blocks; b++) if (i < sizes[b]) parts[b].Add(words[at++]);
        var ec = (words.Count - at) / blocks; for (var b = 0; b < blocks; b++) True(QrCode.Correction(parts[b].Select(x => (byte)x).ToArray(), ec).Select((x, i) => x == words[at + i * blocks + b]).All(x => x), "bajtovi za ispravljanje nisu na mestu");
        var data = parts.SelectMany(p => p).SelectMany(x => Enumerable.Range(0, 8).Select(k => (x >> (7 - k) & 1) == 1)).ToList(); var pos = 4; int Take(int count) { var x = 0; for (var i = 0; i < count; i++) x = x << 1 | (data[pos++] ? 1 : 0); return x; }
        var length = Take(v < 10 ? 8 : 16); return Encoding.UTF8.GetString(Enumerable.Range(0, length).Select(_ => (byte)Take(8)).ToArray());
    }

    // ---------- Raspored po komorama ----------
    private static readonly CargoProduct Diesel = new(1, "Dizel", 835, MaterialGroup.Diesel), Petrol = new(2, "Benzin", 745, MaterialGroup.Gasoline);
    private static CargoProblem Problem(CargoLot[] lots, decimal[] capacity, TankerLoadLimit? limit = null, CargoMixBan[]? bans = null, decimal gross = 40_000, int? previous = null, bool cleaned = false) =>
        new(lots, new[] { Diesel, Petrol }, new[] { new CargoUnit(1, "V-1", 14_000, gross, limit) }, capacity.Select((c, i) => new CargoCompartment(i + 1, 1, c, 0, i == 0 ? previous : null, cleaned)).ToList(), bans ?? Array.Empty<CargoMixBan>());

    [Fact(DisplayName = "raspored: poštuje kapacitet i dozvoljeno punjenje, a roba se ne meša u komori")]
    public void RasporedOsnovno()
    {
        var x = Problem(new[] { new CargoLot(1, 1, 9_000), new CargoLot(2, 2, 5_000), new CargoLot(3, 1, 3_000) }, new decimal[] { 8_000, 6_000, 7_000, 5_000 }, new TankerLoadLimit { UnitId = 1, MaxFillPercent = 95 });
        var p = CompartmentPlanner.Propose(x, Array.Empty<CompartmentFill>()); True(p.Acceptable, string.Join("; ", p.Findings.Select(f => f.Text)));
        foreach (var g in p.Fills.GroupBy(f => f.CompartmentNo)) { Eq(1, g.Select(f => f.ProductId).Distinct().Count()); True(g.Sum(f => f.QuantityL15) <= x.Compartments[g.Key - 1].CapacityL * 0.95m, "komora je prepunjena"); }
        foreach (var lot in x.Lots) Eq(lot.QuantityL15, p.Fills.Where(f => f.OrderId == lot.OrderId).Sum(f => f.QuantityL15));
        True(p.Findings.Any(f => f.Kind == CargoFindingKind.NotChecked && f.Text.Contains("osovinsko")) && p.Findings.Any(f => f.Text.Contains("Zabrane mešanja")), "ne piše šta nije provereno");
    }
    [Fact(DisplayName = "raspored: prevelika masa, zabranjen opseg i roba koja ne staje zaustavljaju prihvatanje")]
    public void RasporedBlokade()
    {
        True(!CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 8_000) }, new decimal[] { 8_000 }, gross: 20_000), Array.Empty<CompartmentFill>()).Acceptable, "prevelika masa je prošla");
        True(!CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 9_000) }, new decimal[] { 8_000 }), Array.Empty<CompartmentFill>()).Acceptable, "roba koja ne staje je prošla");
        var half = new TankerLoadLimit { UnitId = 1, NoFillFromPercent = 20, NoFillToPercent = 80 }; True(!CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 4_000) }, new decimal[] { 8_000 }, half), Array.Empty<CompartmentFill>()).Acceptable, "zabranjen opseg je prošao");
        var p = CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 4_000) }, new decimal[] { 8_000, 4_500 }, half), Array.Empty<CompartmentFill>()); True(p.Acceptable && p.Fills.Single().CompartmentNo == 2, "nije izabrana komora u kojoj je punjenje dozvoljeno");
    }
    [Fact(DisplayName = "raspored: zabrana posle prethodne robe važi dok komora nije oprana, a dve zabranjene robe ne idu na isto vozilo")]
    public void RasporedMesanje()
    {
        var after = new[] { new CargoMixBan { Kind = CargoBanKind.AfterInCompartment, FirstProductId = 2, SecondProductId = 1 } }; var lots = new[] { new CargoLot(1, 1, 5_000) };
        Eq(2, CompartmentPlanner.Propose(Problem(lots, new decimal[] { 5_000, 6_000 }, bans: after, previous: 2), Array.Empty<CompartmentFill>()).Fills.Single().CompartmentNo);
        Eq(1, CompartmentPlanner.Propose(Problem(lots, new decimal[] { 5_000, 6_000 }, bans: after, previous: 2, cleaned: true), Array.Empty<CompartmentFill>()).Fills.Single().CompartmentNo);
        var both = new[] { new CargoMixBan { Kind = CargoBanKind.SameVehicle, FirstProductId = 1, SecondProductId = 2 } };
        True(!CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 5_000), new CargoLot(2, 2, 5_000) }, new decimal[] { 5_000, 6_000 }, bans: both), Array.Empty<CompartmentFill>()).Acceptable, "zabranjena roba je zajedno na vozilu");
    }
    [Fact(DisplayName = "raspored: osovinsko opterećenje se računa iz unetih podataka i bira komoru koja ne preopterećuje oslonac")]
    public void RasporedOsovine()
    {
        var limit = new TankerLoadLimit { UnitId = 1, MaxFillPercent = 100, LoadTemperatureC = 15, FrontPositionM = 0, RearPositionM = 6, FrontEmptyKg = 7_000, RearEmptyKg = 7_000, FrontMaxKg = 9_000, RearMaxKg = 18_000, Positions = { new() { CompartmentNo = 1, CenterM = 1 }, new() { CompartmentNo = 2, CenterM = 5 } } };
        var p = CompartmentPlanner.Propose(Problem(new[] { new CargoLot(1, 1, 6_000) }, new decimal[] { 6_000, 7_000 }, limit), Array.Empty<CompartmentFill>()); Eq(2, p.Fills.Single().CompartmentNo);
        var axle = p.Axles.Single(); Eq(7_000m + 835m, axle.FrontKg); Eq(7_000m + 4_175m, axle.RearKg); Eq(5_010m, p.CargoKg);
    }
    [Fact(DisplayName = "raspored: operater prihvata predlog kroz nalog; stara verzija i raspored koji ne prolazi se odbijaju")]
    public async Task RasporedPrihvatanje()
    {
        using var w = new TestWorld(); var c = w.Get<CompartmentService>(); var s = Second(w); var before = s.Originals().ToDictionary(x => x.OrderId!.Value, x => x.OrderedQuantity); var p = c.Propose(s.Id); True(p.Editable && p.Proposal.Acceptable, string.Join("; ", p.Proposal.Findings.Select(f => f.Text)));
        Throws<TmsException>(() => c.Accept(s.Id, s.Version + 7, p.Proposal.Fills, null), "izmenjen"); Throws<TmsException>(() => c.Accept(s.Id, s.Version, p.Proposal.Fills.Take(1).ToList(), null), "ne prolazi");
        var swapped = p.Proposal.Fills.Select(f => f with { CompartmentNo = 4 - f.CompartmentNo }).ToList(); var saved = c.Accept(s.Id, s.Version, swapped, null);
        True(saved.Originals().Select(x => x.CompartmentNo).Order().SequenceEqual(swapped.Select(f => f.CompartmentNo).Order()) && saved.Originals().All(x => before[x.OrderId!.Value] == x.OrderedQuantity), "nalog nije izmenjen po rasporedu");
        await w.Get<QueueService>().ConfirmAsync(s.Id, "4321"); Throws<TmsException>(() => c.Accept(s.Id, s.Version, swapped, null), "");
    }

    // ---------- Rad bez posade ----------
    private static UnattendedPlan Plan(TestWorld w, Action<UnattendedPlan>? change = null)
    {
        Safety(w); var p = new UnattendedPlan { Name = "Noć", Active = true, Days = Enum.GetValues<DayOfWeek>().ToList(), StartMinute = 0, EndMinute = 12 * 60, StopBeforeEndMinutes = 30, MaxQuantityL15 = 50_000, ProductIds = w.Store.Set<Product>().Select(x => x.Id).ToList(), CarrierIds = w.Store.Set<Company>().Select(x => x.Id).ToList(), RequireAppointment = false, RequireTruckCheck = false, DutyName = "Dežurni", DutyPhone = "000" };
        change?.Invoke(p); return w.Get<UnattendedService>().Save(p);
    }
    [Fact(DisplayName = "rad bez posade: period preko ponoći pripada danu u kome je počeo")]
    public void Period()
    {
        var p = new UnattendedPlan { Days = { DayOfWeek.Monday }, StartMinute = 22 * 60, EndMinute = 6 * 60, StopBeforeEndMinutes = 45 }; var monday = new DateTime(2026, 3, 9);
        True(UnattendedRules.Window(p, monday.AddHours(21)) is null && UnattendedRules.Window(p, monday.AddHours(5)) is null && UnattendedRules.Window(p, monday.AddHours(30)) is null, "period je preširok"); Eq(monday.AddHours(29.25), UnattendedRules.Window(p, monday.AddHours(29))!.StopLocal);
    }
    [Fact(DisplayName = "rad bez posade: isključen plan ništa ne menja, a uključen traži dežurnog, robu i prevoznike")]
    public async Task Iskljuceno()
    {
        using var w = new TestWorld(); Plan(w, p => { p.Active = false; p.ProductIds.Clear(); p.DutyName = ""; }); Eq(QueueStatus.Called, (await w.Get<QueueService>().ConfirmAsync(First(w).Id, "1234")).Status);
        Throws<TmsException>(() => Plan(w, p => p.DutyPhone = ""), "dežurne osobe"); Throws<TmsException>(() => Plan(w, p => p.ProductIds.Clear()), "proizvode"); True(!new UnattendedPlan().Active, "nov plan je uključen");
    }
    [Fact(DisplayName = "rad bez posade: red traži propisane provere, a prisustvo posade vraća običan rad")]
    public async Task Red2()
    {
        using var w = new TestWorld(); var p = Plan(w); var s = First(w); var queue = w.Get<QueueService>(); var unattended = w.Get<UnattendedService>();
        await ThrowsAsync(() => queue.ConfirmAsync(s.Id, "1234"), "bezbednosno obaveštenje"); await ThrowsAsync(() => queue.EnqueueAsync(s.Id, true), "bezbednosno obaveštenje");
        w.Get<DriverTripService>().ConfirmSafety(Open(w, s), "1234", 1, "sr"); var e = await queue.ConfirmAsync(s.Id, "1234"); Eq(QueueStatus.Called, e.Status);
        await ThrowsAsync(() => queue.ConfirmAsync(Second(w).Id, "4321"), "bezbednosno"); unattended.Crew(p.Id, p.Version, 60); True((await queue.ConfirmAsync(Second(w).Id, "4321")).IsOpen, "posada je tu, a pravila i dalje važe");
    }
    [Fact(DisplayName = "rad bez posade: posle granice i posle ručne obustave nema novog odobrenja, a red se sam nastavlja kada period prođe")]
    public async Task Obustava()
    {
        using var w = new TestWorld(); var queue = w.Get<QueueService>(); var s = First(w); queue.Settings().Running = false; var e = await queue.ConfirmAsync(s.Id, "1234"); var p = Plan(w, x => x.RequireSafety = false); var unattended = w.Get<UnattendedService>();
        unattended.Stop(p.Id, p.Version, "Vetar"); queue.Settings().Running = true; await queue.DispatchAsync(); True(e.Status == QueueStatus.Waiting && e.WaitingReason!.Contains("Vetar"), "obustava nije zaustavila poziv");
        var bay = w.Store.Set<Bay>().First(b => b.Kind == BayKind.TruckLoading); await ThrowsAsync(() => queue.AssignManuallyAsync(e.Id, bay.Id), "Vetar"); unattended.Resume(p.Id, p.Version); await w.Get<UnattendedWatch>().TickAsync(); Eq(QueueStatus.Called, e.Status);
        var field = w.Get<FieldEventService>(); await field.OnPlateReadAsync(w.Get<Tms.Application.Directory>().Registration(s)); await field.OnCardReadAsync(CardReader.Island, "TAG-1001", e.BayId);
        w.Clock.Now = new(2026, 3, 10, 11, 40, 0, TimeSpan.Zero); await ThrowsAsync(() => w.Get<LoadingService>().StartAsync(e.BayId!.Value, 1, null), "nema novih odobravanja"); w.Clock.Now = new(2026, 3, 10, 12, 1, 0, TimeSpan.Zero); True(await w.Get<LoadingService>().StartAsync(e.BayId!.Value, 1, null) is not null, "posle perioda utovar stoji");
    }
    [Fact(DisplayName = "rad bez posade: upozorenje ide dežurnom jednom, a nepreuzeto posle zadatog vremena dalje")]
    public async Task Eskalacija()
    {
        using var w = new TestWorld(); var queue = w.Get<QueueService>(); var s = First(w); queue.Settings().Running = false; await queue.ConfirmAsync(s.Id, "1234"); var p = Plan(w); var watch = w.Get<UnattendedWatch>();
        await watch.TickAsync(); w.Clock.Now = w.Clock.Now.AddMinutes(2); await watch.TickAsync(); var a = w.Store.Set<UnattendedAlert>().Single(); True(a.EscalatedUtc is null, "prerano prosleđeno");
        w.Clock.Now = w.Clock.Now.AddMinutes(p.EscalateAfterMinutes); await watch.TickAsync(); True(a.EscalatedUtc is not null, "nije prosleđeno"); True(w.Get<AttentionService>().List().Any(x => x.Code == "unattended"), "nema na Pregledu");
        w.Get<UnattendedService>().Take(a.Id, a.Version); True(w.Get<AttentionService>().List().All(x => x.Code != "unattended"), "preuzeto upozorenje je i dalje otvoreno");
    }
    [Fact(DisplayName = "pomoćnik: vozači na putu, bez imena vozača")]
    public void Pomocnik()
    {
        using var w = new TestWorld(); var all = w.Get<AssistantTools>().ByWords("Ko je na putu?", Permissions.All.Select(p => p.Key).ToList())!; Eq("Vozači na putu", all.Title);
        True(all.Rows.Count > 0 && w.Store.Set<Person>().ToList().All(p => !all.Rows.SelectMany(r => r).Any(c => c.Contains(p.FullName))), "odgovor je prazan ili ima imena vozača");
    }

    // ---------- Preko HTTP-a ----------
    [Fact(DisplayName = "preko HTTP-a: strana vozača radi samo uz token iz zaglavlja, a ostatak servisa ostaje zatvoren")]
    public async Task Http()
    {
        const string key = "kljuc-dispecera-za-test";
        using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", "Probna-Lozinka-Testa-2026")
            .UseSetting("Security:ApiKeys:0:Name", "dispecer-test").UseSetting("Security:ApiKeys:0:Key", key).UseSetting("Security:ApiKeys:0:Permissions:0", DriverAppFeature.ManageLinks));
        var desk = service.CreateClient(); desk.DefaultRequestHeaders.Add("X-Api-Key", key); desk.DefaultRequestHeaders.Add("Accept-Language", "sr"); async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        var trips = await Json(await desk.GetAsync("/api/driver-app/trips")); var id = trips.EnumerateArray().First(t => t.GetProperty("shipmentId").ValueKind == JsonValueKind.Number && t.GetProperty("status").GetString() == "Created").GetProperty("shipmentId").GetInt32();
        var created = await desk.PostAsJsonAsync("/api/driver-app/links", new { shipmentId = id }); Eq(HttpStatusCode.OK, created.StatusCode); var url = (await Json(created)).GetProperty("url").GetString()!; var token = url.Split('#')[1]; True(url.Contains("/vozilo#"), url);
        var phone = service.CreateClient(); Eq(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/driver/trip")).StatusCode); Eq(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/driver/trip?token=" + token)).StatusCode);
        phone.DefaultRequestHeaders.Add("X-Driver-Token", token); phone.DefaultRequestHeaders.Add("Accept-Language", "en"); var trip = await phone.GetAsync("/api/driver/trip"); Eq(HttpStatusCode.OK, trip.StatusCode); True(trip.Headers.CacheControl!.NoStore, "odgovor sme da se sačuva"); True(!(await trip.Content.ReadAsStringAsync()).Contains("okenHash"), "odgovor sadrži otisak");
        foreach (var path in new[] { "/api/shipments", "/api/driver-app/trips", "/api/unattended", "/api/lookups" }) Eq(HttpStatusCode.Unauthorized, (await phone.GetAsync(path)).StatusCode);
        True(!(await (await desk.GetAsync("/api/log?take=1000")).Content.ReadAsStringAsync()).Contains(token), "token je u dnevniku");
        var answer = await Json(await phone.PostAsJsonAsync("/api/driver/ask", new { question = "How long do I wait?" })); Eq("You are not in the queue.", answer.GetProperty("lines")[0].GetString());
        var check = await Json(await phone.GetAsync("/api/document-check")); Eq("Unknown", check.GetProperty("state").GetString()); Eq(1, check.EnumerateObject().Count());
        Eq(HttpStatusCode.Forbidden, (await desk.PostAsJsonAsync("/api/unattended/plans", new { name = "x" })).StatusCode);
    }
}
