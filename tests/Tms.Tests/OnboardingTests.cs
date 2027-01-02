using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Tms.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Brzo postavljanje i obuka (sedamnaesti krug): postavljanje, tabele, uporedni rad, prelazak, vežbe i uputstva.</summary>
public class OnboardingTests
{
    private static List<List<string>> Table(string text) => text.Trim().Split('\n').Select(l => l.Trim().Split('|').Select(c => c.Trim()).ToList()).ToList();
    private static ServiceProvider Bare()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
        return new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
    }
    private static TestWorld World(Dictionary<string, string?>? settings = null) { var w = new TestWorld(settings: settings); var op = w.Get<IOperatorContext>(); op.Name = "Ana Anić"; op.UserId = 7; foreach (var p in Permissions.All) op.Permissions.Add(p.Key); return w; }
    private static ImportResult Import(IServiceProvider sp, string kind, string table, bool apply = true, Dictionary<string, string>? map = null) => sp.GetRequiredService<ImportService>().Run(kind, Table(table), "spisak.csv", apply, map);
    private static void Ok(ImportResult r) => True(r.Applied && r.Errors == 0, string.Join("; ", r.Rows.SelectMany(x => x.Errors)) + " ignorisano: " + string.Join(",", r.Ignored));

    // ---------- Postavljanje ----------
    [Fact(DisplayName = "postavljanje: od prazne baze do terminala koji može da toči, samo uvozom tabela; stanje se svaki put čita iz podataka")]
    public void OdPrazneBaze()
    {
        using var sp = Bare(); var setup = sp.GetRequiredService<SetupService>(); SetupStep Step(string key) => setup.Overview().Steps.Single(s => s.Key == key);
        var o = setup.Overview(); Equal(0, o.Done); Equal("terminal", o.Next); All(o.Steps, s => NotEqual(SetupState.Done, s.State)); Equal(9, o.Steps.Count);
        sp.GetRequiredService<TerminalService>().Save(new TerminalSettings { Name = "Luka", Currency = "EUR", TimeZone = "Etc/UTC" }); Equal(SetupState.Done, Step("terminal").State);

        Ok(Import(sp, "companies", "Naziv|Tipovi|Šifra\nLuka|dobavljač|1\nJug|kupac|2\nMorava|prevoznik|3")); Equal(SetupState.Done, Step("companies").State);
        // Engleska i srpska zaglavlja, gustina u kg/L i kg/m³, vlasnik se podrazumeva jer je dobavljač jedan.
        Ok(Import(sp, "materials", "Material|Code|Density (kg/l)|Group\nDizel bazni|M1|0,835|dizel\nFAME|M2|0,883|bio\nAditiv|M3|0,9|aditiv")); Equal(835, sp.GetRequiredService<ITmsStore>().Set<Material>().First().Density15);
        Ok(Import(sp, "products", "Naziv|Šifra|Receptura|Recept br\nEvro dizel|ED|Dizel bazni 93 %; FAME 7 %; Aditiv 300 ml/m3|1")); var product = sp.GetRequiredService<ITmsStore>().Set<Product>().Single(); Equal(838.4m, product.Density15); Equal(300, product.Components.Single(c => c.IsAdditive).DosageMlPerM3);
        Contains(Step("tanks").Issues, i => i.Key == "tanks:none"); Equal(SetupState.Missing, Step("tanks").State);
        Ok(Import(sp, "tanks", "Oznaka rezervoara|Derivat|Nazivna zapremina (m³)\nT1|Dizel bazni|5000\nT2|FAME|500\nT3|Aditiv|20")); Equal(5_000_000, sp.GetRequiredService<ITmsStore>().Set<Tank>().First(t => t.Name == "T1").CapacityL);
        Contains(Step("tanks").Issues, i => i.Key == "tanks:stock"); Equal(SetupState.Partial, Step("tanks").State);
        Ok(Import(sp, "bays", "Ostrvo|Tip\nA1|utovar kamiona\nB1|istovar")); Contains(Step("arms").Issues, i => i.Text == "Ostrvo A1 nema nijednu ruku.");

        // Ruka bez rezervoara za jednu komponentu se vidi kao prepreka, a ne kao urađen korak.
        Ok(Import(sp, "arms", "Ruka|Ostrvo|Derivat|Rezervoari\nR1|A1|ED|T1, T3\nR2|B1|FAME|T2")); var arms = Step("arms"); Equal("Ruka R1 nema rezervoar za FAME, pa utovar nije moguć.", arms.Issues.Single().Text); True(arms.Issues[0].Blocks);
        Ok(Import(sp, "arms", "Ruka|Ostrvo|Derivat|Rezervoari\nR1|A1|ED|T1, T2, T3")); Equal(SetupState.Done, Step("arms").State); Equal(2, sp.GetRequiredService<ITmsStore>().Set<Arm>().Count());
        // „9.000“ se ne čita tiho kao devet litara; u tonama su tri decimale uobičajene, pa je „12.345“ jasno.
        Contains("znak za hiljade", Import(sp, "tanks", "Oznaka rezervoara|Derivat|Zapremina (L)\nT9|FAME|9.000", false).Rows.Single().Errors.Single()); Equal(0, Import(sp, "tanks", "Oznaka rezervoara|Derivat|Zapremina (t)\nT9|FAME|12.345", false).Errors);
        // Podatak koji se kasnije pokvari vraća korak unazad: kvačica se ne pamti.
        sp.GetRequiredService<ITmsStore>().Set<Tank>().First(t => t.Name == "T2").InService = false; Equal(SetupState.Partial, Step("arms").State);
    }

    [Fact(DisplayName = "postavljanje: preskače se samo ono što terminal ne mora da ima, uz razlog, a simulacija i probni utovar se ne prikazuju kao pravi")]
    public async Task Preskakanje()
    {
        using var w = World(); var setup = w.Get<SetupService>(); SetupStep Step(string key) => setup.Overview().Steps.Single(s => s.Key == key);
        Throws<TmsException>(() => setup.Skip(new("port:PresetController", "ne treba"))); Throws<TmsException>(() => setup.Skip(new("port:RailScale", " ")));
        var skip = setup.Skip(new("port:RailScale", "Nema železnice")); var ports = Step("connections"); DoesNotContain(ports.Issues, i => i.Key == "port:RailScale"); Equal(("Nema železnice", "Ana Anić"), (ports.Skipped.Single().Reason, ports.Skipped[0].By)); NotEqual(SetupState.Done, ports.State);
        setup.Unskip(skip.Id); Contains(Step("connections").Issues, i => i.Key == "port:RailScale");
        Equal(SetupState.Missing, Step("trial").State); await Load(w); var trial = Step("trial"); Equal(SetupState.Partial, trial.State); Contains(trial.Issues, i => i.Key == "trial:simulated");
    }

    // ---------- Tabele ----------
    [Fact(DisplayName = "tabele: kolona se prepozna i kada se zove drugačije, nesigurna se označi, a čovek je ispravi; upisuje se sve ili ništa")]
    public void Prepoznavanje()
    {
        using var w = World(); var import = w.Get<ImportService>(); var before = w.Store.Set<Tank>().Count();
        var table = Table("Tank name|Stored product grade|Max volume m3|Primedba\nN1|M-ED|1.5|x\nN2|M-XX|200|y"); var c = import.Inspect("tanks", table); ImportColumn Of(string h) => c.Columns.Single(x => x.Header == h);
        True(Of("Tank name") is { Field: "name", Certain: true }); True(Of("Stored product grade") is { Field: "material", Certain: false }); True(Of("Max volume m3") is { Field: "capacity", Unit: "m³" }); Null(Of("Primedba").Field); Empty(c.Missing); Equal(2, c.Rows); Equal(new[] { "1.5", "200" }, Of("Max volume m3").Samples);
        Equal(422, Throws<TmsException>(() => import.Run("tanks", table, "x", true)).StatusCode); var r = import.Run("tanks", table, "x", false); Equal((1, false), (r.Errors, r.Applied)); Equal(before, w.Store.Set<Tank>().Count());
        // Ispravka: druga kolona nosi kapacitet, a prepoznata se ne koristi.
        var wrong = Table("Naziv|Roba|Kapacitet|Radno\nN1|M-ED|ne znam|800000"); True(import.Run("tanks", wrong, "x", false).Errors == 1);
        r = import.Run("tanks", wrong, "x", true, new Dictionary<string, string> { ["capacity"] = "Radno" }); Ok(r); Equal(800_000, w.Tank("N1").CapacityL); Equal(new[] { "Kapacitet" }, r.Ignored);
        Throws<TmsException>(() => import.Run("tanks", wrong, "x", false, new Dictionary<string, string> { ["capacity"] = "Nema" })); Throws<TmsException>(() => import.Run("tanks", wrong, "x", false, new Dictionary<string, string> { ["nesto"] = "Radno" }));
        // Jedinica uz broj, tone preko gustine, i vrednosti koje ne mogu biti tačne.
        Ok(Import(w.Sp, "tanks", "Naziv|Roba|Kapacitet\nN3|M-ED|835 t\nN4|M-ED|1200 m3")); Equal((1_000_000m, 1_200_000m), (w.Tank("N3").CapacityL, w.Tank("N4").CapacityL));
        True(Import(w.Sp, "tanks", "Naziv|Roba|Kapacitet\nN5|M-ED|50", false).Errors == 1); True(Import(w.Sp, "materials", "Naziv|Gustina\nX|83", false).Errors == 1);
        True(Import(w.Sp, "products", "Naziv|Šifra|Sastav\nP|PX|Dizel ED (bazni) 50 %; FAME 20 %", false).Errors == 1); True(Import(w.Sp, "arms", "Naziv|Ostrvo|Proizvod|Rezervoari\nZ|A2|ED|T6", false).Errors == 1);
        Equal(("tanks", "arms", null), (import.Guess(Table("Rezervoar|Roba|Kapacitet")[0]), import.Guess(Table("Ruka|Ostrvo|Proizvod")[0]), import.Guess(Table("Nešto|Drugo")[0])));
    }

    // ---------- Uporedni rad ----------
    [Fact(DisplayName = "uporedni rad: razlika se objašnjava samo onim što piše u podacima, a ostalo ostaje otvoreno")]
    public void Poredjenje()
    {
        static CompareInput X(decimal legacy, decimal net, decimal gross = 0, int day = 9, bool invalid = false, bool manual = false) => new(new(2026, 3, 9), legacy, new(2026, 3, day), net, gross, invalid, manual, false, true);
        Equal((CompareState.Match, CompareCause.None), ParallelRun.Explain(X(8005, 8000), 0.1m)); Equal(CompareCause.OtherDay, ParallelRun.Explain(X(8000, 8000, day: 10), 0.1m).Cause); Equal(CompareCause.GrossInsteadOfNet, ParallelRun.Explain(X(8100, 8000, 8100), 0.1m).Cause);
        Equal((CompareState.Open, CompareCause.InvalidMeasurement), ParallelRun.Explain(X(7000, 8000, invalid: true), 0.1m)); Equal((CompareState.Open, CompareCause.Unknown), ParallelRun.Explain(X(7000, 8000), 0.1m));

        using var w = World(); var cutover = w.Get<CutoverService>(); var diesel = w.Store.Set<Product>().First(p => p.Code == "ED"); var s = w.Store.Set<Shipment>().Where(x => x.Type == ShipmentType.TruckLoading).OrderBy(x => x.Id).Take(3).ToList();
        void Tx(Shipment x, int day, decimal net, decimal gross, bool reversed = false) => w.Store.Add(new Transaction { Reference = $"{x.Id}-{day}", ShipmentId = x.Id, Direction = TransactionDirection.Dispatch, ProductId = diesel.Id, NetVolumeL15 = net, GrossVolumeL = gross, EndedUtc = new(2026, 3, day, 12, 0, 0, DateTimeKind.Utc), Reversed = reversed });
        Tx(s[0], 9, 8000, 8024); Tx(s[1], 9, 5000, 5015); Tx(s[2], 9, 3000, 3009);
        Ok(Import(w.Sp, "movements", $"Datum|Broj naloga|Roba|Količina (m3)|Otpremnica\n09.03.2026|{s[0].Number}|ED|8|1\n2026-03-09|{s[1].Number}|ED|4|2\n2026-03-09|STARI-9|ED|2|3"));
        var c = cutover.Compare(new(2026, 3, 9), new(2026, 3, 9)); Equal((3, 1, 0, 3), (c.LegacyRows, c.Matched, c.Explained, c.Open)); Equal("Nema ga u TMS-u.", c.Rows.Single(r => r.Number == "STARI-9").Explanation); Equal(1000, c.Rows.Single(r => r.Number == s[1].Number).Difference); Equal(CompareCause.OnlyTms, c.Rows.Single(r => r.LegacyL == 0).Cause);
        var day = c.Totals.Single(); Equal((14_000m, 16_000m, 3), (day.LegacyL, day.TmsL15, day.Open));
        // Ponovljen uvoz istog fajla ne udvaja promet, a poređenje ne menja zalihe ni naloge.
        var again = Import(w.Sp, "movements", $"Datum|Broj naloga|Roba|Količina (m3)|Otpremnica\n09.03.2026|{s[0].Number}|ED|8|1"); Equal(1, again.Same); Equal(3, w.Store.Set<LegacyMovement>().Count());
        Equal(3, cutover.ClearDay(new(2026, 3, 9))); Throws<TmsException>(() => cutover.ClearDay(new(2026, 3, 9))); Throws<TmsException>(() => cutover.Compare(new(2026, 3, 9), new(2026, 3, 1)));
    }

    [Fact(DisplayName = "prelazak: uslov koji podaci pobijaju ne može da se potvrdi, a potvrđen koji prestane da važi se prijavljuje")]
    public void Prelazak()
    {
        using var w = World(); var c = w.Get<CutoverService>(); var ex = Throws<TmsException>(() => c.Confirm(new("live", true, null, 0))); Equal(409, ex.StatusCode); StartsWith("U simulaciji:", ex.Details.Single());
        c.Confirm(new("backup", true, "vraćeno na probni server", 0)); var x = c.View().Items.Single(i => i.Key == "backup"); Equal((true, "Ana Anić", "vraćeno na probni server"), (x.Confirmed, x.By, x.Note)); Throws<TmsException>(() => c.Confirm(new("backup", false, null, x.Version + 5))); c.Confirm(new("backup", false, null, x.Version)); False(c.View().Ready);
        var own = c.AddCondition(new("Obaveštena vatrogasna jedinica")); Contains(c.View().Items, i => i.Own && i.Title == own.Title); Throws<TmsException>(() => c.Remove(c.View().Items.Single(i => i.Key == "backup").Id, 1)); c.Remove(own.Id, own.Version);
        // Obuka: potvrdi se kada je svaki operater položio, a novi operater to ponovo otvori.
        var role = w.Store.Add(new Role { Name = "Operater", Permissions = { Permissions.LoadingOperate } }); var user = w.Store.Add(new User { Username = "o1", FirstName = "O", LastName = "Jedan", RoleId = role.Id });
        Throws<TmsException>(() => c.Confirm(new("training", true, null, 0))); w.Store.Add(new TrainingRun { Exercise = Exercises.Regular, UserId = user.Id, Status = TrainingStatus.Passed }); c.Confirm(new("training", true, null, 0)); Empty(c.Broken());
        w.Store.Add(new User { Username = "o2", FirstName = "O", LastName = "Dva", RoleId = role.Id }); Equal("training", c.Broken().Single().Key); Contains(w.Get<AttentionService>().List(), a => a.Code == "cutover");
    }

    // ---------- Obuka ----------
    private static T In<T>(TrainingSession s, Func<IServiceProvider, T> work) { using var scope = s.Services.CreateScope(); var op = scope.ServiceProvider.GetRequiredService<IOperatorContext>(); op.Name = s.Person; op.UserId = s.TraineeId; foreach (var r in TrainingService.Rights) op.Permissions.Add(r); return work(scope.ServiceProvider); }
    private static async Task Card(TrainingSession s, CardReader reader, int? bay = null) => await In(s, sp => { var x = sp.GetRequiredService<ITmsStore>(); var v = x.Get<Vehicle>(x.Get<Shipment>(s.ShipmentId).VehicleId!.Value); return sp.GetRequiredService<FieldEventService>().OnCardReadAsync(reader, x.Get<TransportUnit>(v.TruckId).TagSerial!, bay); });
    private static int Bay(TrainingSession s) => In(s, sp => sp.GetRequiredService<ITmsStore>().Set<QueueEntry>().First(e => e.ShipmentId == s.ShipmentId).BayId!.Value);
    private static Task Start(TrainingSession s) => In(s, sp => sp.GetRequiredService<LoadingService>().StartAsync(Bay(s), 1, s.ShipmentId));
    private static async Task Wait(TestWorld w, int seconds) { for (var i = 0; i < seconds; i++) { w.Clock.Now = w.Clock.Now.AddSeconds(1); await w.Get<TrainingService>().TickAsync(); } }
    private static async Task ToBay(TestWorld w, TrainingSession s) { await In(s, sp => sp.GetRequiredService<QueueService>().EnqueueAsync(s.ShipmentId, false)); await Wait(w, 3); await Card(s, CardReader.EntryBarrier); await Card(s, CardReader.Island, Bay(s)); }
    private static async Task Leave(TestWorld w, TrainingSession s) { await Wait(w, 60); await Card(s, CardReader.DocumentDesk); await Wait(w, 2); }
    [Theory(DisplayName = "izmišljeni terminal: zapisi o obuci se čitaju, i položeni i nepoloženi"), InlineData("sr"), InlineData("en")]
    public void Primer(string language)
    {
        using var sp = Bare(); SeedData.Run(sp, language); DemoTerminal.Run(sp, language); DemoFeatures.Run(sp, language);
        var runs = sp.GetRequiredService<ITmsStore>().Set<TrainingRun>().ToList(); Equal(3, runs.Count); Contains(runs, r => r.Status == TrainingStatus.Passed); Contains(runs, r => r.Status == TrainingStatus.Failed);
    }

    private static async Task Load(TestWorld w)
    {
        var s = w.Store.Set<Shipment>().First(x => x.Type == ShipmentType.TruckLoading && x.Status == ShipmentStatus.Created); w.Store.Add(new Transaction { Reference = "probni", ShipmentId = s.Id, Direction = TransactionDirection.Dispatch, CompletedNormally = true, MeasurementValid = true, NetVolumeL15 = 1 }); await Task.CompletedTask;
    }
    private static TrainingSession Begin(TestWorld w, string exercise, out int id) { id = w.Get<TrainingService>().Start(exercise, "sr").RunId; return w.Get<ITrainingGround>().Find(id)!; }

    [Theory(DisplayName = "vežba: ceo ispravan put se prepozna iz podataka i polaže bez ijedne greške")]
    [InlineData("regular")] [InlineData("arm-stop")] [InlineData("quality")] [InlineData("credit")] [InlineData("permit")] [InlineData("ticket")]
    public async Task IspravanPut(string key)
    {
        using var w = World(); var t = w.Get<TrainingService>(); var s = Begin(w, key, out var id); Shipment Own() => In(s, sp => sp.GetRequiredService<ITmsStore>().Get<Shipment>(s.ShipmentId));
        if (key is "credit" or "permit") await ThrowsAsync<TmsException>(() => In(s, sp => sp.GetRequiredService<QueueService>().EnqueueAsync(s.ShipmentId, false)));
        if (key == "quality") { await ToBay(w, s); await ThrowsAsync<TmsException>(() => Start(s)); In(s, sp => { var q = sp.GetRequiredService<QualityService>(); return q.Decide(sp.GetRequiredService<ITmsStore>().Set<QualityTest>().Single(x => x.CertificateNumber == "LAB-TRAIN-1").Id, true, null, false); }); }
        if (key == "credit") In(s, sp => sp.GetRequiredService<LiftingService>().Waive(s.ShipmentId, "Uplata stiže sutra"));
        if (key == "permit") In(s, sp => sp.GetRequiredService<CredentialService>().Save(new Credential { TypeId = int.Parse(s.Before["type"]), SubjectId = Own().DriverId!.Value, Number = "TT-777", ValidUntil = DateOnly.Parse(s.Before["until"]) }));
        if (key != "quality") await ToBay(w, s); await Start(s); await Wait(w, 60);
        if (key is "arm-stop" or "ticket")
        {
            Equal(ShipmentStatus.Error, Own().Status);
            if (key == "ticket") In(s, sp => sp.GetRequiredService<ShipmentService>().ReverseTransaction(sp.GetRequiredService<ITmsStore>().Set<Transaction>().Single(x => x.ShipmentId == s.ShipmentId).Id));
            await In(s, sp => sp.GetRequiredService<ShipmentService>().SetStatusAsync(s.ShipmentId, ShipmentStatus.PartiallyLoaded)); await Wait(w, 1); await Start(s);
        }
        await Leave(w, s); if (key == "regular") await Card(s, CardReader.ExitGate);
        var c = t.Current(id); True(c.Complete, string.Join("; ", c.Steps.Where(x => !x.Done).Select(x => x.Key)) + $" nalog: {Own().Status} {Own().ErrorText}"); Empty(c.Mistakes); Equal(100, c.Score);
        var r = t.Finish(id, false); Equal((TrainingStatus.Passed, 100), (r.Status, r.Score)); Null(w.Get<ITrainingGround>().Find(id)); True(t.Overview(false).Exercises.Single(e => e.Key == key).Passed);
    }

    [Fact(DisplayName = "vežba: prečica se broji kao greška, pomoć skida poene, a posle vežbe piše šta ponoviti")]
    public void Precica()
    {
        using var w = World(); var t = w.Get<TrainingService>(); var s = Begin(w, "credit", out var id);
        In(s, sp => { var a = sp.GetRequiredService<ITmsStore>().Set<CreditAccount>().Single(); var copy = Audit.Copy(a); copy.Limit = 900_000_000; return sp.GetRequiredService<LiftingService>().Save(copy); });
        var c = t.Current(id); Single(c.Mistakes); Null(c.Steps[0].Hint); NotNull(t.Hint(id, "waiver").Steps[0].Hint);
        var r = t.Finish(id, false); Equal(TrainingStatus.Failed, r.Status); Contains(r.Advice, a => a.Guide == "kredit" && a.Text.StartsWith("Ponovite:")); Contains(r.Advice, a => a.Text.StartsWith("Vežba je stala kod koraka:"));
        s = Begin(w, "quality", out id); In(s, sp => { var x = Audit.Copy(sp.GetRequiredService<ITmsStore>().Set<Tank>().First(k => k.Name == "T1")); x.RequiresRelease = false; return sp.GetRequiredService<MasterDataService>().Save(x); }); Single(t.Current(id).Mistakes); Equal(TrainingStatus.Abandoned, t.Finish(id, true).Status);
        Equal(70, TrainingScore.Of(5, 5, 2, 1)); True(TrainingScore.Passed(5, 5, 70)); False(TrainingScore.Passed(5, 4, 100));
    }

    [Fact(DisplayName = "vežba: ne menja nijedan pravi podatak ni opremu, tuđa vežba se ne vidi, a zapis o vežbi ostaje")]
    public async Task Izolovano()
    {
        using var w = World(); var t = w.Get<TrainingService>(); string Real() => JsonSerializer.Serialize(new { a = w.Store.Set<Shipment>().ToList(), b = w.Store.Set<Transaction>().ToList(), c = w.Store.Set<Sublot>().ToList(), d = w.Store.Set<Tank>().ToList(), e = w.Store.Set<QueueEntry>().ToList(), f = w.Store.Set<Order>().ToList(), g = w.Store.Set<Document>().ToList(), h = w.Store.Set<ErpPosting>().ToList(), i = w.Store.Set<User>().ToList(), j = w.Store.Set<LogEntry>().ToList() });
        var before = Real(); var plant = w.Get<Tms.Infrastructure.Simulation.SimulatedPlant>(); var volumes = JsonSerializer.Serialize(plant.TankVolumes); var s = Begin(w, "regular", out var id);
        NotSame(w.Store, s.Services.GetRequiredService<ITmsStore>()); NotSame(plant, s.Services.GetRequiredService<Tms.Infrastructure.Simulation.SimulatedPlant>()); NotSame(w.Get<IPresetController>(), s.Services.GetRequiredService<IPresetController>());
        await ToBay(w, s); await Start(s); Empty(plant.Runs); await Leave(w, s); Equal(before, Real()); Equal(volumes, JsonSerializer.Serialize(plant.TankVolumes)); True(In(s, sp => sp.GetRequiredService<ITmsStore>().Set<Transaction>().Any(x => x.ShipmentId == s.ShipmentId)));
        Throws<TmsException>(() => t.Start("credit", "sr")); var op = w.Get<IOperatorContext>(); op.UserId = 8; Throws<TmsException>(() => t.Current(id)); Empty(t.Overview(false).Runs); Single(t.Overview(true).Runs); op.UserId = 7;
        // Napuštena vežba se zatvara sama, a posle ponovnog pokretanja servisa zapis ne ostaje „u toku“.
        w.Clock.Now = w.Clock.Now.AddHours(3); await t.TickAsync(); Null(w.Get<ITrainingGround>().Find(id)); NotEqual(TrainingStatus.Running, w.Store.Get<TrainingRun>(id).Status);
        var lost = w.Store.Add(new TrainingRun { Exercise = "regular", UserId = 7 }); await new OnboardingFeature(w.Get<SetupService>(), w.Get<CutoverService>(), t, new TrainingClock(), w.Store, w.Get<TerminalService>()).TickAsync(); Equal(TrainingStatus.Abandoned, lost.Status);
    }

    [Theory(DisplayName = "vežba: odbija se čim je makar jedan priključak pravi; samo AI model sme da bude pravi")]
    [InlineData("Printer", false)] [InlineData("Email", false)] [InlineData("Excise", false)] [InlineData("Webhook", false)] [InlineData("Assistant", true)]
    public void Zabrana(string port, bool allowed)
    {
        using var w = World(new() { [$"Integration:{port}"] = "Production" }); var t = w.Get<TrainingService>();
        if (allowed) { Null(t.Overview(false).Refusal); t.Start("regular", "sr"); return; }
        NotNull(t.Overview(false).Refusal); Equal(409, Throws<TmsException>(() => t.Start("regular", "sr")).StatusCode); Equal(409, Throws<TmsException>(() => w.Get<ITrainingGround>().Open(7, "Ana", "sr")).StatusCode); Empty(w.Store.Set<TrainingRun>());
    }
    [Fact(DisplayName = "vežba: nijedan priključak nije izostavljen iz zabrane, a vežba u toku se prekida kada servis više nije u simulaciji")]
    public async Task ZabranaSvih()
    {
        using var w = World(); var ground = w.Get<ITrainingGround>(); var modes = w.Get<IntegrationModes>(); Begin(w, "regular", out var id);
        foreach (var port in InfrastructureRegistration.PortNames.Where(p => p != "Assistant")) { Null(ground.Refusal()); modes.Ports[port] = IntegrationMode.Production; NotNull(ground.Refusal()); modes.Ports[port] = IntegrationMode.Simulation; }
        modes.Ports["PresetController"] = IntegrationMode.Production; await w.Get<TrainingService>().TickAsync(); Null(ground.Find(id)); Equal(TrainingStatus.Abandoned, w.Store.Get<TrainingRun>(id).Status);
    }

    [Fact(DisplayName = "vežba preko API-ja: isti ekrani rade nad probnim terminalom, a ono što nije deo vežbe se odbija i ne stiže do pravih podataka")]
    public async Task PrekoApija()
    {
        const string password = "probna-Lozinka-17";
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Seed:Language", "sr").UseSetting("Integration:Mode", "Simulation").UseSetting("Security:InitialAdminPassword", password).UseSetting("Security:Password:ChangeOnFirstLogin", "false"));
        using var client = app.CreateClient(); client.DefaultRequestHeaders.Add("X-Tms-Client", "web"); (await client.PostAsJsonAsync("/api/auth/login", new { username = "admin", password })).EnsureSuccessStatusCode();
        async Task<JsonElement> Json(HttpMethod m, string path, object? body = null, int? training = null, HttpStatusCode expect = HttpStatusCode.OK) { using var q = new HttpRequestMessage(m, path); if (body is not null) q.Content = JsonContent.Create(body); if (training is { } id) q.Headers.Add(TrainingRequests.Header, id.ToString()); using var r = await client.SendAsync(q); var text = await r.Content.ReadAsStringAsync(); True(r.StatusCode == expect, $"{m} {path}: {(int)r.StatusCode} {text}"); return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement; }
        int Orders(JsonElement x) => x.GetArrayLength(); var real = Orders(await Json(HttpMethod.Get, "/api/orders")); var run = (await Json(HttpMethod.Post, "/api/training", new { exercise = "regular" })).GetProperty("runId").GetInt32(); var shipment = (await Json(HttpMethod.Get, $"/api/training/{run}/current")).GetProperty("shipmentId").GetInt32();
        Contains("TRAIN-1", (await Json(HttpMethod.Get, "/api/orders", training: run)).GetRawText()); DoesNotContain("TRAIN-1", (await Json(HttpMethod.Get, "/api/orders")).GetRawText()); Contains("TRAIN-1", (await Json(HttpMethod.Get, $"/api/orders?training={run}")).GetRawText());
        Equal("vezba", (await Json(HttpMethod.Get, "/api/auth/me", training: run)).GetProperty("username").GetString()); await Json(HttpMethod.Post, $"/api/shipments/{shipment}/enqueue", new { topPriority = false }, run);
        True((await Json(HttpMethod.Get, $"/api/training/{run}/current")).GetProperty("steps")[0].GetProperty("done").GetBoolean()); Equal(real, Orders(await Json(HttpMethod.Get, "/api/orders")));
        foreach (var (method, path) in new[] { (HttpMethod.Post, "/api/users"), (HttpMethod.Post, "/api/equipment"), (HttpMethod.Post, "/api/setup/cutover"), (HttpMethod.Put, "/api/terminal"), (HttpMethod.Post, "/api/assistant/tasks") }) await Json(method, path, new { }, run, HttpStatusCode.Conflict);
        await Json(HttpMethod.Get, "/api/orders", training: run + 100, expect: HttpStatusCode.Conflict); await Json(HttpMethod.Post, $"/api/training/{run}/finish", new { abandon = true }); await Json(HttpMethod.Get, "/api/orders", training: run, expect: HttpStatusCode.Conflict);
        // Postavljanje i uputstva na engleskom, bez ijednog srpskog slova u tekstu servisa.
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en"); var setup = (await Json(HttpMethod.Get, "/api/setup")).GetProperty("steps"); DoesNotContain("Nema ", setup.EnumerateArray().SelectMany(s => s.GetProperty("issues").EnumerateArray()).Select(i => i.GetProperty("text").GetString()).Aggregate("", (a, b) => a + b)); Equal("Connect a device", (await Json(HttpMethod.Get, "/api/guides?q=how%20do%20I%20connect%20a%20device"))[0].GetProperty("title").GetString());
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Tank;Product;Capacity (m3)\nX1;M-ED;100\n")) { Headers = { ContentType = new("application/octet-stream") } }; using var up = await client.PostAsync("/api/setup/import/tanks/columns?fileName=a.csv", file); var columns = await up.Content.ReadFromJsonAsync<JsonElement>(); Equal("capacity", columns.GetProperty("columns")[2].GetProperty("field").GetString());
        using var file2 = new ByteArrayContent(Encoding.UTF8.GetBytes("Tank;Product;Capacity (m3)\nX1;M-ED;100\n")) { Headers = { ContentType = new("application/octet-stream") } }; using var wr = await client.PostAsync("/api/setup/import/tanks?fileName=a.csv&apply=true&map=" + Uri.EscapeDataString("{\"capacity\":\"Capacity (m3)\"}"), file2); True((await wr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("applied").GetBoolean());
        await Json(HttpMethod.Get, "/api/setup/compare?from=2026-12-01&to=2026-12-31"); await Json(HttpMethod.Get, "/api/setup/cutover"); await Json(HttpMethod.Get, "/api/training");
    }

    // ---------- Uputstva i pomoćnik ----------
    [Fact(DisplayName = "uputstva: svaka strana postoji na oba jezika, pitanje „kako da“ nalazi pravu, a vežbe vode samo na strane koje postoje")]
    public void Uputstva()
    {
        Equal(GuideBook.All.Count, GuideBook.All.Select(g => g.Id).Distinct().Count()); All(GuideBook.All, g => { True(g.Sr.Steps.Count == g.En.Steps.Count && g.Sr.Steps.Count is >= 3 and <= 6, g.Id); All(new[] { g.Sr.Title, g.Sr.When, g.Sr.Watch, g.En.Title, g.En.When, g.En.Watch }, x => NotEqual("", x)); DoesNotMatch("[čćžšđČĆŽŠĐ]", JsonSerializer.Serialize(g.En, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); });
        foreach (var r in GuideBook.Roles) True(GuideBook.All.Any(g => g.Role == r)); var ids = GuideBook.All.Select(g => g.Id).ToHashSet(); All(Exercises.All.SelectMany(e => e.Steps), s => Contains(s.Guide, ids));
        foreach (var (q, id) in new[] { ("Kako da upišem dozvolu vozača?", "dozvole"), ("kako da dodam korisnika", "korisnik"), ("ruka je stala usred točenja", "prekid"), ("kupac prekoračio kredit", "kredit"), ("how do I release product after the laboratory", "kvalitet"), ("uvoz iz Excela", "uvoz"), ("rezervna kopija", "kopija") }) True(GuideBook.Find(q)[0].Id == id, $"{q}: {GuideBook.Find(q)[0].Id}");
        Empty(GuideBook.Find("xyzqw")); Equal(GuideBook.All.Count, GuideBook.Find(" ").Count);
    }

    private sealed class Model : IAssistantModel
    {
        public string? Unavailable { get; set; } public string Reply = "";
        public IAssistantTalk Start(ModelAsk ask) => new Talk(Reply);
        private sealed class Talk(string reply) : IAssistantTalk { public Task<ModelTurn> NextAsync(IReadOnlyList<ModelResult> results, CancellationToken ct = default) => Task.FromResult(new ModelTurn(reply, Array.Empty<ModelCall>(), "probni", 1, 1)); }
    }
    private static async Task<AiTask> Ask(TestWorld w, AiTaskInput input) { var t = w.Get<AssistantService>().Create(input, "sr"); var op = w.Get<IOperatorContext>(); while (await w.Get<AssistantPump>().RunOnceAsync()) { } op.Name = "Ana Anić"; return w.Store.Get<AiTask>(t.Id); }

    [Fact(DisplayName = "pomoćnik: spisak postaje predlog koji ništa ne upisuje dok ga čovek ne prihvati, sa modelom i bez njega")]
    public async Task SpisakUPredlog()
    {
        foreach (var ai in new[] { false, true })
        {
            var model = new Model { Unavailable = ai ? null : "AI model nije podešen.", Reply = JsonSerializer.Serialize(new { lists = new[] { new { kind = "tanks", columns = new[] { "Rezervoar", "Roba", "Kapacitet (m3)" }, rows = new[] { new[] { "N1", "M-ED", "500" }, new[] { "N2", "Kerozin", "500" } }, unclear = "drugi red" } } }) };
            using var w = new TestWorld(s => s.AddSingleton<IAssistantModel>(model)); var op = w.Get<IOperatorContext>(); op.Name = "Ana Anić"; op.UserId = 7; foreach (var p in Permissions.All) op.Permissions.Add(p.Key);
            var t = await Ask(w, new(AiKind.SetupList, "| Rezervoar | Roba | Kapacitet (m3) |\n|---|---|---|\n| N1 | M-ED | 500 |\n| N2 | Kerozin | 500 |")); Equal(AiTaskStatus.Done, t.Status); Equal(!ai, t.ByRules); var p1 = w.Store.Set<AiProposal>().Single(p => p.TaskId == t.Id); Equal(AiProposalKind.SetupImport, p1.Kind); Contains(p1.Findings, f => f.StartsWith("Red 3:")); DoesNotContain(w.Store.Set<Tank>(), x => x.Name == "N1");
            var proposals = w.Get<ProposalService>(); Equal(422, (await ThrowsAsync<TmsException>(() => proposals.AcceptAsync(p1.Id, null))).StatusCode); DoesNotContain(w.Store.Set<Tank>(), x => x.Name == "N1");
            await proposals.AcceptAsync(p1.Id, JsonSerializer.SerializeToElement(new { kind = "tanks", columns = new[] { "Rezervoar", "Roba", "Kapacitet (m3)" }, rows = new[] { new[] { "N1", "M-ED", "500" } } })); Equal(500_000, w.Tank("N1").CapacityL); True(p1.Edited);
            op.Permissions.Remove(Permissions.MasterEdit); Throws<TmsException>(() => w.Get<AssistantService>().Create(new(AiKind.SetupList, "a;b"), "sr"));
        }
    }

    [Fact(DisplayName = "pomoćnik: bez modela na „kako da“ odgovara iz uputstva sa vezom na stranu, a postavljanje i vežbe čita iz podataka")]
    public async Task Upiti()
    {
        var model = new Model { Unavailable = "AI model nije podešen." }; using var w = new TestWorld(s => s.AddSingleton<IAssistantModel>(model)); var op = w.Get<IOperatorContext>(); op.Name = "Ana Anić"; op.UserId = 7; foreach (var p in Permissions.All) op.Permissions.Add(p.Key);
        var t = await Ask(w, new(AiKind.Question, "Kako da upišem dozvolu vozača?")); Equal("/uputstva?strana=dozvole", t.Sources.Single().Route); Contains("Prepi", t.Sources[0].Table);
        Equal("/postavljanje", (await Ask(w, new(AiKind.Question, "Šta nedostaje za postavljanje terminala?"))).Sources.Single().Route); w.Store.Add(new TrainingRun { Exercise = "credit", UserId = 7, Person = "Ana Anić", Status = TrainingStatus.Failed, Mistakes = { "limit" } });
        t = await Ask(w, new(AiKind.Question, "Šta da ponovim posle vežbe?")); Equal("Vežbe", t.Sources.Single().Title); DoesNotContain("Ana", t.Sources[0].Table); Contains("Ponovite", t.Sources[0].Table); DoesNotContain("the", (await Ask(w, new(AiKind.Question, "kako se uvozi tabela"))).Sources.Single().Table);
        Equal(new[] { "postavljanje", "uputstvo", "vezbe" }, w.Get<IEnumerable<IFeature>>().OfType<OnboardingFeature>().Single().Tools().Select(x => x.Name).OrderBy(x => x));
    }

    [Fact(DisplayName = "prevod: svaki tekst vežbi, uvoza, postavljanja i prelaska ima engleski")]
    public void Prevod()
    {
        using var sp = Bare(); using var w = World(); var texts = new List<string>(); foreach (var e in Exercises.All) { texts.AddRange(new[] { e.Title, e.About }); texts.AddRange(e.Steps.SelectMany(s => new[] { s.Text, s.Hint })); texts.AddRange(e.Mistakes.Select(m => m.Text)); texts.Add(w.Get<TrainingService>().Start(e.Key, "sr") is var c ? c.Task : ""); w.Get<TrainingService>().Finish(c.RunId, true); }
        foreach (var k in ImportService.Kinds) { texts.Add(k.Title); texts.AddRange(k.Fields.SelectMany(f => new[] { f.Label, f.Hint }).OfType<string>()); }
        foreach (var o in new[] { sp.GetRequiredService<SetupService>().Overview(), w.Get<SetupService>().Overview() }) foreach (var s in o.Steps) { texts.Add(s.Title); texts.Add(s.Why); texts.AddRange(s.Issues.Select(i => i.Text)); texts.AddRange(s.Facts.Where(f => f.Contains(':'))); }
        foreach (var i in w.Get<CutoverService>().View().Items) { texts.AddRange(new[] { i.Title, i.Why }); if (i.Evidence is { } x) texts.Add(x); } texts.AddRange(Enum.GetValues<CompareCause>().Select(CutoverService.Text)); texts.AddRange(w.Store.Set<TrainingRun>().ToList().SelectMany(r => TrainingService.Advice(r)).Select(a => a.Text)); texts.AddRange(OnboardingFeature.Permissions.Select(p => p.Description));
        var same = new[] { "Terminal", "Partner" }; var missing = texts.Distinct().Where(x => !same.Contains(x) && (MessageCatalog.Translate(x, "en") == x || System.Text.RegularExpressions.Regex.IsMatch(MessageCatalog.Translate(x, "en"), "[čćžšđ]"))).Where(x => x is not ("PIN" or "Status" or "ADR")).ToList(); True(missing.Count == 0, string.Join("\n", missing));
    }
}
