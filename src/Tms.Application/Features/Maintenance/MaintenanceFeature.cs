using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <summary>Održavanje opreme i dozvole za rad: šta traži pažnju, upiti pomoćnika i posao koji se ponavlja.</summary>
public sealed class MaintenanceFeature : IFeature
{
    public const string Manage = "maintenance.manage", Report = "maintenance.report", PermitRequest = "workpermits.request", PermitApprove = "workpermits.approve";
    public static readonly (string Key, string Description)[] Permissions =
    {
        (Manage, "Održavanje: oprema, pregledi, radni nalozi i rezervni delovi"), (Report, "Prijava kvara opreme"),
        (PermitRequest, "Dozvole za rad: zahtev, mere, merenja i zatvaranje"), (PermitApprove, "Dozvole za rad: odobravanje, produženje i vrste")
    };
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<WeaknessCache>(); services.AddSingleton<FaultReadJobs>();
        services.AddScoped<ClosureService>(); services.AddScoped<MaintenanceService>(); services.AddScoped<WeaknessService>(); services.AddScoped<PermitService>(); services.AddScoped<FaultReader>(); services.AddScoped<IFeature, MaintenanceFeature>();
    }

    private readonly MaintenanceService _maintenance; private readonly PermitService _permits; private readonly WeaknessService _weakness; private readonly ClosureService _closures; private readonly FaultReader _faults; private readonly Journal _journal; private readonly TerminalService _terminal;
    public MaintenanceFeature(MaintenanceService maintenance, PermitService permits, WeaknessService weakness, ClosureService closures, FaultReader faults, Journal journal, TerminalService terminal) { _maintenance = maintenance; _permits = permits; _weakness = weakness; _closures = closures; _faults = faults; _journal = journal; _terminal = terminal; }

    private const string Orders = "/odrzavanje", PermitsRoute = "/dozvole-za-rad";
    private static string N(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
    private string At(DateTime utc) => _terminal.ToLocal(utc).ToString("dd.MM.yyyy. HH:mm", CultureInfo.InvariantCulture);

    public Task TickAsync(CancellationToken ct = default) { _closures.Tick(); _faults.Tick(); return Task.CompletedTask; }

    public IEnumerable<AttentionItem> Attention()
    {
        foreach (var v in _permits.List(true))
        {
            var p = v.Permit; var live = p.Status is WorkPermitStatus.Active or WorkPermitStatus.Suspended;
            if (live && v.Expired) yield return new(AttentionLevel.Now, "PERMIT_EXPIRED", $"Dozvola za rad {p.Number} je istekla, a nije zatvorena ({p.Location}).", "Proverite da li se još radi, pa produžite ili zatvorite dozvolu. Mesto do tada ostaje zatvoreno.", PermitsRoute);
            else if (p.Status == WorkPermitStatus.Active && v.GasProblem is { } gas) yield return new(AttentionLevel.Now, "PERMIT_GAS", $"Dozvola za rad {p.Number}: {gas}", "Izmerite gas i upišite vrednosti, ili prekinite rad.", PermitsRoute);
            else if (p.Status == WorkPermitStatus.Active && v.Running.Count > 0) yield return new(AttentionLevel.Now, "PERMIT_RUNNING", $"Radi se po dozvoli {p.Number}, a na istom mestu nešto teče.", "Odmah proverite na licu mesta.", PermitsRoute);
            else if (p.Status == WorkPermitStatus.Requested) yield return new(AttentionLevel.Today, "PERMIT_REQUESTED", $"Dozvola za rad {p.Number} čeka odobrenje: {p.Work}", "Odobrava je drugo lice, a ne podnosilac.", PermitsRoute);
            else if (p.Status == WorkPermitStatus.Approved && v.Expired) yield return new(AttentionLevel.Today, "PERMIT_UNUSED", $"Dozvola za rad {p.Number} je istekla, a rad nije počeo.", "Produžite je ili otkažite; zatvoreno mesto se vraća tek tada.", PermitsRoute);
        }
        foreach (var s in _weakness.Signals(cached: true)) yield return new(AttentionLevel.Today, "EQUIPMENT_WEAK", s.Title, s.Advice, Orders);
        foreach (var p in _maintenance.Plans().Where(p => p.OpenOrder is null))
        {
            if (p.Due.State == PlanState.Overdue) yield return new(AttentionLevel.Today, "INSPECTION_OVERDUE", $"Pregled kasni: {p.Plan.Name}, {p.AssetName}.", "Otvorite nalog iz plana pregleda.", Orders);
            else if (p.Due.State == PlanState.DueSoon) yield return new(AttentionLevel.Soon, "INSPECTION_DUE", $"Uskoro pregled: {p.Plan.Name}, {p.AssetName}.", "Planirajte vreme i ljude.", Orders);
        }
        foreach (var o in _maintenance.Orders(true, null))
        {
            if (o.Late) yield return new(AttentionLevel.Today, "WORK_ORDER_LATE", $"Radni nalog {o.Order.Number} kasni: {o.Order.Title} ({o.AssetName}).", "Završite ga ili promenite rok.", Orders);
            else if (o.Order.OutOfService) yield return new(AttentionLevel.Soon, "EQUIPMENT_OUT", $"Van rada: {o.AssetName}, nalog {o.Order.Number}.", "Oprema se vraća kada se nalog zatvori.", Orders);
        }
        foreach (var p in _maintenance.Parts().Where(p => p.Low)) yield return new(AttentionLevel.Soon, "PART_LOW", $"Malo rezervnih delova: {p.Part.Name}, na stanju {N(p.Part.Stock)} {p.Part.Unit}, najmanje {N(p.Part.Minimum)}.", "Naručite deo.", Orders);
    }

    public static string OrderStatus(WorkOrderStatus s) => s switch { WorkOrderStatus.Open => "Otvoren", WorkOrderStatus.InProgress => "Radi se", WorkOrderStatus.Waiting => "Čeka se", WorkOrderStatus.Closed => "Zatvoren", _ => "Otkazan" };
    public IEnumerable<FeatureTool> Tools()
    {
        static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        yield return new("odrzavanje", "Održavanje opreme: otvoreni radni nalozi, pregledi koji kasne ili uskoro dolaze, upozorenja da oprema slabi i delovi kojih je malo.", new[] { ("oprema", "string", "Deo naziva opreme; prazno za sve", false) }, e =>
        {
            var like = NameMatcher.Plain(Text(e, "oprema") ?? ""); bool Fits(string name) => like.Length == 0 || NameMatcher.Plain(name).Contains(like, StringComparison.Ordinal); var rows = new List<List<string>>();
            foreach (var o in _maintenance.Orders(true, null).Where(o => Fits(o.AssetName))) rows.Add(new() { "Radni nalog", o.AssetName, $"{o.Order.Number}: {o.Order.Title}", o.Order.OutOfService ? "Van rada" : OrderStatus(o.Order.Status), o.Order.DueOn?.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture) ?? "" });
            foreach (var p in _maintenance.Plans().Where(p => p.Due.State is PlanState.Overdue or PlanState.DueSoon && Fits(p.AssetName))) rows.Add(new() { "Pregled", p.AssetName, p.Plan.Name, p.Due.State == PlanState.Overdue ? "Kasni" : "Uskoro", p.Due.DueOn?.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture) ?? "" });
            foreach (var s in _weakness.Signals(cached: true).Where(s => Fits(s.AssetName))) rows.Add(new() { "Upozorenje", s.AssetName, s.Title, s.Evidence.FirstOrDefault() ?? "", "" });
            if (like.Length == 0) foreach (var p in _maintenance.Parts().Where(p => p.Low)) rows.Add(new() { "Rezervni deo", p.Part.Name, $"Na stanju {N(p.Part.Stock)} {p.Part.Unit}, najmanje {N(p.Part.Minimum)}", "Malo", "" });
            return new("Održavanje opreme", Orders, new() { "Vrsta", "Naziv", "Šta", "Stanje", "Rok" }, rows);
        }, new[] { " odrzav", " kvar", "pokvar", "radni nalog", "radnih naloga", "radne naloge", "rezervn", " maintenance", "work order", "spare part", " breakdown" });
        yield return new("dozvole_za_rad", "Dozvole za rad na terminalu: vrući radovi, ulazak u zatvoren prostor i slično. Ko je tražio i odobrio, dokle važe i šta je zbog njih zatvoreno.", new[] { ("zavrsene", "boolean", "true: završene dozvole umesto otvorenih", false) }, e =>
        {
            var done = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("zavrsene", out var v) && v.ValueKind == JsonValueKind.True;
            return new("Dozvole za rad", PermitsRoute, new() { "Dozvola", "Vrsta", "Radovi", "Mesto", "Stanje", "Važi do", "Zatvoreno" }, _permits.List(!done, 50).Select(p => new List<string> { p.Permit.Number, p.TypeName, p.Permit.Work, p.Permit.Location, p.Expired ? "Istekla" : PermitService.StatusText(p.Permit.Status), At(p.Permit.ValidToUtc), p.AreaClosed ? string.Join(", ", p.Places) : "" }).ToList());
        }, new[] { "dozvole za rad", "dozvola za rad", "dozvolu za rad", "dozvoli za rad", "dozvolama za rad", "vruci radov", "vrucih radova", "zatvoren prostor", "work permit", "permit to work", "hot work", "confined space" });
    }
}
