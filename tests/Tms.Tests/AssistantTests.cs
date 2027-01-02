using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>AI pomoćnik (docs/plan-proizvoda.md, osmi krug). Model u testovima je podmetnut: proverava se ono što radi servis.</summary>
public class AssistantTests
{
    private sealed class Model : IAssistantModel
    {
        public string? Unavailable { get; set; }
        public readonly List<ModelAsk> Asked = new(); public readonly List<ModelResult> Results = new(); public Func<int, IReadOnlyList<ModelResult>, ModelTurn> Reply = (_, _) => Say("ok"); public Func<Task>? Meanwhile;
        public static ModelTurn Say(string text) => new(text, Array.Empty<ModelCall>(), "probni", 100, 20);
        public static ModelTurn Call(string name, object input) => new("", new[] { new ModelCall("c1", name, JsonSerializer.SerializeToElement(input)) }, "probni", 100, 20);
        public IAssistantTalk Start(ModelAsk ask) { Asked.Add(ask); return new Talk(this); }
        private sealed class Talk : IAssistantTalk
        {
            private readonly Model _m; private int _round; public Talk(Model m) => _m = m;
            public async Task<ModelTurn> NextAsync(IReadOnlyList<ModelResult> results, CancellationToken ct = default) { _m.Results.AddRange(results); if (_m.Meanwhile is { } work) await work(); return _m.Reply(_round++, results); }
        }
    }
    private static (TestWorld World, Model Model) World(bool ai = true, Dictionary<string, string?>? settings = null)
    {
        var model = new Model { Unavailable = ai ? null : "AI model nije podešen." }; var w = new TestWorld(s => s.AddSingleton<IAssistantModel>(model), settings); var op = w.Get<IOperatorContext>(); op.Name = "Ana Anić"; op.UserId = 7; foreach (var p in Permissions.All) op.Permissions.Add(p.Key);
        return (w, model);
    }
    private static async Task<AiTask> Run(TestWorld w, AiTaskInput input, byte[]? file = null)
    {
        var t = w.Get<AssistantService>().Create(input, "sr", "papir.pdf", file); var op = w.Get<IOperatorContext>(); var name = op.Name; while (await w.Get<AssistantPump>().RunOnceAsync()) { } op.Name = name; return w.Store.Get<AiTask>(t.Id);
    }
    private static List<AiProposal> Proposals(TestWorld w, AiTask t) => w.Store.Set<AiProposal>().Where(p => p.TaskId == t.Id).OrderBy(p => p.Id).ToList();

    [Fact(DisplayName = "pomoćnik: odgovor nosi podatke iz kojih je nastao, a broj kog nema u podacima se označava")]
    public async Task Pitanje()
    {
        var (w, m) = World(); using var _ = w; var gate = w.Get<IOperationGate>();
        // Dok model razmišlja, terminal radi: red operacija mora biti slobodan.
        m.Meanwhile = async () => { using var c = new CancellationTokenSource(2000); using var g = await gate.EnterAsync(c.Token); };
        m.Reply = (round, _) => round == 0 ? Model.Call("rezervoari", new { }) : Model.Say("U T1 ima 1.200.000 L, u T2 oko 900.000, a stiže još 777.777.");
        var t = await Run(w, new(AiKind.Question, "Koliko ima dizela?")); Equal(AiTaskStatus.Done, t.Status); False(t.ByRules); Equal((200, 40), (t.InputTokens, t.OutputTokens)); Contains("T14", m.Results.Single().Text); Equal("Rezervoari", t.Sources.Single().Title);
        Contains("777.777", Single(t.Warnings)); DoesNotContain("900", t.Warnings[0]);
        // Nastavak razgovora nosi prethodno pitanje; tuđe pitanje se ne vidi.
        m.Reply = (_, _) => Model.Say("Da."); await Run(w, new(AiKind.Question, "A benzina?", t.Id)); Contains("Koliko ima dizela?", m.Asked[^1].Text); w.Get<IOperatorContext>().UserId = 8; Throws<TmsException>(() => w.Get<AssistantService>().Task(t.Id)); Empty(w.Get<AssistantService>().Tasks(null, 10));
    }

    [Fact(DisplayName = "pomoćnik: vidi samo ono što sme onaj ko pita, imena ljudi ne izlaze, a upita koji nešto menja nema")]
    public async Task Prava()
    {
        var (w, m) = World(); using var _ = w; var op = w.Get<IOperatorContext>(); op.Permissions.Clear(); op.Permissions.Add(Permissions.Assistant); var person = w.Store.Set<Person>().First(p => p.LastName == "Petrović");
        m.Reply = (round, r) => round switch { 0 => Model.Call("kredit", new { }), 1 => Model.Call("dnevnik", new { trazi = $"Osoba-{person.Id}" }), _ => Model.Say($"Vozač je Osoba-{person.Id}.") }; w.Get<Journal>().Write(LogCategory.Operator, "Vozač Marko Petrović je kasnio.");
        var t = await Run(w, new(AiKind.Question, "Gde je Marko Petrović?")); DoesNotContain(m.Asked.Single().Tools, x => x.Name == "kredit"); DoesNotContain("Petrović", m.Asked[0].Text); True(m.Results[0].Error); False(m.Results[1].Error); DoesNotContain("Petrović", m.Results[1].Text); Contains($"Osoba-{person.Id}", m.Results[1].Text);
        Equal("Vozač je Marko Petrović.", t.Answer);
        // Spisak upita je namerno zaključan ovde: svaki nov upit neko mora svesno da doda, i to samo za čitanje. Upite funkcija zaključava test te funkcije.
        Equal(new[] { "dnevnik", "dozvole", "izvestaj", "kredit", "merila", "nalozi", "paznja", "porudzbine", "red_cekanja", "rezervoari", "termini", "uredjaji" }, w.Get<AssistantTools>().For(Permissions.All.Select(p => p.Key).ToList()).Select(x => x.Name).Except(w.Get<AssistantTools>().Extra.Select(x => x.Name)).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "pomoćnik: svaki upit radi i bez podataka i sa njima, a pogrešan unos vraća objašnjenje")]
    public void Upiti()
    {
        var (w, _) = World(); using var x = w; var tools = w.Get<AssistantTools>(); var all = Permissions.All.Select(p => p.Key).ToList(); JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
        foreach (var t in tools.For(all).Where(t => t.Name != "izvestaj")) { var a = tools.Run(t.Name, In(new { }), all); All(a.Rows, r => Equal(a.Head.Count, r.Count)); }
        foreach (var r in ReportService.All) { var a = tools.Run("izvestaj", In(new { oznaka = r.Id, od = "2026-03-01", @do = "2026-03-10" }), all); All(a.Rows, row => Equal(a.Head.Count, row.Count)); }
        Single(tools.Run("porudzbine", In(new { trazi = "SO-9002" }), all).Rows); Throws<TmsException>(() => tools.Run("izvestaj", In(new { oznaka = "loads", od = "juče" }), all)); Throws<TmsException>(() => tools.Run("nalozi", In(new { stanje = "?" }), all)); Throws<TmsException>(() => tools.Run("utovar", In(new { }), all));
    }

    [Fact(DisplayName = "pomoćnik: bez modela pitanje se odgovara po pravilima i to se vidi; kad model padne, isto")]
    public async Task BezModela()
    {
        var (w, m) = World(false); using var _ = w; var t = await Run(w, new(AiKind.Question, "kakvo je stanje rezervoara?")); True(t.ByRules); Equal(AiTaskStatus.Done, t.Status); Equal("Rezervoari", t.Sources.Single().Title); Empty(m.Asked);
        t = await Run(w, new(AiKind.Question, "ko je predsednik?")); Equal(AiTaskStatus.Failed, t.Status); Contains("nije podešen", t.Error); foreach (var (q, title) in new[] { ("koliko je utovareno juče po kupcu", "Utovar po kupcu"), ("who is waiting in the queue", "Red čekanja"), ("šta ističe", "Dozvole i obuke"), ("gubici ove nedelje", "Dnevni bilans") }) Equal(title, (await Run(w, new(AiKind.Question, q))).Sources.Single().Title);
        m.Unavailable = null; m.Reply = (_, _) => throw new TmsException("Nema veze sa AI servisom.", 502); t = await Run(w, new(AiKind.Question, "stanje zaliha")); True(t.ByRules); Equal(AiTaskStatus.Done, t.Status); Contains("Nema veze", Single(t.Warnings));
        t = await Run(w, new(AiKind.Order, null), "%PDF-1.4"u8.ToArray()); Equal(AiTaskStatus.Failed, t.Status); Contains("samo AI model", t.Error);
    }

    [Fact(DisplayName = "pomoćnik: kad se potroši dnevna granica, do ponoći radi po pravilima")]
    public async Task Granica()
    {
        var (w, m) = World(settings: new() { ["Assistant:DailyTokenLimit"] = "100" }); using var _ = w; False((await Run(w, new(AiKind.Question, "stanje zaliha"))).ByRules); var t = await Run(w, new(AiKind.Question, "stanje zaliha")); True(t.ByRules); Single(m.Asked); False(w.Get<AssistantService>().State().Ready);
        w.Clock.Now = w.Clock.Now.AddDays(1); True(w.Get<AssistantService>().State().Ready);
    }

    [Fact(DisplayName = "čitanje porudžbine: naziv se nalazi među podacima, jedinice se preračunavaju, a ništa nije upisano dok čovek ne prihvati")]
    public async Task Porudzbina()
    {
        var (w, m) = World(); using var _ = w; var before = w.Store.Set<Order>().Count(); object Row(string partner, string goods, decimal q, string unit, string reference = "") => new { direction = "sales", partner, goods, quantity = q, unit, validFrom = "", validTo = "2026-03-20", deliveryAddress = "", reference, note = "", unclear = "" };
        m.Reply = (_, _) => Model.Say(JsonSerializer.Serialize(new { orders = new[] { Row("JUG PETROL DOO", "Evro dizel", 20, "m3", "N-77"), Row("Jug Petrol", "JET A-1", 7.95m, "t"), Row("Nepoznat kupac", "Kerozin X", 5, "buradi") } }));
        var t = await Run(w, new(AiKind.Order, null), "%PDF-1.4 porudžbina"u8.ToArray()); NotNull(m.Asked.Single().File); NotNull(m.Asked[0].Schema); Empty(m.Asked[0].Tools); Equal(before, w.Store.Set<Order>().Count());
        var list = Proposals(w, t); Equal(3, list.Count); var jug = w.Company("2002").Id; Order P(int i) => JsonSerializer.Deserialize<Order>(list[i].Payload, AssistantService.Json)!; Equal((jug, 20_000m, "N-77"), (P(0).PartnerId, P(0).Quantity, P(0).ExternalId)); Contains(list[0].Findings, f => f.Contains("Evro dizel (ED)")); Equal(10_000m, P(1).Quantity); Equal((0, 0m), (P(2).PartnerId, P(2).Quantity));
        // Prihvatanje ide kroz iste provere kao ručni unos; ispravka čoveka se pamti.
        var s = w.Get<ProposalService>(); var a = await s.AcceptAsync(list[0].Id, null); False(a.Edited); var order = w.Store.Get<Order>(a.ResultId!.Value); Equal((20_000m, OrderStatus.Created), (order.Quantity, order.Status)); await ThrowsAsync<TmsException>(() => s.AcceptAsync(list[0].Id, null)); await ThrowsAsync<TmsException>(() => s.AcceptAsync(list[2].Id, null));
        var fixedOrder = P(1); fixedOrder.Quantity = 9_000; fixedOrder.Status = OrderStatus.Loaded; fixedOrder.ProcessedQuantity = 5; fixedOrder.UnitPrice = 1; a = await s.AcceptAsync(list[1].Id, JsonSerializer.SerializeToElement(fixedOrder, AssistantService.Json)); True(a.Edited); order = w.Store.Get<Order>(a.ResultId!.Value); Equal((9_000m, OrderStatus.Created, 0m, null), (order.Quantity, order.Status, order.ProcessedQuantity, order.UnitPrice));
        s.Reject(list[2].Id, "nije naš"); Equal(new AiAccuracy(AiProposalKind.Order, false, 1, 1, 1), s.Accuracy().Single());
        // Bez prava na porudžbine predlog ne može da se prihvati.
        m.Reply = (_, _) => Model.Say(JsonSerializer.Serialize(new { orders = new[] { Row("Jug Petrol", "JET A-1", 1000, "L") } })); t = await Run(w, new(AiKind.Order, "1000 L JET")); w.Get<IOperatorContext>().Permissions.Remove(Permissions.OrdersEdit); Equal(403, (await ThrowsAsync<TmsException>(() => s.AcceptAsync(Proposals(w, t).Single().Id, null))).StatusCode);
        // Neispravan odgovor modela ne pravi predlog.
        m.Reply = (_, _) => Model.Say("{\"orders\": null}"); t = await Run(w, new(AiKind.Order, "x")); Equal(AiTaskStatus.Failed, t.Status); Empty(Proposals(w, t));
    }

    [Fact(DisplayName = "čitanje teksta bez modela: poznat kupac, proizvod i količina iz rečenice")]
    public async Task PoPravilima()
    {
        var (w, _) = World(false); using var x = w; var t = await Run(w, new(AiKind.Order, "Poštovani, molimo 12.500 litara Gasno ulje EEL za Jug Petrol do 15.03.2026. Hvala")); True(t.ByRules, t.Error ?? ""); var p = Proposals(w, t).Single(); var o = JsonSerializer.Deserialize<Order>(p.Payload, AssistantService.Json)!;
        Equal((12_500m, w.Company("2002").Id), (o.Quantity, o.PartnerId)); Equal(new DateTime(2026, 3, 15), o.ValidTo!.Value.Date); True(p.ByRules);
        t = await Run(w, new(AiKind.Event, "Cisterna NI 123-AA curi na ventilu.")); var list = Proposals(w, t); Equal(new[] { AiProposalKind.Note, AiProposalKind.BlockUnit }, list.Select(y => y.Kind)); False(w.Store.Set<TransportUnit>().First(u => u.RegistrationNumber == "NI 123-AA").Blocked);
        await w.Get<ProposalService>().AcceptAsync(list[1].Id, null); True(w.Store.Set<TransportUnit>().First(u => u.RegistrationNumber == "NI 123-AA").Blocked); await w.Get<ProposalService>().AcceptAsync(list[0].Id, null); Contains(w.Store.Set<LogEntry>().ToList(), l => l.Message == "Cisterna NI 123-AA curi na ventilu.");
    }

    [Fact(DisplayName = "čitanje papira: listić, laboratorija i dozvola se povezuju sa zapisima, a original ostaje uz zapis")]
    public async Task Papiri()
    {
        var (w, m) = World(); using var _ = w; var s = w.Store.Set<Shipment>().First(x => x.ExternalId == "SAP-70002"); var accept = w.Get<ProposalService>(); var pdf = "%PDF-1.4 papir"u8.ToArray();
        var lines = s.Loadable().Select(x => new { compartment = x.CompartmentNo, product = w.Store.Get<Product>(x.ProductId!.Value).Name, arm = "", quantityL15 = x.OrderedQuantity, grossL = 0, massKg = 0, density = 800, temperature = 14 }).ToArray();
        m.Reply = (_, _) => Model.Say(JsonSerializer.Serialize(new { paperNumber = "P-9", shipmentNumber = "", vehicle = "NI 456 BB", reason = "nestanak struje", start = "2026-03-09T14:00", end = "2026-03-09T15:00", lines, unclear = "" })); var t = await Run(w, new(AiKind.PaperTicket, null), pdf); var p = Proposals(w, t).Single(); Contains(p.Findings, f => f.Contains("po registraciji")); Contains(p.Findings, f => f.Contains("izaberite utakačku ruku"));
        await ThrowsAsync<TmsException>(() => accept.AcceptAsync(p.Id, null)); var late = JsonSerializer.Deserialize<LateInput>(p.Payload, AssistantService.Json)!; late = late with { Lines = late.Lines.Select(l => l with { ArmId = w.Store.Set<Arm>().First(a => a.ProductId == s.Segments.First(x => x.Number == l.SegmentNumber).ProductId).Id }).ToList() };
        await accept.AcceptAsync(p.Id, JsonSerializer.SerializeToElement(late, AssistantService.Json)); Equal(ShipmentStatus.Loaded, s.Status); Single(w.Get<AttachmentService>().For(nameof(Shipment), s.Id));

        w.Get<QualityService>().Save(new QualitySpec { Name = "EN 590", MaterialId = w.Tank("T1").MaterialId, Limits = new() { new() { Property = "Gustina", Unit = "kg/m3", Min = 820, Max = 845 }, new() { Property = "Tačka paljenja", Unit = "°C", Min = 55 } } });
        m.Reply = (_, _) => Model.Say(JsonSerializer.Serialize(new { tank = "T-1", material = "Dizel ED", sampledAt = "2026-03-10T06:00", laboratory = "Lab", number = "L-5", validUntil = "", results = new[] { new { property = "gustina", value = 832.5, unit = "kg/m³" } }, unclear = "" })); t = await Run(w, new(AiKind.Certificate, null), pdf); p = Proposals(w, t).Single(); Contains(p.Findings, f => f.Contains("Tačka paljenja"));
        var q = await accept.AcceptAsync(p.Id, null); var test = w.Store.Get<QualityTest>(q.ResultId!.Value); Equal((832.5m, QualityVerdict.Pending), (test.Results.Single(r => r.Property == "Gustina").Value, test.Verdict)); Single(w.Get<AttachmentService>().For(nameof(QualityTest), test.Id));

        w.Get<CredentialService>().Save(new CredentialType { Name = "ADR potvrda", Subject = CredentialSubject.Driver }); var driver = w.Store.Set<Person>().First(x => x.LastName == "Ilić");
        m.Reply = (_, _) => Model.Say(JsonSerializer.Serialize(new { credentials = new[] { new { type = "ADR", holder = "ILIC JOVAN", registration = "", number = "A1", issuedBy = "", issuedOn = "2026-01-01", validUntil = "2031-01-01", unclear = "" } } })); t = await Run(w, new(AiKind.Credential, null), pdf); var c = await accept.AcceptAsync(Proposals(w, t).Single().Id, null); Equal((driver.Id, new DateOnly(2031, 1, 1)), (w.Store.Get<Credential>(c.ResultId!.Value).SubjectId, w.Store.Get<Credential>(c.ResultId!.Value).ValidUntil!.Value));
    }

    [Fact(DisplayName = "odgovor firmi: model dobija samo njene podatke, a prevozniku se ne šalje čija je roba")]
    public async Task OdgovorFirmi()
    {
        var (w, m) = World(); using var _ = w; await Run(w, new(AiKind.Reply, "Gde nam je porudžbina?", CompanyId: w.Company("2002").Id)); var text = m.Asked.Single().Text; Contains("SO-9002", text); DoesNotContain("SO-9003", text); DoesNotContain("VIP", text); DoesNotContain("Maloprodaja", text); Empty(m.Asked[0].Tools);
        await Run(w, new(AiKind.Reply, "Kada možemo da dođemo?", CompanyId: w.Company("3001").Id)); text = m.Asked[^1].Text; Contains("NI 123-AA", text); DoesNotContain("Jug Petrol", text); DoesNotContain("VIP", text);
    }

    [Fact(DisplayName = "razlika u bilansu: predlog uzroka se upisuje kao pregled tek kad ga čovek prihvati")]
    public async Task Gubici()
    {
        var (w, m) = World(); using var _ = w; var b = w.Store.Add(new DailyBalance { TankId = w.Tank("T1").Id, MaterialId = w.Tank("T1").MaterialId, Day = new(2026, 3, 9), OpeningL = 100_000, ClosingL = 99_000, Difference = -1000, Allowed = 300, Status = BalanceStatus.Exceeded, Parts = new() { new() { Cause = LossCause.Receipt, Quantity = -900 }, new() { Cause = LossCause.Unexplained, Quantity = -100 } } });
        m.Reply = (_, _) => Model.Say("{\"cause\":\"Receipt\",\"explanation\":\"Manjak od 1.000 L je uglavnom iz prijema (900 L).\",\"note\":\"Razlika iz prijema.\"}"); var t = await Run(w, new(AiKind.Loss, null, SubjectId: b.Id)); Contains("900", t.Answer); Empty(t.Warnings); Equal(BalanceStatus.Exceeded, b.Status);
        m.Unavailable = "nema"; t = await Run(w, new(AiKind.Loss, null, SubjectId: b.Id)); True(t.ByRules); Contains("-900", t.Answer); var open = w.Get<ProposalService>().List(AiProposalStatus.Open, null).Single(); await w.Get<ProposalService>().AcceptAsync(open.Id, null); Equal((BalanceStatus.Reviewed, LossCause.Receipt), (b.Status, b.ReviewCause));
    }

    [Fact(DisplayName = "smena: predlog teksta, potpis onoga ko predaje i potvrda onoga ko prima")]
    public async Task Smena()
    {
        var (w, _) = World(false); using var x = w; w.Store.Add(new Transaction { Reference = "X", ShipmentId = w.Store.Set<Shipment>().First().Id, ProductId = w.Store.Set<Product>().First(p => p.Code == "ED").Id, NetVolumeL15 = 8000, StartedUtc = w.Now.AddHours(-2), EndedUtc = w.Now.AddHours(-1), CompletedNormally = true });
        var t = await Run(w, new(AiKind.Shift, "Kiosk 2 ne radi.")); Contains("- Evro dizel (ED): 8,000 L15, naloga 1", t.Answer); Contains("Kiosk 2 ne radi.", t.Answer); All(t.Answer!.Split('\n').Where(l => l is not ("Kiosk 2 ne radi.") && !l.StartsWith("- ")), l => NotEqual(l, MessageCatalog.Translate(l, "en")));
        var a = w.Get<AssistantService>(); var h = a.HandOver(new(t.FromUtc!.Value, t.ToUtc!.Value, t.Answer!)); Throws<TmsException>(() => a.TakeOver(h.Id, null)); w.Get<IOperatorContext>().Name = "Petar"; a.TakeOver(h.Id, "jasno"); Equal(("Ana Anić", "Petar"), (h.GivenBy, h.TakenBy)); Throws<TmsException>(() => a.TakeOver(h.Id, null));
    }

    [Fact(DisplayName = "dnevni pregled: servis ga sprema jednom dnevno i šalje kome treba; stari zadaci se brišu")]
    public async Task Dnevni()
    {
        var (w, m) = World(); using var _ = w; w.Get<OutboundService>().Save(new NotificationRule { Name = "Uprava", Channel = OutboundChannel.Email, Target = "uprava@example.com", Kinds = new() { NotificationKind.DailyReport }, Language = "sr" }, null); m.Reply = (_, _) => Model.Say("Jučerašnji dan je prošao mirno.");
        var pump = w.Get<AssistantPump>(); await pump.TickAsync(); await pump.TickAsync(); True(await pump.RunOnceAsync()); False(await pump.RunOnceAsync()); var t = w.Store.Set<AiTask>().Single(); Equal(new DateTime(2026, 3, 10), t.ToUtc); Contains("mirno", w.Store.Set<OutboundMessage>().Single().Body); w.Get<IOperatorContext>().Name = "Ana"; Single(w.Get<AssistantService>().Tasks(null, 10));
        w.Clock.Now = w.Clock.Now.AddDays(100); await pump.TickAsync(); DoesNotContain(w.Store.Set<AiTask>().ToList(), y => y.Id == t.Id);
    }

    [Fact(DisplayName = "redosled poziva: kraće ukupno čekanje, bez diranja prioriteta i bez kazne za onog ko dugo čeka")]
    public void Redosled()
    {
        QueueJob J(int id, double minutes, int[] bays, int priority = 9, double waited = 10) => new(id, priority, waited, minutes, false, bays); var one = new[] { new QueueBay(1, new[] { 20d }) };
        var plan = QueuePlanner.Plan(new[] { J(1, 30, new[] { 1 }), J(2, 10, new[] { 1 }), J(3, 10, new[] { 1 }) }, one); NotNull(plan); Equal(new[] { 2, 3, 1 }, plan!.Order); Equal(40, plan.Saved); Equal(20, plan.LongestDelay);
        Null(QueuePlanner.Plan(new[] { J(1, 30, new[] { 1 }, waited: 100), J(2, 10, new[] { 1 }), J(3, 10, new[] { 1 }) }, one)); Null(QueuePlanner.Plan(new[] { J(1, 30, new[] { 1 }, 1), J(2, 10, new[] { 1 }), J(3, 10, new[] { 1 }) }, one)); Null(QueuePlanner.Plan(new[] { J(1, 90, new[] { 1 }), J(2, 31, new[] { 1 }) }, one));
        Equal(0, QueuePlanner.Simulate(new[] { J(1, 30, new[] { 1 }), J(2, 30, new[] { 2 }) }, new[] { new QueueBay(1, new[] { 15d }), new QueueBay(2, new[] { 0d }) })[2]); Empty(QueuePlanner.Simulate(new[] { J(1, 30, Array.Empty<int>()) }, one));
    }
    [Fact(DisplayName = "redosled poziva: predlog važi samo dok je red isti")]
    public async Task RedosledUpis()
    {
        var (w, _) = World(); using var x = w; var q = w.Get<QueueService>(); q.Settings().Running = false; foreach (var s in w.Store.Set<Shipment>().Where(s => s.ExternalId == "SAP-70001" || s.ExternalId == "SAP-70002").ToList()) await q.EnqueueAsync(s.Id, false); var ids = q.Open().Select(e => e.Id).Reverse().ToList();
        await ThrowsAsync<TmsException>(() => q.ReorderAsync(ids.Take(1).ToList())); await q.ReorderAsync(ids); Equal(ids, q.Open().Select(e => e.Id)); w.Get<ProposalService>().ProposeQueue();
        w.Clock.Now = w.Clock.Now.AddMinutes(75); var list = w.Get<AttentionService>().List(); Equal("queue-stopped", list[0].Code); Equal(2, list.Count(i => i.Code == "queue-long")); All(list, i => NotEqual(i.Text, MessageCatalog.Translate(i.Text, "en"))); All(list, i => NotEqual(i.Advice, MessageCatalog.Translate(i.Advice, "en")));
    }

    [Fact(DisplayName = "redosled poziva: kratak utovar ide ispred dugog, a prihvatanje menja red i zatvara stari predlog")]
    public async Task RedosledPredlog()
    {
        var (w, _) = World(); using var x = w; var q = w.Get<QueueService>(); q.Settings().Running = false; var customer = w.Company("2002").Id; var product = w.Store.Set<Product>().First(p => p.Code == "ED").Id;
        foreach (var b in w.Store.Set<Bay>().Where(b => b.Kind == BayKind.TruckLoading && b.Name != "A1D").ToList()) b.QueueEnabled = false;
        async Task<QueueEntry> Load(string registration, decimal quantity)
        {
            var unit = w.Store.Set<TransportUnit>().First(u => u.RegistrationNumber == registration); var o = w.Get<OrderService>().Save(new Order { Type = OrderType.Sales, PartnerId = customer, ProductId = product, Quantity = quantity });
            var s = w.Get<ShipmentService>().Create(new Shipment { Type = ShipmentType.TruckLoading, CarrierId = unit.CarrierId, VehicleId = w.Store.Set<Vehicle>().First(v => v.TruckId == unit.Id).Id, DriverId = w.Store.Set<Person>().First(p => p.LastName == "Ilić").Id, Segments = { new Segment { CompartmentNo = 1, OrderId = o.Id, OrderedQuantity = quantity } } }); return await q.EnqueueAsync(s.Id, false);
        }
        var big = await Load("BG 321-DD", 28_000); var small = await Load("NI 456-BB", 1_000); var p = w.Get<ProposalService>(); var old = p.ProposeQueue().Proposal!; var (next, steps) = p.ProposeQueue(); Equal(AiProposalStatus.Expired, old.Status); Equal(new[] { small.Id, big.Id }, steps.Select(s => s.EntryId)); NotEqual(next!.Reason, MessageCatalog.Translate(next.Reason, "en"));
        await p.AcceptAsync(next.Id, null); Equal(new[] { small.Id, big.Id }, q.Open().Select(e => e.Id)); Null(p.ProposeQueue().Proposal);
    }

    [Fact(DisplayName = "nazivi i brojevi: pravni oblik i kvačice ne smetaju, sličan naziv se potvrđuje, a dvosmislen ne bira")]
    public void Nazivi()
    {
        var list = new[] { (1, "Jug Petrol d.o.o.", (string?)"2002"), (2, "Đorđević Transport", null), (3, "Petrol Sever", null), (4, "Petrol Zapad", null) }; Equal(new NameMatch(1, "Jug Petrol d.o.o.", true), NameMatcher.Find("JUG PETROL DOO", list)); Equal(2, NameMatcher.Find("Djordjevic transport", list)!.Id); Equal(1, NameMatcher.Find("2002", list)!.Id); False(NameMatcher.Find("Transport Djordjevic Nis", list)!.Exact); Null(NameMatcher.Find("Petrol", list)); Null(NameMatcher.Find("", list));
        Empty(NumberCheck.Missing("Utočeno 12.346 L, 12,3 hiljade, nalog U-000123, 15.03.2026. u 14:30, 5 vozila.", new[] { "12,345.6" })); Equal(new[] { "99.999" }, NumberCheck.Missing("Ukupno 99.999 L", new[] { "12,345.6" }));
    }

    [Fact(DisplayName = "veza sa AI servisom: oblik zahteva, upit i povratak nepromenjenog toka, i jasan razlog kada servis odbije")]
    public async Task Servis()
    {
        var port = 20_000 + Random.Shared.Next(20_000); using var server = new HttpListener(); server.Prefixes.Add($"http://127.0.0.1:{port}/"); server.Start(); var bodies = new List<JsonElement>(); var keys = new List<string?>(); var replies = new Queue<(int, string)>(); string Reply(string stop, string content) => $$$"""{"id":"m","type":"message","role":"assistant","model":"claude-opus-5-6","content":[{{{content}}}],"stop_reason":"{{{stop}}}","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":7}}""";
        replies.Enqueue((200, Reply("tool_use", """{"type":"thinking","thinking":"","signature":"potpis"},{"type":"tool_use","id":"t1","name":"rezervoari","input":{}}"""))); replies.Enqueue((200, Reply("end_turn", """{"type":"text","text":"Gotovo."}"""))); replies.Enqueue((200, Reply("refusal", ""))); replies.Enqueue((401, """{"type":"error","error":{"type":"authentication_error","message":"x"}}"""));
        var loop = Task.Run(async () => { while (replies.Count > 0) { var c = await server.GetContextAsync(); using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8); var sent = JsonDocument.Parse(await r.ReadToEndAsync()).RootElement; lock (bodies) bodies.Add(sent); keys.Add(c.Request.Headers["Authorization"]); var (code, text) = replies.Dequeue(); c.Response.StatusCode = code; c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text)); c.Response.Close(); } });
        Equal("AI model nije podešen.", new AnthropicAssistantModel(Options.Create(new AssistantOptions())).Unavailable); var model = new AnthropicAssistantModel(Options.Create(new AssistantOptions { ApiKey = "proba", Url = $"http://127.0.0.1:{port}", TimeoutSeconds = 10 })); Null(model.Unavailable);
        var talk = model.Start(new("Pravila", "Pitanje", new("application/pdf", "%PDF-"u8.ToArray()), new[] { new ModelTool("rezervoari", "Stanje", "{}", Array.Empty<string>()) }, null)); var turn = await talk.NextAsync(Array.Empty<ModelResult>()); Equal(("rezervoari", 17, 5), (turn.Calls.Single().Name, turn.InputTokens, turn.OutputTokens)); turn = await talk.NextAsync(new[] { new ModelResult("t1", "T1 100", false) }); Equal("Gotovo.", turn.Text);
        var first = bodies[0]; Equal("claude-opus-5-6", first.GetProperty("model").GetString()); False(first.TryGetProperty("tool_choice", out _)); False(first.TryGetProperty("temperature", out _)); Equal("medium", first.GetProperty("output_config").GetProperty("effort").GetString()); Equal("default", first.GetProperty("fallbacks").GetString());
        var messages = bodies[1].GetProperty("messages"); Equal(3, messages.GetArrayLength()); Equal("potpis", messages[1].GetProperty("content")[0].GetProperty("signature").GetString()); Equal("t1", messages[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString()); Equal("document", messages[0].GetProperty("content")[0].GetProperty("type").GetString());
        var read = model.Start(new("P", "T", new("image/png", new byte[] { 1 }), Array.Empty<ModelTool>(), ReadingSchemas.For(AiKind.Order))); Contains("odbio", (await ThrowsAsync<AssistantStopException>(() => read.NextAsync(Array.Empty<ModelResult>()))).Message); Equal("json_schema", bodies[2].GetProperty("output_config").GetProperty("format").GetProperty("type").GetString()); Equal("image", bodies[2].GetProperty("messages")[0].GetProperty("content")[0].GetProperty("type").GetString());
        Contains("ključ", (await ThrowsAsync<TmsException>(() => model.Start(new("P", "T", null, Array.Empty<ModelTool>(), null)).NextAsync(Array.Empty<ModelResult>()))).Message); await loop.WaitAsync(TimeSpan.FromSeconds(10)); Equal(4, keys.Count); All(keys, k => Equal("Bearer proba", k));
        foreach (var kind in new[] { AiKind.Order, AiKind.PaperTicket, AiKind.Certificate, AiKind.Credential, AiKind.Event, AiKind.Loss }) Equal("object", JsonDocument.Parse(ReadingSchemas.For(kind)).RootElement.GetProperty("type").GetString());
    }

    [Fact(DisplayName = "pomoćnik preko HTTP-a: pitanje, odgovor iz pozadine, predlog i prihvatanje")]
    public async Task Api()
    {
        const string password = "Probna-Lozinka-Testa-2026"; using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Seed:Language", "sr").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", password).UseSetting("Security:Password:ChangeOnFirstLogin", "false"));
        var c = service.CreateClient(); c.DefaultRequestHeaders.Add("X-Tms-Client", "test"); c.DefaultRequestHeaders.Add("Accept-Language", "en"); Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/assistant/state")).StatusCode); Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password })).StatusCode);
        async Task<JsonElement> Get(string path) { var r = await c.GetAsync("/api" + path); Equal(HttpStatusCode.OK, r.StatusCode); return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement; } False((await Get("/assistant/state")).GetProperty("ready").GetBoolean());
        async Task<JsonElement> Ask(object o) { var r = await c.PostAsJsonAsync("/api/assistant/tasks", o); Equal(HttpStatusCode.OK, r.StatusCode); var id = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32(); for (var i = 0; i < 100; i++) { var t = await Get($"/assistant/tasks/{id}"); if (t.GetProperty("status").GetString() is "Done" or "Failed") return t; await Task.Delay(100); } throw new TimeoutException(); }
        var a = await Ask(new { kind = "Question", text = "tank stock" }); Equal("Tanks", a.GetProperty("sources")[0].GetProperty("title").GetString()); True(a.GetProperty("byRules").GetBoolean());
        a = await Ask(new { kind = "Order", text = "Kupac: Jug Petrol\nRoba: JET A-1\nKoličina: 5000 L" }); var p = (await Get($"/assistant/proposals?taskId={a.GetProperty("id").GetInt32()}"))[0]; Equal(5000, p.GetProperty("payload").GetProperty("quantity").GetDecimal()); var done = await c.PostAsJsonAsync($"/api/assistant/proposals/{p.GetProperty("id").GetInt32()}/accept", new { payload = p.GetProperty("payload") }); Equal(HttpStatusCode.OK, done.StatusCode); var body = JsonDocument.Parse(await done.Content.ReadAsStringAsync()).RootElement; Equal("Accepted", body.GetProperty("status").GetString()); False(body.GetProperty("edited").GetBoolean());
        NotEqual(0, (await Get("/attention")).GetArrayLength()); Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/queue/proposal", new { })).StatusCode); Equal(HttpStatusCode.UnsupportedMediaType, (await c.PostAsync("/api/assistant/files?kind=Order&fileName=a.exe", new ByteArrayContent(new byte[] { 77, 90 }) { Headers = { ContentType = new("application/octet-stream") } })).StatusCode);
    }
}
