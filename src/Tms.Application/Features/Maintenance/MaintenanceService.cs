using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record AssetView(MaintenanceAsset Asset, List<string> Places, bool Closed, string? OpenOrder, int OpenOrders, PlanState? Worst);
/// <param name="Counted">Količina i broj točenja mogu da se prate jer iza opreme stoji mesto kroz koje se toči.</param>
public record PlanView(MaintenancePlan Plan, string AssetName, PlanDue Due, string? OpenOrder, bool Counted);
public record WorkOrderView(WorkOrder Order, string AssetName, decimal Cost, bool Late, List<string> Places);
/// <param name="Warnings">Šta zatvaranje opreme menja u radu koji je već započet.</param>
public record WorkOrderResult(WorkOrder Order, List<string> Warnings);
public record PartView(SparePart Part, bool Low);

/// <summary>Novi nalog. Oprema je postojeća stavka spiska, ili zapis iz matičnih podataka koji se tada doda na spisak.</summary>
public record WorkOrderInput(int? AssetId, AssetKind? TargetKind, int? TargetId, WorkOrderKind Kind, string? Title, string? Description, string? AssignedTo, DateOnly? DueOn, bool OutOfService, string? SignalKey = null);
public record WorkOrderEdit(int Version, string? Title, string? Description, string? AssignedTo, DateOnly? DueOn, decimal OtherCost, bool OutOfService, List<WorkCheck>? Checks);

public record AssetReport(int AssetId, string Name, AssetKind Kind, Reliability Reliability, int Orders, int LateInspections, decimal PartsCost, decimal Hours, decimal Cost);
public record MaintenanceReport(DateOnly From, DateOnly To, List<AssetReport> Assets, int LateInspections, decimal Cost, int Faults);

/// <summary>Oprema, redovni pregledi, radni nalozi i rezervni delovi.</summary>
public class MaintenanceService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly TerminalService _terminal; private readonly ClosureService _closures;
    public MaintenanceService(ITmsStore store, Journal journal, Audit audit, TerminalService terminal, ClosureService closures) { _store = store; _journal = journal; _audit = audit; _terminal = terminal; _closures = closures; }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    public DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));
    private DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(_terminal.ToLocal(utc));
    private T Save<T>(T e) where T : Entity
    {
        if (e.Id == 0) { var added = _store.Add(e); _audit.Created(added); return added; }
        var old = _store.Get<T>(e.Id); Concurrency.Check(old, e.Version); var changes = Audit.Diff(old, e); _store.Update(e); var saved = _store.Get<T>(e.Id); _audit.Updated(saved, changes); return saved;
    }

    // ---------- Podešavanja ----------
    public MaintenanceSettings Settings() => _store.Set<MaintenanceSettings>().OrderBy(s => s.Id).FirstOrDefault() ?? new();
    public MaintenanceSettings Save(MaintenanceSettings s)
    {
        if (s.HourlyRate < 0) throw new TmsException("Cena sata ne može biti negativna.");
        if (s.FlowDropPercent is < 1 or > 90) throw new TmsException("Pad protoka za upozorenje može biti od 1 do 90 %.");
        if (s.FlowLoads is < 3 or > 50) throw new TmsException("Za poređenje protoka uzima se od 3 do 50 točenja.");
        if (s.Interruptions < 1 || s.BalanceDays is < 1 or > 14 || s.RepeatedFaults < 2) throw new TmsException("Pragovi za upozorenja nisu ispravni.");
        s.Id = _store.Set<MaintenanceSettings>().OrderBy(x => x.Id).FirstOrDefault()?.Id ?? 0; return Save<MaintenanceSettings>(s);
    }

    // ---------- Oprema ----------
    public static bool FromMaster(AssetKind k) => k is AssetKind.Tank or AssetKind.Arm or AssetKind.Bay or AssetKind.Meter or AssetKind.Device;
    public string? TargetName(AssetKind kind, int? id) => kind switch
    {
        AssetKind.Tank => _store.Find<Tank>(id)?.Name, AssetKind.Arm => _store.Find<Arm>(id)?.Name, AssetKind.Bay => _store.Find<Bay>(id)?.Name,
        AssetKind.Meter => _store.Find<Meter>(id)?.Name, AssetKind.Device => _store.Find<Equipment>(id)?.Name, _ => null
    };
    /// <summary>Mesta koja ne mogu da rade bez ove opreme.</summary>
    public List<WorkPlace> PlacesOf(MaintenanceAsset a)
    {
        WorkPlace? own = a.Kind switch
        {
            AssetKind.Tank when a.TargetId is { } t => new() { Kind = PlaceKind.Tank, PlaceId = t }, AssetKind.Arm when a.TargetId is { } r => new() { Kind = PlaceKind.Arm, PlaceId = r }, AssetKind.Bay when a.TargetId is { } b => new() { Kind = PlaceKind.Bay, PlaceId = b },
            AssetKind.Meter when _store.Find<Meter>(a.TargetId)?.ArmId is int arm and > 0 => new() { Kind = PlaceKind.Arm, PlaceId = arm },
            AssetKind.Device when _store.Find<Equipment>(a.TargetId) is { TargetId: { } id } e => e.Target switch { EquipmentTarget.Tank => new() { Kind = PlaceKind.Tank, PlaceId = id }, EquipmentTarget.Arm => new() { Kind = PlaceKind.Arm, PlaceId = id }, EquipmentTarget.Bay => new() { Kind = PlaceKind.Bay, PlaceId = id }, _ => null }, _ => null
        };
        var all = a.Affects.Select(p => new WorkPlace { Kind = p.Kind, PlaceId = p.PlaceId }).ToList(); if (own is not null) all.Insert(0, own);
        return all.DistinctBy(p => (p.Kind, p.PlaceId)).ToList();
    }
    public MaintenanceAsset Save(MaintenanceAsset a)
    {
        a.Name = a.Name?.Trim() ?? ""; a.Affects ??= new();
        if (FromMaster(a.Kind))
        {
            var name = TargetName(a.Kind, a.TargetId) ?? throw new TmsException("Izaberite zapis na koji se oprema odnosi."); if (a.Name.Length == 0) a.Name = name;
            if (_store.Set<MaintenanceAsset>().Any(x => x.Id != a.Id && x.Kind == a.Kind && x.TargetId == a.TargetId)) throw TmsException.Conflict($"Oprema '{name}' je već na spisku za održavanje.");
        }
        else a.TargetId = null;
        Guard.Required(a.Name, "Naziv"); a.Affects = a.Affects.DistinctBy(p => (p.Kind, p.PlaceId)).ToList(); _closures.Check(a.Affects);
        if (_store.Set<MaintenanceAsset>().ToList().Any(x => x.Id != a.Id && x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))) throw TmsException.Conflict($"Oprema '{a.Name}' već postoji.");
        a.Location = Clean(a.Location); a.Manufacturer = Clean(a.Manufacturer); a.Model = Clean(a.Model); a.SerialNumber = Clean(a.SerialNumber); a.Note = Clean(a.Note);
        if (a.Id == 0) a.CreatedUtc = _journal.Now;
        else { var old = _store.Get<MaintenanceAsset>(a.Id); a.CreatedUtc = old.CreatedUtc; if (!a.Active && Orders(a.Id).Any(o => o.IsOpen)) throw TmsException.Conflict("Oprema ima otvoren radni nalog; najpre ga zatvorite."); }
        return Save<MaintenanceAsset>(a);
    }
    /// <summary>Stavka spiska za zapis iz matičnih podataka; ako je nema, dodaje se.</summary>
    public MaintenanceAsset Ensure(AssetKind kind, int? targetId)
    {
        if (!FromMaster(kind)) throw new TmsException("Izaberite opremu sa spiska.");
        if (_store.Set<MaintenanceAsset>().FirstOrDefault(x => x.Kind == kind && x.TargetId == targetId) is { } a) return a;
        var fresh = new MaintenanceAsset { Kind = kind, TargetId = targetId };
        if (kind == AssetKind.Meter && _store.Find<Meter>(targetId) is { } m) { fresh.Manufacturer = m.Manufacturer; fresh.SerialNumber = m.SerialNumber; }
        // Uređaj i ruka mogu imati isti naziv; spisak traži različite.
        var name = TargetName(kind, targetId) ?? throw new TmsException("Izaberite zapis na koji se oprema odnosi."); fresh.Name = name;
        for (var n = 2; _store.Set<MaintenanceAsset>().Any(x => x.Name == fresh.Name); n++) fresh.Name = $"{name} ({n})";
        return Save(fresh);
    }
    /// <summary>Dodaje na spisak sve rezervoare, ruke, merila i uređaje kojih na njemu nema.</summary>
    public int AddFromMaster()
    {
        var have = _store.Set<MaintenanceAsset>().ToList().Where(a => a.TargetId is not null).Select(a => (a.Kind, a.TargetId!.Value)).ToHashSet();
        var want = _store.Set<Tank>().Select(t => t.Id).ToList().Select(i => (AssetKind.Tank, i)).Concat(_store.Set<Arm>().Select(a => a.Id).ToList().Select(i => (AssetKind.Arm, i)))
            .Concat(_store.Set<Meter>().Where(m => m.Active).Select(m => m.Id).ToList().Select(i => (AssetKind.Meter, i))).Concat(_store.Set<Equipment>().Where(e => e.Active).Select(e => e.Id).ToList().Select(i => (AssetKind.Device, i))).Where(x => !have.Contains(x)).ToList();
        foreach (var (kind, id) in want) Ensure(kind, id);
        return want.Count;
    }
    public void DeleteAsset(int id)
    {
        var a = _store.Get<MaintenanceAsset>(id); if (_store.Set<WorkOrder>().Any(o => o.AssetId == id)) throw TmsException.Conflict("Oprema ima radne naloge, pa se ne briše. Isključite je sa spiska.");
        foreach (var p in _store.Set<MaintenancePlan>().Where(p => p.AssetId == id).ToList()) { _store.Remove(p); _audit.Deleted(p); }
        _store.Remove(a); _audit.Deleted(a);
    }
    public List<AssetView> Assets()
    {
        var closed = _closures.Open().Select(c => (c.Kind, c.PlaceId)).ToHashSet(); var open = OpenOrders(); var plans = Plans();
        return _store.Set<MaintenanceAsset>().OrderBy(a => a.Name).ToList().Select(a =>
        {
            var places = PlacesOf(a); var mine = open.Where(o => o.AssetId == a.Id).ToList(); var due = plans.Where(p => p.Plan.AssetId == a.Id && p.Plan.Active).Select(p => p.Due.State).ToList();
            return new AssetView(a, places.Select(_closures.Name).ToList(), places.Any(p => closed.Contains((p.Kind, p.PlaceId))) || mine.Any(o => o.OutOfService), mine.FirstOrDefault()?.Number, mine.Count, due.Count == 0 ? null : due.Max());
        }).ToList();
    }

    // ---------- Redovni pregledi ----------
    public List<PlanView> Plans()
    {
        var assets = _store.Set<MaintenanceAsset>().ToList().ToDictionary(a => a.Id); var open = OpenOrders().Where(o => o.PlanId is not null).ToList();
        return _store.Set<MaintenancePlan>().ToList().Where(p => assets.ContainsKey(p.AssetId)).Select(p =>
        {
            var a = assets[p.AssetId]; var places = PlacesOf(a); var (liters, loads) = p.EveryVolumeL > 0 || p.EveryLoads > 0 ? Throughput(places, p.LastDoneUtc) : (0m, 0);
            return new PlanView(p, a.Name, PlanRules.Due(p, LocalDay(p.LastDoneUtc), Today, liters, loads), open.FirstOrDefault(o => o.PlanId == p.Id)?.Number, places.Count > 0);
        }).OrderBy(v => v.Due.State == PlanState.Inactive ? 3 : 2 - (int)v.Due.State).ThenBy(v => v.Due.DaysLeft ?? int.MaxValue).ToList();
    }
    /// <summary>Šta je kroz mesto prošlo od zadatog trenutka, po računaru protoka. Ručni upisi i stornirana točenja se ne broje.</summary>
    public (decimal Liters, int Loads) Throughput(IEnumerable<WorkPlace> places, DateTime since)
    {
        var all = _closures.Expand(places); var arms = all.Where(p => p.Kind == PlaceKind.Arm).Select(p => p.Id).ToList(); var tanks = all.Where(p => p.Kind == PlaceKind.Tank).Select(p => p.Id).ToList(); if (arms.Count + tanks.Count == 0) return (0, 0);
        var q = _store.Set<Transaction>().Where(t => !t.Manual && !t.Reversed && t.EndedUtc > since && (t.ArmId != null && arms.Contains(t.ArmId.Value) || t.TankId != null && tanks.Contains(t.TankId.Value)));
        return (q.Sum(t => t.NetVolumeL15), q.Count());
    }
    public MaintenancePlan Save(MaintenancePlan p)
    {
        Guard.Required(p.Name, "Naziv"); var a = _store.Get<MaintenanceAsset>(p.AssetId); p.Name = p.Name.Trim(); p.Note = Clean(p.Note); p.Checklist = (p.Checklist ?? new()).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        if (p.EveryDays < 0 || p.EveryVolumeL < 0 || p.EveryLoads < 0 || p.WarnDays < 0) throw new TmsException("Rok pregleda ne može biti negativan.");
        if (p.EveryDays == 0 && p.EveryVolumeL == 0 && p.EveryLoads == 0) throw new TmsException("Unesite bar jedan rok: dane, količinu ili broj točenja.");
        if ((p.EveryVolumeL > 0 || p.EveryLoads > 0) && PlacesOf(a).Count == 0) throw new TmsException("Količina i broj točenja se prate samo za opremu vezanu za rezervoar, ruku ili ostrvo.");
        if (p.LastDoneUtc == default) p.LastDoneUtc = _journal.Now; if (p.LastDoneUtc > _journal.Now.AddMinutes(5)) throw new TmsException("Poslednji pregled ne može biti u budućnosti.");
        return Save<MaintenancePlan>(p);
    }
    public void DeletePlan(int id) { var p = _store.Get<MaintenancePlan>(id); if (OpenOrders().Any(o => o.PlanId == id)) throw TmsException.Conflict("Pregled po ovom planu je u toku; najpre zatvorite nalog."); _store.Remove(p); _audit.Deleted(p); }
    public WorkOrderResult OpenFromPlan(int planId, string? assignedTo)
    {
        var p = _store.Get<MaintenancePlan>(planId); if (OpenOrders().FirstOrDefault(o => o.PlanId == planId) is { } already) throw TmsException.Conflict($"Za ovaj pregled već postoji nalog {already.Number}.");
        var due = Plans().First(v => v.Plan.Id == planId).Due; var o = New(_store.Get<MaintenanceAsset>(p.AssetId), WorkOrderKind.Inspection, p.Name); o.PlanId = p.Id; o.PlanDueOn = due.DueOn ?? (due.State == PlanState.Overdue ? Today.AddDays(-1) : null); o.DueOn = due.DueOn; o.AssignedTo = Clean(assignedTo); o.Checks = p.Checklist.Select(c => new WorkCheck { Text = c }).ToList();
        // Oprema izlazi iz rada tek kada pregled počne, ne kada se zakaže.
        _audit.Created(o); return new(o, p.NeedsShutdown ? new() { "Kada pregled počne, oprema izlazi iz rada." } : new());
    }

    // ---------- Radni nalozi ----------
    public List<WorkOrder> OpenOrders() => _store.Set<WorkOrder>().Where(o => o.Status == WorkOrderStatus.Open || o.Status == WorkOrderStatus.InProgress || o.Status == WorkOrderStatus.Waiting).OrderByDescending(o => o.Id).ToList();
    private List<WorkOrder> Orders(int assetId) => _store.Set<WorkOrder>().Where(o => o.AssetId == assetId).ToList();
    public WorkOrderView View(WorkOrder o, decimal? rate = null) { var a = _store.Find<MaintenanceAsset>(o.AssetId); return new(o, a?.Name ?? $"#{o.AssetId}", Math.Round(o.Cost(rate ?? Settings().HourlyRate), 2), o.IsOpen && o.DueOn < Today, a is null ? new() : PlacesOf(a).Select(_closures.Name).ToList()); }
    public List<WorkOrderView> Orders(bool open, int? assetId, int take = 300)
    {
        var q = _store.Set<WorkOrder>().Where(o => assetId == null || o.AssetId == assetId); var rate = Settings().HourlyRate;
        q = open ? q.Where(o => o.Status == WorkOrderStatus.Open || o.Status == WorkOrderStatus.InProgress || o.Status == WorkOrderStatus.Waiting) : q.Where(o => o.Status == WorkOrderStatus.Closed || o.Status == WorkOrderStatus.Cancelled);
        return q.OrderByDescending(o => o.Id).Take(take).ToList().Select(o => View(o, rate)).ToList();
    }
    private WorkOrder New(MaintenanceAsset a, WorkOrderKind kind, string title)
    {
        var last = _store.Set<WorkOrder>().Select(o => o.Id).OrderByDescending(i => i).FirstOrDefault();
        return _store.Add(new WorkOrder { Number = $"RN-{last + 1:000000}", Kind = kind, AssetId = a.Id, Title = title.Trim(), ReportedBy = _journal.Operator, ReportedUtc = _journal.Now });
    }
    public WorkOrderResult Open(WorkOrderInput input, IReadOnlyList<string>? evidence = null)
    {
        Guard.Required(input.Title, "Naslov"); var a = input.AssetId is { } id ? _store.Get<MaintenanceAsset>(id) : Ensure(input.TargetKind ?? throw new TmsException("Izaberite opremu sa spiska."), input.TargetId);
        if (!a.Active) throw TmsException.Conflict($"Oprema '{a.Name}' je isključena sa spiska."); if (input.Kind == WorkOrderKind.Inspection) throw new TmsException("Redovan pregled se otvara iz plana.");
        var o = New(a, input.Kind, input.Title!); o.Description = Clean(input.Description); o.AssignedTo = Clean(input.AssignedTo); o.DueOn = input.DueOn; o.SignalKey = input.SignalKey; o.Evidence = evidence?.ToList() ?? new(); _audit.Created(o);
        _journal.Write(LogCategory.Operator, $"Otvoren radni nalog {o.Number} za {a.Name}: {o.Title}"); return new(o, input.OutOfService ? TakeOut(o, a) : new());
    }
    private List<string> TakeOut(WorkOrder o, MaintenanceAsset a)
    {
        o.OutOfService = true; o.DownFromUtc ??= _journal.Now; var places = PlacesOf(a); if (places.Count == 0) return new() { "Oprema nije vezana ni za jedno mesto, pa se ništa ne zatvara; beleži se samo da ne radi." };
        var impact = _closures.Impact(places); _closures.Close(ClosureSource.WorkOrder, o.Id, o.Number, places); return impact;
    }
    private WorkOrder Editable(int id, int version) { var o = _store.Get<WorkOrder>(id); Concurrency.Check(o, version); return o.IsOpen ? o : throw TmsException.Conflict($"Radni nalog {o.Number} je završen i ne menja se."); }

    public WorkOrderResult Edit(int id, WorkOrderEdit e)
    {
        var o = Editable(id, e.Version); Guard.Required(e.Title, "Naslov"); if (e.OtherCost < 0) throw new TmsException("Trošak ne može biti negativan.");
        if (o.OutOfService && !e.OutOfService) throw TmsException.Conflict("Oprema se vraća u rad tek kada se nalog zatvori.");
        var before = Audit.Copy(o); o.Title = e.Title!.Trim(); o.Description = Clean(e.Description); o.AssignedTo = Clean(e.AssignedTo); o.DueOn = e.DueOn; o.OtherCost = e.OtherCost;
        if (e.Checks is { } checks) { if (checks.Count != o.Checks.Count || checks.Where((c, i) => c.Text != o.Checks[i].Text).Any()) throw new TmsException("Stavke kontrolne liste se ne menjaju na nalogu."); o.Checks = checks.Select(c => new WorkCheck { Text = c.Text, Ok = c.Ok, Note = Clean(c.Note) }).ToList(); }
        var warnings = e.OutOfService && !o.OutOfService ? TakeOut(o, _store.Get<MaintenanceAsset>(o.AssetId)) : new(); _audit.Updated(before, o); return new(o, warnings);
    }
    public WorkOrderResult Start(int id, int version)
    {
        var o = Editable(id, version); if (o.Status == WorkOrderStatus.InProgress) throw TmsException.Conflict("Rad na nalogu je već u toku."); var before = Audit.Copy(o); o.Status = WorkOrderStatus.InProgress; o.StartedUtc ??= _journal.Now; o.WaitingFor = null;
        var warnings = !o.OutOfService && o.PlanId is { } p && _store.Find<MaintenancePlan>(p)?.NeedsShutdown == true ? TakeOut(o, _store.Get<MaintenanceAsset>(o.AssetId)) : new(); _audit.Updated(before, o); return new(o, warnings);
    }
    public WorkOrder Wait(int id, int version, string? reason)
    {
        var o = Editable(id, version); Guard.Required(reason, "Na šta se čeka"); var before = Audit.Copy(o); o.Status = WorkOrderStatus.Waiting; o.WaitingFor = reason!.Trim(); _audit.Updated(before, o); return o;
    }
    public WorkOrder AddHours(int id, int version, decimal hours, string? note)
    {
        var o = Editable(id, version); if (hours is <= 0 or > 1000) throw new TmsException("Broj sati mora biti veći od nule."); var before = Audit.Copy(o); o.Entries = o.Entries.Append(new WorkEntry { AtUtc = _journal.Now, By = _journal.Operator, Hours = hours, Note = Clean(note) }).ToList(); _audit.Updated(before, o); return o;
    }
    /// <summary>Utrošak dela se odmah skida sa stanja; negativna količina vraća deo na policu.</summary>
    public WorkOrder UsePart(int id, int version, int partId, decimal quantity)
    {
        var o = Editable(id, version); var p = _store.Get<SparePart>(partId); if (quantity == 0) throw new TmsException("Količina ne može biti nula."); var line = o.Parts.FirstOrDefault(x => x.PartId == partId);
        if (quantity > 0 && quantity > p.Stock) throw TmsException.Conflict($"Dela '{p.Name}' na stanju ima {p.Stock:0.###} {p.Unit}.");
        if (quantity < 0 && -quantity > (line?.Quantity ?? 0)) throw TmsException.Conflict("Ne može se vratiti više nego što je na nalogu utrošeno.");
        var before = Audit.Copy(o); var parts = o.Parts.Select(x => new WorkPart { PartId = x.PartId, Name = x.Name, Quantity = x.PartId == partId ? x.Quantity + quantity : x.Quantity, UnitPrice = x.UnitPrice }).Where(x => x.Quantity > 0).ToList();
        if (line is null) parts.Add(new WorkPart { PartId = p.Id, Name = p.Name, Quantity = quantity, UnitPrice = p.UnitPrice });
        o.Parts = parts; p.Stock -= quantity; _audit.Updated(before, o); return o;
    }
    public async Task<WorkOrder> CloseAsync(int id, int version, string? finding, CancellationToken ct = default)
    {
        var o = Editable(id, version); if (string.IsNullOrWhiteSpace(finding)) throw new TmsException("Nalog se zatvara tek kada upišete nalaz: šta je nađeno i šta je urađeno.");
        if (o.Checks.Any(c => c.Ok is null)) throw new TmsException("Odgovorite na sve stavke kontrolne liste, pa zatvorite nalog."); EnsureNoPermit(o);
        var before = Audit.Copy(o); o.StartedUtc ??= _journal.Now; o.HourlyRate = Settings().HourlyRate; Finish(o, WorkOrderStatus.Closed, finding!);
        if (o.PlanId is { } planId && _store.Find<MaintenancePlan>(planId) is { } plan) plan.LastDoneUtc = _journal.Now;
        _audit.Updated(before, o); _journal.Write(LogCategory.Operator, $"Zatvoren radni nalog {o.Number}: {o.Finding}"); await _closures.ReleaseAsync(ClosureSource.WorkOrder, o.Id, ct); return o;
    }
    public async Task<WorkOrder> CancelAsync(int id, int version, string? reason, CancellationToken ct = default)
    {
        var o = Editable(id, version); Guard.Required(reason, "Razlog"); if (o.Parts.Count > 0) throw TmsException.Conflict("Na nalogu su utrošeni delovi; vratite ih na stanje ili zatvorite nalog sa nalazom."); EnsureNoPermit(o);
        var before = Audit.Copy(o); Finish(o, WorkOrderStatus.Cancelled, reason!); _audit.Updated(before, o); _journal.Write(LogCategory.Operator, $"Otkazan radni nalog {o.Number}: {o.Finding}"); await _closures.ReleaseAsync(ClosureSource.WorkOrder, o.Id, ct); return o;
    }
    private void Finish(WorkOrder o, WorkOrderStatus status, string finding) { o.Status = status; o.Finding = finding.Trim(); o.ClosedUtc = _journal.Now; o.ClosedBy = _journal.Operator; o.WaitingFor = null; if (o.OutOfService) o.DownToUtc = _journal.Now; }
    private void EnsureNoPermit(WorkOrder o)
    {
        if (_store.Set<WorkPermit>().Where(p => p.WorkOrderId == o.Id).ToList().FirstOrDefault(p => p.IsOpen) is { } p) throw TmsException.Conflict($"Uz nalog je otvorena dozvola za rad {p.Number}; najpre zatvorite dozvolu.");
    }

    // ---------- Rezervni delovi ----------
    public List<PartView> Parts() => _store.Set<SparePart>().OrderBy(p => p.Name).ToList().Select(p => new PartView(p, p.Active && p.Stock < p.Minimum)).ToList();
    public SparePart Save(SparePart p)
    {
        Guard.Required(p.Name, "Naziv"); Guard.Required(p.Unit, "Jedinica"); if (p.Stock < 0 || p.Minimum < 0 || p.UnitPrice < 0) throw new TmsException("Stanje, najmanja količina i cena ne mogu biti negativni.");
        p.Name = p.Name.Trim(); p.Unit = p.Unit.Trim(); p.Code = Clean(p.Code); p.Shelf = Clean(p.Shelf); p.Note = Clean(p.Note);
        if (_store.Set<SparePart>().ToList().Any(x => x.Id != p.Id && (x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && x.Code == p.Code))) throw TmsException.Conflict($"Deo '{p.Name}' već postoji.");
        // Izmena podataka o delu ne menja stanje: ono se menja prijemom, ispravkom i utroškom.
        if (p.Id != 0) p.Stock = _store.Get<SparePart>(p.Id).Stock; return Save<SparePart>(p);
    }
    public SparePart Adjust(int id, int version, decimal change, string? note)
    {
        var p = _store.Get<SparePart>(id); Concurrency.Check(p, version); Guard.Required(note, "Napomena"); if (change == 0) throw new TmsException("Količina ne može biti nula."); if (p.Stock + change < 0) throw TmsException.Conflict($"Dela '{p.Name}' na stanju ima {p.Stock:0.###} {p.Unit}.");
        var before = Audit.Copy(p); p.Stock += change; _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Stanje dela {p.Name} promenjeno za {change:0.###} {p.Unit}: {note!.Trim()}"); return p;
    }
    public void DeletePart(int id) { var p = _store.Get<SparePart>(id); if (p.Stock != 0) throw TmsException.Conflict("Deo je na stanju, pa se ne briše."); _store.Remove(p); _audit.Deleted(p); }

    // ---------- Izveštaj ----------
    public MaintenanceReport Report(DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber > 1100) throw new TmsException("Period izveštaja nije ispravan.");
        DateTime a = _terminal.ToUtc(from.ToDateTime(TimeOnly.MinValue)), b = _terminal.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)); if (b > _journal.Now) b = _journal.Now;
        var orders = _store.Set<WorkOrder>().Where(o => o.Status != WorkOrderStatus.Cancelled && o.ReportedUtc <= b && (o.ClosedUtc == null || o.ClosedUtc >= a)).ToList().ToLookup(o => o.AssetId);
        var overdue = Plans().Where(p => p.Due.State == PlanState.Overdue && to >= Today).ToLookup(p => p.Plan.AssetId); var rate = Settings().HourlyRate;
        var rows = _store.Set<MaintenanceAsset>().OrderBy(x => x.Name).ToList().Where(x => x.Active || orders[x.Id].Any()).Select(x =>
        {
            var mine = orders[x.Id].ToList(); var start = x.CreatedUtc > a ? x.CreatedUtc : a; var faults = mine.Where(o => o.Kind == WorkOrderKind.Fault && o.ReportedUtc >= a).ToList(); var closed = mine.Where(o => o.ClosedUtc is { } c && c >= a && c <= b).ToList();
            var down = ReliabilityRules.DownHours(mine.Where(o => o.DownFromUtc is not null).Select(o => (o.DownFromUtc!.Value, o.DownToUtc ?? _journal.Now)), start, b);
            var repairs = closed.Where(o => o.Kind == WorkOrderKind.Fault).Select(o => (decimal)(o.ClosedUtc!.Value - (o.DownFromUtc ?? o.StartedUtc ?? o.ReportedUtc)).TotalHours).ToList();
            var late = closed.Count(o => o.PlanDueOn is { } due && LocalDay(o.ClosedUtc!.Value) > due) + overdue[x.Id].Count();
            return new AssetReport(x.Id, x.Name, x.Kind, ReliabilityRules.Of(start, b, down, faults.Count, repairs), mine.Count, late, closed.Sum(o => o.Parts.Sum(p => p.Quantity * p.UnitPrice)), closed.Sum(o => o.Hours), Math.Round(closed.Sum(o => o.Cost(rate)), 2));
        }).ToList();
        return new(from, to, rows, rows.Sum(r => r.LateInspections), rows.Sum(r => r.Cost), rows.Sum(r => r.Reliability.Faults));
    }
}
