using Tms.Domain;

namespace Tms.Application;

public enum SetupState { Missing, Partial, Done }
/// <param name="Key">Oznaka stavke; stavka koja može da se preskoči se po njoj pamti.</param>
/// <param name="Blocks">Bez ovoga utovar ne može da radi; ostalo je nedostatak koji ne zaustavlja rad.</param>
public record SetupIssue(string Key, string Text, string Route, bool Blocks, bool MaySkip = false);
public record SkippedIssue(int Id, int Version, string Text, string Reason, string? By, DateTime AtUtc);
public record SetupStep(string Key, string Title, string Why, string Route, SetupState State, List<string> Facts, List<SetupIssue> Issues, List<SkippedIssue> Skipped);
public record SetupOverview(List<SetupStep> Steps, int Done, string? Next);
public record SkipInput(string Key, string? Reason);

/// <summary>
/// Postavljanje terminala od prazne baze. Stanje svakog koraka se svaki put čita iz podataka, pa postavljanje može da se prekine i
/// nastavi bilo kada, a korak ne može da bude označen kao urađen ako nije.
/// </summary>
public class SetupService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly TerminalService _terminal; private readonly IPortModes _modes; private readonly UserService _users;
    public SetupService(ITmsStore store, Journal journal, TerminalService terminal, IPortModes modes, UserService users) { _store = store; _journal = journal; _terminal = terminal; _modes = modes; _users = users; }

    /// <summary>Priključci koji vode do opreme i drugih sistema, sa nazivom za čoveka.</summary>
    public static readonly (string Port, string Title, bool Needed)[] Ports =
    {
        ("PresetController", "Računari protoka", true), ("TankGauging", "Merenje u rezervoarima", true), ("FieldDevices", "Rampe, semafori i displej", false), ("Erp", "Poslovni sistem (ERP)", false), ("Printer", "Štampači", false),
        ("RailScale", "Železnička vaga", false), ("Excise", "Akcizni sistem", false), ("DeliveryNotes", "Portal za e-otpremnice", false), ("Email", "E-pošta", false), ("Webhook", "Poruke drugim sistemima", false)
    };

    public SetupOverview Overview()
    {
        var skips = _store.Set<SetupSkip>().ToList();
        SetupStep Step(string key, string title, string why, string route, bool any, List<string> facts, List<SetupIssue> issues)
        {
            var open = issues.Where(i => !i.MaySkip || skips.All(s => s.Key != i.Key)).ToList(); var skipped = issues.Where(i => i.MaySkip).SelectMany(i => skips.Where(s => s.Key == i.Key).Take(1).Select(s => new SkippedIssue(s.Id, s.Version, i.Text, s.Reason, s.By, s.AtUtc))).ToList();
            return new(key, title, why, route, open.Count == 0 && any ? SetupState.Done : any ? SetupState.Partial : SetupState.Missing, facts, open.OrderByDescending(i => i.Blocks).ToList(), skipped);
        }
        var steps = new List<SetupStep>(); var materials = _store.Set<Material>().ToList(); var products = _store.Set<Product>().ToList().Where(p => p.State == MasterState.Valid).ToList(); var tanks = _store.Set<Tank>().ToList(); var bays = _store.Set<Bay>().ToList(); var arms = _store.Set<Arm>().ToList();
        string Name(int id) => materials.FirstOrDefault(m => m.Id == id)?.Name ?? $"#{id}"; var armTanks = tanks.ToDictionary(t => t.Id);

        // 1. Terminal
        var terminal = _terminal.Current(); var issues = new List<SetupIssue>();
        if (terminal.Id == 0) issues.Add(new("terminal:none", "Podešavanja terminala još niko nije sačuvao.", "/terminal", true)); else if (string.IsNullOrWhiteSpace(terminal.TimeZone)) issues.Add(new("terminal:zone", "Vremenska zona nije izabrana, pa se dani računaju po satu servera.", "/terminal", false));
        steps.Add(Step("terminal", "Terminal", "Po nazivu, vremenskoj zoni i valuti se računaju dani, termini i dokumenti.", "/terminal", terminal.Id != 0, terminal.Id == 0 ? new() : new() { $"{terminal.Name}, {terminal.Currency}" }, issues));

        // 2. Kompanije: bez dobavljača roba nema vlasnika, pa idu pre robe.
        var companies = _store.Set<Company>().ToList(); int Of(CompanyType t) => companies.Count(c => c.Types.HasFlag(t)); issues = new();
        if (Of(CompanyType.Supplier) == 0) issues.Add(new("company:supplier", "Nema nijednog dobavljača, a svaka roba mora da ima vlasnika.", "/maticni", true));
        if (Of(CompanyType.Customer) == 0) issues.Add(new("company:customer", "Nema nijednog kupca.", "/maticni", true));
        if (Of(CompanyType.Carrier) == 0) issues.Add(new("company:carrier", "Nema nijednog prevoznika.", "/maticni", true));
        steps.Add(Step("companies", "Kompanije", "Roba ima vlasnika, porudžbina kupca, a vozilo prevoznika.", "/maticni", companies.Count > 0, new() { $"Dobavljača: {Of(CompanyType.Supplier)}, kupaca: {Of(CompanyType.Customer)}, prevoznika: {Of(CompanyType.Carrier)}" }, issues));

        // 3. Roba i proizvodi
        issues = new(); if (materials.Count == 0) issues.Add(new("goods:materials", "Nije uneta nijedna roba.", "/maticni", true)); if (products.Count == 0) issues.Add(new("goods:products", "Nije unet nijedan proizvod koji se toči.", "/maticni", true));
        foreach (var m in materials.Where(m => m.Density15 <= 0)) issues.Add(new($"material:{m.Id}:density", $"Roba {m.Name} nema gustinu, pa masa ne može da se izračuna.", "/maticni", false));
        foreach (var p in products.Where(p => p.RecipeNumber <= 0)) issues.Add(new($"product:{p.Id}:recipe", $"Proizvod {p.Name} nema broj recepta za računar protoka.", "/maticni", true));
        foreach (var g in products.Where(p => p.RecipeNumber > 0).GroupBy(p => p.RecipeNumber).Where(g => g.Count() > 1)) issues.Add(new($"recipe:{g.Key}", $"Broj recepta {g.Key} ima više proizvoda: {string.Join(", ", g.Select(p => p.Name))}.", "/maticni", true));
        steps.Add(Step("goods", "Roba i proizvodi", "Roba stoji u rezervoarima, a proizvod je receptura po kojoj se od nje toči.", "/maticni", materials.Count + products.Count > 0, new() { $"Robe: {materials.Count}, proizvoda: {products.Count}" }, issues));

        // 4. Rezervoari
        issues = new(); if (tanks.Count == 0) issues.Add(new("tanks:none", "Nije unet nijedan rezervoar.", "/maticni", true)); var specs = _store.Set<QualitySpec>().Where(s => s.Active).Select(s => s.MaterialId).ToList().ToHashSet(); var filled = _store.Set<Sublot>().Where(s => !s.Closed).Select(s => s.TankId).Distinct().ToList().ToHashSet();
        foreach (var t in tanks.Where(t => materials.All(m => m.Id != t.MaterialId))) issues.Add(new($"tank:{t.Id}:goods", $"Rezervoar {t.Name} nema robu.", "/maticni", true));
        foreach (var t in tanks.Where(t => t.RequiresRelease && !specs.Contains(t.MaterialId))) issues.Add(new($"tank:{t.Id}:spec", $"Rezervoar {t.Name} traži puštanje robe, a za {Name(t.MaterialId)} nema zahteva kvaliteta.", "/kvalitet", false));
        foreach (var id in products.SelectMany(p => p.Components).Select(c => c.MaterialId).Distinct().Where(id => tanks.All(t => t.MaterialId != id))) issues.Add(new($"material:{id}:tank", $"Roba {Name(id)} ulazi u proizvod, a nema nijednog rezervoara sa njom.", "/maticni", true));
        if (tanks.Count > 0 && filled.Count == 0) issues.Add(new("tanks:stock", "Početno stanje nije uneto ni za jedan rezervoar, pa utovar nema šta da skine.", "/zalihe", true));
        steps.Add(Step("tanks", "Rezervoari", "Svaki utovar i prijem se knjiži na rezervoar, a početno stanje je od čega zalihe kreću.", "/maticni", tanks.Count > 0, new() { $"Rezervoara: {tanks.Count}, sa stanjem: {filled.Count}" }, issues));

        // 5. Ostrva i ruke
        issues = new(); var loadingBays = bays.Where(b => b.Kind == BayKind.TruckLoading).ToList(); if (bays.Count == 0) issues.Add(new("bays:none", "Nije uneto nijedno ostrvo.", "/maticni", true));
        if (loadingBays.Count > 0 && loadingBays.All(b => !b.QueueEnabled)) issues.Add(new("bays:queue", "Nijedno ostrvo za utovar nije uključeno u automatsko pozivanje.", "/red", false));
        foreach (var b in bays.Where(b => arms.All(a => a.BayId != b.Id))) issues.Add(new($"bay:{b.Id}:arms", $"Ostrvo {b.Name} nema nijednu ruku.", "/maticni", b.Kind == BayKind.TruckLoading));
        foreach (var a in arms.Where(a => a.Active && bays.Any(b => b.Id == a.BayId && b.Kind is BayKind.TruckLoading or BayKind.RailLoading)))
        {
            if (products.FirstOrDefault(p => p.Id == a.ProductId) is not { } product) { issues.Add(new($"arm:{a.Id}:product", $"Ruka {a.Name} nema proizvod.", "/maticni", true)); continue; }
            foreach (var c in product.Components)
            {
                var at = a.Tanks.FirstOrDefault(t => t.MaterialId == c.MaterialId); var tank = at is null ? null : armTanks.GetValueOrDefault(at.TankId);
                if (tank is null) issues.Add(new($"arm:{a.Id}:tank:{c.MaterialId}", $"Ruka {a.Name} nema rezervoar za {Name(c.MaterialId)}, pa utovar nije moguć.", "/maticni", true));
                else if (tank.MaterialId != c.MaterialId) issues.Add(new($"arm:{a.Id}:mix:{c.MaterialId}", $"Ruka {a.Name}: rezervoar {tank.Name} ima drugu robu od one u recepturi.", "/maticni", true));
                else if (!tank.InService) issues.Add(new($"arm:{a.Id}:off:{c.MaterialId}", $"Ruka {a.Name} toči iz rezervoara {tank.Name}, koji nije u radu.", "/maticni", true));
            }
        }
        foreach (var p in products.Where(p => arms.All(a => a.ProductId != p.Id))) issues.Add(new($"product:{p.Id}:arm", $"Proizvod {p.Name} ne toči nijedna ruka.", "/maticni", false, true));
        steps.Add(Step("arms", "Ostrva i ruke", "Ruka povezuje računar protoka, proizvod i rezervoar iz kog se toči.", "/maticni", bays.Count + arms.Count > 0, new() { $"Ostrva: {bays.Count}, ruku: {arms.Count}" }, issues));

        // 6. Vozila i vozači
        issues = new(); var now = _journal.Now; var drivers = _store.Set<Person>().Where(p => p.Type == PersonType.TruckDriver).ToList(); var units = _store.Set<TransportUnit>().ToList().ToDictionary(u => u.Id); var vehicles = _store.Set<Vehicle>().ToList();
        if (vehicles.Count == 0) issues.Add(new("vehicles:none", "Nije uneto nijedno vozilo.", "/maticni", true)); if (drivers.Count == 0) issues.Add(new("drivers:none", "Nije unet nijedan vozač.", "/maticni", true));
        foreach (var v in vehicles.Where(v => new int?[] { v.TruckId, v.TrailerId, v.SemiTrailerId }.Where(i => i is not null).Select(i => units.GetValueOrDefault(i!.Value)).All(u => u is null || u.Compartments.Count == 0))) issues.Add(new($"vehicle:{v.Id}:compartments", $"Vozilo {units.GetValueOrDefault(v.TruckId)?.RegistrationNumber ?? $"#{v.Id}"} nema nijednu komoru.", "/maticni", true));
        if (drivers.Count(d => d.AdrValidUntil is null) is > 0 and var noAdr) issues.Add(new("drivers:adr", $"Vozača bez upisanog ADR roka: {noAdr}.", "/maticni", false)); if (drivers.Count(d => d.AdrValidUntil < now) is > 0 and var lateAdr) issues.Add(new("drivers:expired", $"Vozača kojima je ADR istekao: {lateAdr}.", "/maticni", false));
        steps.Add(Step("vehicles", "Vozila i vozači", "Pre utovara se proverava da li vozilo, komore i vozač smeju da prime robu.", "/maticni", vehicles.Count + drivers.Count > 0, new() { $"Vozila: {vehicles.Count}, vozača: {drivers.Count}" }, issues));

        // 7. Korisnici
        issues = new(); var users = _store.Set<User>().ToList().Where(u => u.Active && u.CompanyId is null).ToList(); var roles = _store.Set<Role>().ToList().ToDictionary(r => r.Id); int With(string permission) => users.Count(u => roles.GetValueOrDefault(u.RoleId)?.Permissions.Contains(permission) == true);
        if (With(Permissions.UsersManage) < 2) issues.Add(new("users:admin", "Samo jedan čovek može da upravlja korisnicima. Ako ga nema, niko drugi ne može da pusti novog korisnika.", "/korisnici", false));
        if (users.Count(u => u.Username != "admin" && roles.GetValueOrDefault(u.RoleId)?.Permissions.Contains(Permissions.LoadingOperate) == true) == 0) issues.Add(new("users:operator", "Nema nijednog operatera koji sme da vodi utovar, osim početnog korisnika.", "/korisnici", true));
        foreach (var u in users.Where(u => u.Username == "admin" && _users.MustChange(u))) issues.Add(new("users:password", "Početni korisnik još ima lozinku iz instalacije.", "/korisnici", true));
        steps.Add(Step("users", "Korisnici", "Dnevnik čuva ko je šta uradio, pa svako mora da ima svoj nalog.", "/korisnici", users.Count > 0, new() { $"Aktivnih korisnika: {users.Count}" }, issues));

        // 8. Priključci
        issues = new(); var equipment = _store.Set<Equipment>().Where(e => e.Active).ToList(); var live = Ports.Where(p => _modes.Live(p.Port)).ToList();
        foreach (var p in Ports.Where(p => !_modes.Live(p.Port))) issues.Add(new($"port:{p.Port}", $"Priključak je u simulaciji: {p.Title}.", "/uredjaji", p.Needed, !p.Needed));
        foreach (var e in equipment.Where(e => e.VerifiedUtc is null)) issues.Add(new($"device:{e.Id}", $"Uređaj {e.Name} još nije potvrđen prema pokazivaču na licu mesta.", "/uredjaji", true));
        steps.Add(Step("connections", "Priključci", "Dok je priključak u simulaciji, TMS ne dobija prave podatke od opreme i drugih sistema. Prebacuje se u podešavanjima servisa.", "/uredjaji", live.Count > 0, new() { $"Pravih priključaka: {live.Count} od {Ports.Length}", $"Uređaja: {equipment.Count}" }, issues));

        // 9. Prvi probni utovar
        issues = new(); var simulated = !_modes.Live("PresetController"); var trials = _store.Set<Transaction>().Where(t => t.Direction == TransactionDirection.Dispatch && !t.Reversed && !t.Manual && t.CompletedNormally && t.MeasurementValid).OrderByDescending(t => t.Id).Take(200).ToList();
        var finished = trials.Select(t => _store.Find<Shipment>(t.ShipmentId)).FirstOrDefault(s => s?.Status == ShipmentStatus.Processed);
        if (trials.Count == 0) issues.Add(new("trial:none", "Nijedan utovar još nije prošao od početka do kraja.", "/nalozi", true)); else if (finished is null) issues.Add(new("trial:open", "Utovar je izmeren, a nalog nije zaključen i papiri nisu izdati.", "/nalozi", true));
        if (trials.Count > 0 && simulated) issues.Add(new("trial:simulated", "Probni utovar je urađen u simulaciji. Ponovite ga sa pravom opremom.", "/nalozi", true));
        steps.Add(Step("trial", "Prvi probni utovar", "Jedan utovar od naloga do otpremnice pokazuje da se sve slaže.", "/nalozi", trials.Count > 0, finished is null ? new() : new() { $"Nalog {finished.Number}" }, issues));
        return new(steps, steps.Count(s => s.State == SetupState.Done), steps.FirstOrDefault(s => s.State != SetupState.Done)?.Key);
    }

    /// <summary>Stavka se na ovom terminalu ne koristi. Dozvoljeno samo za ono što terminal zaista ne mora da ima.</summary>
    public SetupSkip Skip(SkipInput input)
    {
        Guard.Required(input.Reason, "Razlog");
        if (!Overview().Steps.SelectMany(s => s.Issues).Any(i => i.Key == input.Key && i.MaySkip)) throw TmsException.Conflict("Ova stavka ne može da se preskoči.");
        var s = _store.Add(new SetupSkip { Key = input.Key, Reason = input.Reason!.Trim(), By = _journal.Operator, AtUtc = _journal.Now });
        _journal.Write(LogCategory.Operator, $"Postavljanje: stavka {s.Key} se ne koristi na ovom terminalu. Razlog: {s.Reason}"); return s;
    }
    public void Unskip(int id) { var s = _store.Get<SetupSkip>(id); _store.Remove(s); _journal.Write(LogCategory.Operator, $"Postavljanje: stavka {s.Key} se ponovo traži."); }
}
