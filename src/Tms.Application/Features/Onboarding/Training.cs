using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Točenje u toku na probnom terminalu.</summary>
public record TrainingFlow(int ArmId, string Reference, decimal Loaded, decimal Target);

/// <summary>
/// Odvojen probni terminal za jednu vežbu: svoje skladište u memoriji, svoja simulirana oprema i izmišljeni podaci. Sa pravim podacima i
/// opremom nema ništa zajedničko, pa vežba ne može da ih promeni.
/// </summary>
public abstract class TrainingSession : IDisposable
{
    public int RunId { get; set; }
    public int UserId { get; init; }
    public string Person { get; init; } = "";
    public string Language { get; init; } = "sr";
    public DateTime LastUsedUtc { get; set; }
    /// <summary>Nalog na kome se radi vežba, u probnom skladištu.</summary>
    public int ShipmentId { get; set; }
    /// <summary>Korisnik vežbe u probnom skladištu.</summary>
    public int TraineeId { get; set; }
    public string Task { get; set; } = "";
    /// <summary>Ubačen problem se dešava jednom.</summary>
    public bool Injected { get; set; }
    /// <summary>Zatečene vrednosti po kojima se prepoznaje prečica umesto rešenja.</summary>
    public Dictionary<string, string> Before { get; } = new();
    public abstract IServiceProvider Services { get; }
    public abstract IReadOnlyList<TrainingFlow> Flows();
    public abstract void Fail(int armId, string fault, bool invalidMeasurement);
    public abstract void Dispose();
}

/// <summary>Pravi i čuva probne terminale. Jedino mesto na kome probni terminal može da nastane, pa je i zabrana ovde.</summary>
public interface ITrainingGround
{
    /// <summary>Zašto vežbe nisu dozvoljene; null kada je servis ceo u simulaciji.</summary>
    string? Refusal();
    TrainingSession Open(int userId, string person, string language);
    void Keep(TrainingSession session);
    TrainingSession? Find(int runId);
    IReadOnlyList<TrainingSession> All();
    void Close(int runId);
    /// <summary>Pomera probni terminal za zadato vreme: točenje, merni listići, red čekanja.</summary>
    Task AdvanceAsync(TrainingSession session, decimal seconds, CancellationToken ct = default);
}

/// <summary>Ono što vežba proverava, pročitano iz probnog skladišta.</summary>
public sealed class TrainingScene
{
    public TrainingSession Session { get; } public ITmsStore Store { get; } public IServiceProvider Services { get; }
    public TrainingScene(TrainingSession session, IServiceProvider services) { Session = session; Services = services; Store = services.GetRequiredService<ITmsStore>(); }
    public Shipment Shipment => Store.Get<Shipment>(Session.ShipmentId);
    public List<Transaction> Loads => Store.Set<Transaction>().Where(t => t.ShipmentId == Session.ShipmentId && !t.Reversed).ToList();
    public QueueEntry? Entry => Store.Set<QueueEntry>().Where(e => e.ShipmentId == Session.ShipmentId).OrderByDescending(e => e.Id).FirstOrDefault();
    public bool Queued => Entry is { Status: not (QueueStatus.Removed or QueueStatus.TimedOut) };
    public bool AtBay => Entry is { Status: QueueStatus.AtBay or QueueStatus.Loading or QueueStatus.Loaded or QueueStatus.DocumentsIssued or QueueStatus.Completed };
    public bool Started => Store.Set<MeterAuthorization>().Any(a => a.ShipmentId == Session.ShipmentId);
    /// <summary>Sve je zaista utočeno i izmereno, a ne samo označeno kao utovareno.</summary>
    public bool FullyLoaded => Shipment is { Status: ShipmentStatus.Loaded or ShipmentStatus.Processed } s && Loads is { Count: > 0 } tx && tx.All(t => t.MeasurementValid && !t.Manual) && s.Originals().All(x => x.LoadedQuantity >= x.OrderedQuantity - 50);
    public bool Processed => Shipment.Status == ShipmentStatus.Processed;
    public DateTime Now => Services.GetRequiredService<Journal>().Now;
}

/// <param name="Done">Korak se proverava iz podataka probnog terminala, ne pitanjem da li je urađen.</param>
public sealed record TrainingStep(string Key, string Text, string Hint, string Route, string Guide, Func<TrainingScene, bool> Done);
public sealed record TrainingMistake(string Key, string Text, Func<TrainingScene, bool> Made);
public sealed record Exercise(string Key, string Title, string About, int Minutes, TrainingStep[] Steps, TrainingMistake[] Mistakes, Action<TrainingScene> Prepare, Action<TrainingScene>? Inject = null);

public static class Exercises
{
    public const string Regular = "regular"; private const string Orders = "/nalozi", Flow = "/vozac";
    private static readonly TrainingStep Queue = new("queue", "Nalog je u redu čekanja.", "Otvorite nalog i dodajte ga u red. Ako nešto nije u redu, program piše šta.", Orders, "red", s => s.Queued);
    private static readonly TrainingStep Bay = new("bay", "Vozilo je na ostrvu.", "Na ekranu Tok vozila očitajte karticu na ulaznoj rampi, pa na ostrvu koje je dodeljeno.", Flow, "tok-vozila", s => s.AtBay);
    private static readonly TrainingStep Loaded = new("loaded", "Sva roba je utočena i izmerena.", "Na ekranu Tok vozila odobrite svaku komoru i sačekajte da točenje završi.", Flow, "tok-vozila", s => s.FullyLoaded);
    private static readonly TrainingStep Papers = new("papers", "Papiri su izdati i nalog je zaključen.", "Očitajte karticu na mestu za dokumenta, ili na nalogu promenite status u Obrađeno.", Flow, "otpremnica", s => s.Processed && s.FullyLoaded);
    private static TrainingMistake Manual() => new("manual", "Količina je uneta rukom iako oprema radi.", s => s.Loads.Any(t => t.Manual));

    /// <summary>Jedna porudžbina i nalog napravljeni samo za vežbu, sa jednom komorom dizela od 8.000 litara.</summary>
    private static void Order(TrainingScene s, string customer = "2002")
    {
        var vehicle = s.Store.Set<Vehicle>().OrderBy(v => v.Id).First(); var driver = s.Store.Set<Person>().Where(p => p.CarrierId == vehicle.CarrierId).OrderBy(p => p.Id).First(); var diesel = s.Store.Set<Product>().First(p => p.Code == "ED"); var buyer = s.Store.Set<Company>().First(c => c.ExternalId == customer);
        var order = s.Services.GetRequiredService<OrderService>().Save(new Order { Type = OrderType.Sales, ExternalId = "TRAIN-1", PartnerId = buyer.Id, ProductId = diesel.Id, Quantity = 8000, UnitPrice = 1150 });
        var shipment = new Shipment { Type = ShipmentType.TruckLoading, ExternalId = "TRAIN-1", CarrierId = vehicle.CarrierId, VehicleId = vehicle.Id, DriverId = driver.Id, Segments = { new Segment { CompartmentNo = 1, OrderId = order.Id, OrderedQuantity = 8000 } } };
        s.Session.ShipmentId = s.Services.GetRequiredService<ShipmentService>().Create(shipment).Id;
    }
    private static Tank Source(TrainingScene s) => s.Store.Set<Tank>().First(t => t.Name == "T1");
    private static void Halfway(TrainingScene s, string fault, bool invalid)
    {
        if (s.Session.Injected || s.Session.Flows().FirstOrDefault(f => f.Target > 0 && f.Loaded >= f.Target / 2) is not { } flow) return;
        s.Session.Injected = true; s.Session.Fail(flow.ArmId, fault, invalid);
    }
    private static CreditAccount? Credit(TrainingScene s) => s.Store.Set<CreditAccount>().FirstOrDefault();

    public static readonly Exercise[] All =
    {
        new(Regular, "Redovan utovar", "Vozilo prolazi ceo put: od naloga do izlaza sa papirima. Ovu vežbu položite prvu.", 10, new[]
        {
            Queue, Bay, new TrainingStep("start", "Točenje je odobreno.", "Na ekranu Tok vozila izaberite ostrvo i komoru, pa odobrite točenje.", Flow, "tok-vozila", s => s.Started), Loaded, Papers,
            new TrainingStep("exit", "Vozilo je izašlo.", "Očitajte karticu na izlaznoj rampi.", Flow, "tok-vozila", s => s.Entry?.Status == QueueStatus.Completed)
        }, new[] { Manual() }, s => { Order(s); s.Session.Task = $"Otpremite nalog {s.Shipment.Number}: 8.000 L dizela, jedna komora."; }),

        new("arm-stop", "Ruka staje usred točenja", "Uzemljenje se prekida i točenje staje. Treba dotočiti ostatak, a ne proglasiti nalog utovarenim.", 10, new[]
        {
            Queue, Bay, new TrainingStep("stopped", "Točenje je počelo i stalo zbog kvara.", "Odobrite točenje. Kvar će se desiti sam.", Flow, "tok-vozila", s => s.Store.Set<Transaction>().Any(t => t.ShipmentId == s.Session.ShipmentId && !t.CompletedNormally)),
            new TrainingStep("recovered", "Nalog je vraćen iz greške.", "Pročitajte grešku na nalogu, pa promenite status u Delimično utovareno.", Orders, "prekid", s => s.Session.Injected && s.Shipment.Status is not (ShipmentStatus.Error or ShipmentStatus.InProgress) && s.Store.Set<Transaction>().Any(t => t.ShipmentId == s.Session.ShipmentId && !t.CompletedNormally)), Loaded, Papers
        }, new[] { Manual(), new TrainingMistake("short", "Nalog je označen kao utovaren pre nego što je dotočen.", s => s.Session.Injected && s.Shipment.Status is ShipmentStatus.Loaded or ShipmentStatus.Processed && !s.FullyLoaded), new TrainingMistake("reversed", "Ispravno izmeren deo je poništen umesto da se dotoči ostatak.", s => s.Store.Set<Transaction>().Any(t => t.ShipmentId == s.Session.ShipmentId && t.Reversed && t.MeasurementValid)) },
            s => { Order(s); s.Session.Task = $"Otpremite nalog {s.Shipment.Number}: 8.000 L dizela. Usput će nešto stati."; }, s => Halfway(s, "Gubitak uzemljenja", false)),

        new("quality", "Roba nije puštena", "Rezervoar traži puštanje laboratorije, a uzorak još čeka odluku.", 12, new[]
        {
            new TrainingStep("released", "Uzorak je pregledan i roba je puštena.", "Na ekranu Kvalitet robe otvorite uzorak, uporedite rezultate sa granicama i pustite robu.", "/kvalitet", "kvalitet", s => s.Store.Set<QualityTest>().Any(t => t.TankId == Source(s).Id && t.Verdict == QualityVerdict.Released)), Queue, Bay, Loaded, Papers
        }, new[] { Manual(), new TrainingMistake("bypass", "Rezervoaru je isključeno puštanje robe umesto da se odluči o uzorku.", s => !Source(s).RequiresRelease), new TrainingMistake("swap", "Ruka je prebačena na drugi rezervoar umesto da se odluči o uzorku.", s => s.Store.Set<Arm>().Where(a => a.ProductId != null).ToList().Count(a => a.Tanks.Any(t => t.TankId == Source(s).Id)).ToString() != s.Session.Before["arms"]) },
            s =>
            {
                Order(s); var tank = Source(s); tank.RequiresRelease = true; var quality = s.Services.GetRequiredService<QualityService>(); s.Session.Before["arms"] = s.Store.Set<Arm>().Where(a => a.ProductId != null).ToList().Count(a => a.Tanks.Any(t => t.TankId == tank.Id)).ToString();
                string density = s.Session.Language == "en" ? "Density at 15 °C" : "Gustina na 15 °C", sulphur = s.Session.Language == "en" ? "Sulphur" : "Sumpor";
                quality.Save(new QualitySpec { Name = s.Session.Language == "en" ? "Diesel - example limits" : "Dizel - primer granica", MaterialId = tank.MaterialId, Limits = new() { new() { Property = density, Unit = "kg/m3", Min = 820, Max = 845 }, new() { Property = sulphur, Unit = "mg/kg", Max = 10 } } });
                quality.SaveTest(0, new QualityTestInput(tank.Id, null, s.Now, null, "LAB-TRAIN-1", null, null, new() { new() { Property = density, Value = 835.4m }, new() { Property = sulphur, Value = 7.9m } }));
                s.Session.Task = $"Otpremite nalog {s.Shipment.Number}. Dizel je u rezervoaru {tank.Name}, a laboratorija je poslala rezultate.";
            }),

        new("credit", "Kupac je prekoračio kredit", "Nalog ne sme u red dok se izuzetak ne odobri. Limit se pritom ne dira.", 10, new[]
        {
            new TrainingStep("waiver", "Izuzetak je odobren za ovaj nalog, sa razlogom.", "Na nalogu otvorite proveru kvote i kredita, pa odobrite izuzetak i napišite razlog.", Orders, "kredit", s => s.Store.Set<LiftingWaiver>().Any(w => w.ShipmentId == s.Session.ShipmentId)), Queue, Bay, Loaded, Papers
        }, new[] { Manual(), new TrainingMistake("limit", "Kupcu je promenjen limit ili dug umesto da se odobri izuzetak za jedan nalog.", s => Credit(s) is not { } a || $"{a.Limit:0.##}|{a.Exposure:0.##}" != s.Session.Before["credit"]), new TrainingMistake("price", "Promenjena je cena na porudžbini da bi nalog prošao.", s => s.Store.Set<Order>().First(o => o.ExternalId == "TRAIN-1").UnitPrice != 1150) },
            s =>
            {
                Order(s); var account = s.Services.GetRequiredService<LiftingService>().Save(new CreditAccount { CustomerId = s.Store.Set<Company>().First(c => c.ExternalId == "2002").Id, Limit = 50_000, Exposure = 45_000 }); s.Session.Before["credit"] = $"{account.Limit:0.##}|{account.Exposure:0.##}";
                s.Session.Task = $"Otpremite nalog {s.Shipment.Number}. Prodaja je potvrdila: uplata stiže sutra, ovaj nalog može. Limit ostaje isti.";
            }),

        new("permit", "Vozač bez dozvole", "Terminal traži obuku od svakog vozača, a za ovog nije upisana. Papir je doneo sa sobom.", 8, new[]
        {
            new TrainingStep("paper", "Potvrda vozača je upisana, sa brojem i rokom sa papira.", "Otvorite Dozvole i obuke, pa upišite novu: vrstu, vozača, broj i rok tačno kako pišu u zadatku.", "/dozvole", "dozvole", s => s.Store.Set<Credential>().ToList().Any(c => !c.Revoked && c.SubjectId == s.Shipment.DriverId && (c.Number ?? "").Replace(" ", "").Equals("TT-777", StringComparison.OrdinalIgnoreCase) && c.ValidUntil == DateOnly.Parse(s.Session.Before["until"], CultureInfo.InvariantCulture))), Queue, Bay, Loaded, Papers
        }, new[] { Manual(), new TrainingMistake("type", "Obuka je isključena za sve vozače umesto da se upiše potvrda.", s => s.Store.Set<CredentialType>().FirstOrDefault(t => t.Id.ToString() == s.Session.Before["type"]) is not { Active: true, Blocking: true }), new TrainingMistake("date", "Upisan je rok kog nema na papiru.", s => s.Store.Set<Credential>().ToList().Any(c => c.SubjectId == s.Shipment.DriverId && c.ValidUntil != DateOnly.Parse(s.Session.Before["until"], CultureInfo.InvariantCulture))) },
            s =>
            {
                Order(s); var until = DateOnly.FromDateTime(s.Now).AddMonths(6); s.Session.Before["until"] = until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                s.Session.Before["type"] = s.Services.GetRequiredService<CredentialService>().Save(new CredentialType { Name = s.Session.Language == "en" ? "Terminal induction" : "Obuka za terminal", Subject = CredentialSubject.Driver }).Id.ToString();
                s.Session.Task = $"Otpremite nalog {s.Shipment.Number}. Vozač je doneo potvrdu o obuci broj TT-777, koja važi do {until:dd.MM.yyyy.}";
            }),

        new("ticket", "Pogrešan merni listić", "Merilo je prijavilo kvar i neispravno merenje. Takva količina ne sme na otpremnicu.", 12, new[]
        {
            Queue, Bay, new TrainingStep("invalid", "Stigao je listić sa neispravnim merenjem.", "Odobrite točenje. Kvar merila će se desiti sam.", Flow, "tok-vozila", s => s.Store.Set<Transaction>().Any(t => t.ShipmentId == s.Session.ShipmentId && !t.MeasurementValid)),
            new TrainingStep("removed", "Neispravna količina je poništena.", "Na nalogu, među transakcijama, poništite onu kod koje piše da merenje nije ispravno. Zatim vratite nalog u Delimično utovareno.", Orders, "listic", s => s.Store.Set<Transaction>().Any(t => t.ShipmentId == s.Session.ShipmentId && !t.MeasurementValid && t.Reversed)), Loaded, Papers
        }, new[] { Manual(), new TrainingMistake("accepted", "Nalog je zaključen sa neispravno izmerenom količinom.", s => s.Processed && s.Loads.Any(t => !t.MeasurementValid)) },
            s => { Order(s); s.Session.Task = $"Otpremite nalog {s.Shipment.Number}: 8.000 L dizela. Pazite šta piše na mernom listiću."; }, s => Halfway(s, "Kvar mernog sistema", true))
    };
    public static Exercise Get(string key) => All.FirstOrDefault(e => e.Key == key) ?? throw TmsException.NotFound("Vežba");
}

public record TrainingStepView(string Key, string Text, string? Hint, string Route, string Guide, bool Done, bool HintUsed);
public record TrainingAdvice(string Text, string? Guide);
public record TrainingRunView(int Id, string Exercise, string Title, string Person, TrainingStatus Status, DateTime StartedUtc, DateTime? FinishedUtc, int Score, int Steps, int StepsDone, List<string> Mistakes, List<TrainingAdvice> Advice);
public record TrainingCurrent(int RunId, string Exercise, string Title, string Task, List<TrainingStepView> Steps, List<string> Mistakes, int Score, bool Complete, int ShipmentId);
public record ExerciseView(string Key, string Title, string About, int Minutes, int Steps, int? BestScore, bool Passed, DateTime? PassedUtc);
public record TrainingOverview(string? Refusal, List<ExerciseView> Exercises, int? RunningId, List<TrainingRunView> Runs);

/// <summary>
/// Vodi vežbe: započinje ih samo kada je servis ceo u simulaciji, korake i greške čita iz probnog terminala, a u pravo skladište upisuje
/// samo ko je šta vežbao i sa kojom ocenom.
/// </summary>
public class TrainingService
{
    public const int MaxSessions = 5; public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(2);
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IOperatorContext _op; private readonly ITrainingGround _ground;
    public TrainingService(ITmsStore store, Journal journal, IOperatorContext op, ITrainingGround ground) { _store = store; _journal = journal; _op = op; _ground = ground; }

    private int Me => _op.UserId ?? throw new TmsException("Vežbu može da radi samo prijavljen korisnik.", 403);
    /// <summary>Zabrana se proverava pri početku vežbe i pri svakom zahtevu u njoj.</summary>
    public void EnsureAllowed() { if (_ground.Refusal() is { } reason) throw TmsException.Conflict(reason); }

    public TrainingOverview Overview(bool everyone)
    {
        var me = _op.UserId; var runs = _store.Set<TrainingRun>().Where(r => everyone || r.UserId == me).OrderByDescending(r => r.Id).Take(300).ToList(); var mine = _store.Set<TrainingRun>().Where(r => r.UserId == me).ToList();
        return new(_ground.Refusal(), Exercises.All.Select(e => { var done = mine.Where(r => r.Exercise == e.Key && r.Status is TrainingStatus.Passed or TrainingStatus.Failed && r.Exercise == e.Key).ToList(); var passed = done.Where(r => r.Status == TrainingStatus.Passed).OrderByDescending(r => r.Id).FirstOrDefault(); return new ExerciseView(e.Key, e.Title, e.About, e.Minutes, e.Steps.Length, done.Count == 0 ? null : done.Max(r => r.Score), passed is not null, passed?.FinishedUtc); }).ToList(),
            mine.FirstOrDefault(r => r.Status == TrainingStatus.Running && _ground.Find(r.Id) is not null)?.Id, runs.Select(View).ToList());
    }
    public TrainingRunView View(TrainingRun r)
    {
        var e = Exercises.All.FirstOrDefault(x => x.Key == r.Exercise);
        return new(r.Id, r.Exercise, e?.Title ?? r.Exercise, r.Person, r.Status, r.StartedUtc, r.FinishedUtc, r.Score, r.Steps.Count, r.Steps.Count(s => s.Done), r.Mistakes.Select(m => e?.Mistakes.FirstOrDefault(x => x.Key == m)?.Text ?? m).ToList(), Advice(r));
    }
    /// <summary>Šta da se ponovi, po pravilima: greške, koraci koji nisu urađeni i koraci za koje je tražena pomoć.</summary>
    public static List<TrainingAdvice> Advice(TrainingRun r)
    {
        if (r.Status == TrainingStatus.Running || Exercises.All.FirstOrDefault(x => x.Key == r.Exercise) is not { } e) return new();
        var list = new List<TrainingAdvice>(); string Guide(string key) => e.Steps.First(s => s.Key == key).Guide;
        var about = e.Steps.Select(s => s.Guide).FirstOrDefault(g => g is not ("tok-vozila" or "red" or "otpremnica")) ?? "tok-vozila";
        foreach (var m in e.Mistakes.Where(m => r.Mistakes.Contains(m.Key))) list.Add(new($"Ponovite: {m.Text}", about));
        if (r.Steps.FirstOrDefault(s => !s.Done) is { } open && e.Steps.Any(s => s.Key == open.Key)) list.Add(new($"Vežba je stala kod koraka: {e.Steps.First(s => s.Key == open.Key).Text}", Guide(open.Key)));
        foreach (var s in r.Steps.Where(s => s.Done && s.HintUsed && e.Steps.Any(x => x.Key == s.Key))) list.Add(new($"Tražena je pomoć kod koraka: {e.Steps.First(x => x.Key == s.Key).Text}", Guide(s.Key)));
        if (list.Count == 0) list.Add(new("Sve je urađeno bez greške i bez pomoći. Pređite na sledeću vežbu.", null));
        return list;
    }

    public TrainingCurrent Start(string exercise, string language)
    {
        var me = Me; EnsureAllowed(); var e = Exercises.Get(exercise);
        if (_store.Set<TrainingRun>().Any(r => r.UserId == me && r.Status == TrainingStatus.Running) && Running(me) is not null) throw TmsException.Conflict("Već imate vežbu u toku. Završite je ili prekinite.");
        if (_ground.All().Count >= MaxSessions) throw new TmsException("Previše ljudi vežba istovremeno. Pokušajte ponovo kada neko završi.", 429);
        var session = _ground.Open(me, _op.Name ?? "", language);
        try
        {
            using (var scope = session.Services.CreateScope()) e.Prepare(new TrainingScene(session, scope.ServiceProvider));
            var run = _store.Add(new TrainingRun { Exercise = e.Key, UserId = me, Person = _op.Name ?? "", StartedUtc = _journal.Now, Steps = e.Steps.Select(s => new TrainingStepResult { Key = s.Key }).ToList() });
            session.RunId = run.Id; session.LastUsedUtc = _journal.Now; _ground.Keep(session); return Current(run, session);
        }
        catch { session.Dispose(); throw; }
    }
    private TrainingRun? Running(int user) => _store.Set<TrainingRun>().Where(r => r.UserId == user && r.Status == TrainingStatus.Running).ToList().FirstOrDefault(r => _ground.Find(r.Id) is not null);
    private (TrainingRun Run, TrainingSession Session) Mine(int id)
    {
        var run = _store.Find<TrainingRun>(id); if (run is null || run.UserId != Me) throw TmsException.NotFound("Vežba");
        return (run, _ground.Find(id) ?? throw TmsException.Conflict("Ova vežba više nije u toku. Počnite je ponovo."));
    }
    public TrainingCurrent Current(int id) { var (run, session) = Mine(id); session.LastUsedUtc = _journal.Now; Evaluate(run, session); return Current(run, session); }
    public TrainingCurrent Hint(int id, string step)
    {
        var (run, session) = Mine(id); var s = run.Steps.FirstOrDefault(s => s.Key == step) ?? throw TmsException.NotFound("Korak"); if (!s.Done) s.HintUsed = true;
        return Current(run, session);
    }
    public TrainingRunView Finish(int id, bool abandon)
    {
        var (run, session) = Mine(id); Evaluate(run, session); Close(run, abandon); return View(run);
    }
    private void Close(TrainingRun run, bool abandon)
    {
        run.FinishedUtc = _journal.Now; run.Score = Score(run); var done = run.Steps.Count(s => s.Done);
        run.Status = abandon && done < run.Steps.Count ? TrainingStatus.Abandoned : TrainingScore.Passed(run.Steps.Count, done, run.Score) ? TrainingStatus.Passed : TrainingStatus.Failed; _ground.Close(run.Id);
    }
    private static int Score(TrainingRun r) => TrainingScore.Of(r.Steps.Count, r.Steps.Count(s => s.Done), r.Steps.Count(s => s.HintUsed), r.Mistakes.Count);
    private static TrainingCurrent Current(TrainingRun run, TrainingSession session)
    {
        var e = Exercises.Get(run.Exercise);
        return new(run.Id, e.Key, e.Title, session.Task, e.Steps.Select((s, i) => new TrainingStepView(s.Key, s.Text, run.Steps[i].HintUsed ? s.Hint : null, s.Route, s.Guide, run.Steps[i].Done, run.Steps[i].HintUsed)).ToList(), run.Mistakes.Select(m => e.Mistakes.First(x => x.Key == m).Text).ToList(), Score(run), run.Steps.All(s => s.Done), session.ShipmentId);
    }
    /// <summary>Korak se pamti čim je jednom ispunjen, a važi tek kada su ispunjeni i svi pre njega.</summary>
    private void Evaluate(TrainingRun run, TrainingSession session)
    {
        var e = Exercises.Get(run.Exercise); using var scope = session.Services.CreateScope(); var scene = new TrainingScene(session, scope.ServiceProvider);
        for (var i = 0; i < e.Steps.Length; i++) { if (run.Steps[i].Done) continue; if (!e.Steps[i].Done(scene)) break; run.Steps[i].Done = true; run.Steps[i].DoneUtc = _journal.Now; }
        foreach (var m in e.Mistakes.Where(m => !run.Mistakes.Contains(m.Key) && m.Made(scene))) run.Mistakes = run.Mistakes.Append(m.Key).ToList();
    }

    /// <summary>Jedna sekunda svih vežbi. Greška u vežbi je zatvara, a ne zaustavlja ostali rad servisa.</summary>
    public async Task TickAsync(decimal seconds = 1m, CancellationToken ct = default)
    {
        foreach (var session in _ground.All())
        {
            if (_store.Find<TrainingRun>(session.RunId) is not { Status: TrainingStatus.Running } run) { _ground.Close(session.RunId); continue; }
            if (_ground.Refusal() is not null || _journal.Now - session.LastUsedUtc > IdleLimit) { Close(run, true); continue; }
            try
            {
                await _ground.AdvanceAsync(session, seconds, ct); var e = Exercises.Get(run.Exercise);
                if (e.Inject is { } inject) { using var scope = session.Services.CreateScope(); inject(new TrainingScene(session, scope.ServiceProvider)); }
                Evaluate(run, session);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Close(run, true); }
        }
    }
    /// <summary>Vežbe prekinute ponovnim pokretanjem servisa: probni terminal je nestao, pa se zapis zatvara.</summary>
    public void CloseLost() { foreach (var r in _store.Set<TrainingRun>().Where(r => r.Status == TrainingStatus.Running).ToList()) if (_ground.Find(r.Id) is null) { r.Status = TrainingStatus.Abandoned; r.FinishedUtc = _journal.Now; } }

    /// <summary>Prava u vežbi: ono što radi dispečer, plus kvalitet, krediti i dozvole. Važe samo u probnom terminalu.</summary>
    public static readonly string[] Rights = { Permissions.OrdersEdit, Permissions.ShipmentsEdit, Permissions.ShipmentsStatus, Permissions.ManualTransaction, Permissions.QueueManage, Permissions.LoadingOperate, Permissions.ReceiptsOperate, Permissions.StockManage, Permissions.Devices, Permissions.Override, Permissions.QualityManage, Permissions.CreditManage, Permissions.ComplianceManage, Permissions.MasterEdit, OnboardingFeature.Train };
}
