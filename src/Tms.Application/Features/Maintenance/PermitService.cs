using System.Globalization;
using System.Net;
using System.Text;
using Tms.Application.Localization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record PermitInput(int Version, int TypeId, int? WorkOrderId, string? Work, string? Location, List<WorkPlace>? Places, string? Contractor, string? Responsible, DateTime ValidFromUtc, DateTime ValidToUtc, List<IsolationPoint>? Isolations, string? Note);
public record GasInput(string Gas, decimal Value);
/// <param name="GasProblem">Zašto merenje gasa trenutno ne dozvoljava rad; prazno kada je u redu ili se ne traži.</param>
public record PermitView(WorkPermit Permit, string TypeName, WorkPermitKind Kind, List<string> Places, bool AreaClosed, bool Expired, string? GasProblem, List<string> Conflicts, List<string> Running, bool MayApprove, string? OrderNumber, List<GasLimit> GasLimits);

/// <summary>
/// Dozvole za rad: zahtev, odobrenje drugog lica, početak tek kada su mere ispunjene, prekid, produženje i zatvaranje.
/// Program beleži i ne odobrava nova točenja na zatvorenom mestu; stvarno isključenje energije i merenje gasa rade ljudi.
/// </summary>
public class PermitService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly IOperatorContext _op; private readonly ClosureService _closures; private readonly MaintenanceService _maintenance; private readonly TerminalService _terminal;
    public PermitService(ITmsStore store, Journal journal, Audit audit, IOperatorContext op, ClosureService closures, MaintenanceService maintenance, TerminalService terminal) { _store = store; _journal = journal; _audit = audit; _op = op; _closures = closures; _maintenance = maintenance; _terminal = terminal; }
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ---------- Vrste ----------
    public List<WorkPermitType> Types() => _store.Set<WorkPermitType>().OrderBy(t => t.Name).ToList();
    public WorkPermitType Save(WorkPermitType t)
    {
        Guard.Required(t.Name, "Naziv"); t.Name = t.Name.Trim(); t.Note = Clean(t.Note); t.Measures = (t.Measures ?? new()).Select(m => m.Trim()).Where(m => m.Length > 0).Distinct().ToList(); t.GasLimits ??= new();
        if (_store.Set<WorkPermitType>().ToList().Any(x => x.Id != t.Id && x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase))) throw TmsException.Conflict($"Vrsta dozvole '{t.Name}' već postoji.");
        if (t.Measures.Count == 0) throw new TmsException("Vrsta dozvole mora imati bar jednu meru."); if (t.GasRepeatMinutes < 0 || t.MaxHours < 0) throw new TmsException("Trajanje ne može biti negativno.");
        foreach (var l in t.GasLimits) { Guard.Required(l.Gas, "Gas"); Guard.Required(l.Unit, "Jedinica"); l.Gas = l.Gas.Trim(); l.Unit = l.Unit.Trim(); if (l.Min is null && l.Max is null || l.Min > l.Max) throw new TmsException($"Unesite ispravnu granicu za {l.Gas}."); }
        if (t.GasLimits.GroupBy(l => l.Gas.ToUpperInvariant()).Any(g => g.Count() > 1)) throw new TmsException("Isti gas je upisan dva puta.");
        if (t.Id == 0) { var added = _store.Add(t); _audit.Created(added); return added; }
        var old = _store.Get<WorkPermitType>(t.Id); Concurrency.Check(old, t.Version); var changes = Audit.Diff(old, t); _store.Update(t); var saved = _store.Get<WorkPermitType>(t.Id); _audit.Updated(saved, changes); return saved;
    }
    public void DeleteType(int id) { var t = _store.Get<WorkPermitType>(id); if (_store.Set<WorkPermit>().Any(p => p.TypeId == id)) throw TmsException.Conflict("Po ovoj vrsti postoje dozvole, pa se ne briše. Isključite je."); _store.Remove(t); _audit.Deleted(t); }

    public const string ExampleNote = "Primer iz programa. Uporedite ga sa propisima i postupkom terminala pre upotrebe.";
    private static readonly (WorkPermitKind Kind, string Name, bool Gas, bool Isolation, string[] Measures)[] Examples =
    {
        (WorkPermitKind.HotWork, "Vrući radovi", true, false, new[] { "Zapaljiv materijal je uklonjen ili pokriven", "Aparat za gašenje je na mestu rada", "Određeno je lice koje nadgleda rad i sprečava požar", "Mesto rada je ograđeno i obeleženo" }),
        (WorkPermitKind.ConfinedSpace, "Ulazak u zatvoren prostor", true, true, new[] { "Prostor je ispražnjen i provetren", "Ispred ulaza stalno stoji lice koje nadgleda rad", "Oprema za spasavanje je na mestu", "Dogovoren je način javljanja sa licima unutra" }),
        (WorkPermitKind.Height, "Rad na visini", false, false, new[] { "Skela ili platforma je pregledana", "Lica nose opremu za zaštitu od pada", "Prostor ispod mesta rada je ograđen" }),
        (WorkPermitKind.Isolation, "Isključenje energije", false, true, new[] { "Lica na koja isključenje utiče su obaveštena", "Proverom je potvrđeno da energije nema" }),
        (WorkPermitKind.Excavation, "Iskop", false, false, new[] { "Podzemne cevi i kablovi su pronađeni i obeleženi", "Ivice iskopa su osigurane", "Iskop je ograđen i osvetljen" }),
        (WorkPermitKind.General, "Opšti radovi", false, false, new[] { "Izvođač je upoznat sa pravilima terminala", "Mesto rada je pregledano pre početka" })
    };
    /// <summary>Dodaje primere kojih nema. Granice za gas se ne upisuju: dok ih terminal ne unese, rad po takvoj dozvoli ne može da počne.</summary>
    public int AddExamples()
    {
        var language = _terminal.Current().DocumentLanguage; string L(string s) => MessageCatalog.Translate(s, language); var have = Types(); var added = 0;
        foreach (var e in Examples.Where(e => have.All(t => t.Kind != e.Kind))) { Save(new WorkPermitType { Name = L(e.Name), Kind = e.Kind, GasRequired = e.Gas, IsolationRequired = e.Isolation, Measures = e.Measures.Select(L).ToList(), Note = L(ExampleNote) }); added++; }
        return added;
    }

    // ---------- Pregled ----------
    private static bool Live(WorkPermit p) => p.Status is WorkPermitStatus.Active or WorkPermitStatus.Suspended;
    private bool AreaClosed(WorkPermit p) => _store.Set<EquipmentClosure>().Any(c => c.Source == ClosureSource.Permit && c.SourceId == p.Id && c.ReleasedUtc == null);
    private bool Same(int? id, string? name) => id is { } i && _op.UserId is { } me ? i == me : string.Equals(name?.Trim(), _op.Name?.Trim(), StringComparison.OrdinalIgnoreCase);
    private bool Own(WorkPermit p) => Same(p.RequestedByUserId, p.RequestedBy) || (p.EditedByUserId is not null || p.EditedBy is not null) && Same(p.EditedByUserId, p.EditedBy);
    private List<WorkPermit> OpenPermits() => _store.Set<WorkPermit>().Where(p => p.Status == WorkPermitStatus.Requested || p.Status == WorkPermitStatus.Approved || p.Status == WorkPermitStatus.Active || p.Status == WorkPermitStatus.Suspended).ToList();

    public PermitView View(WorkPermit p)
    {
        var t = _store.Find<WorkPermitType>(p.TypeId); var expired = p.Status is WorkPermitStatus.Approved || Live(p) ? p.ValidToUtc < _journal.Now : false;
        return new(p, t?.Name ?? $"#{p.TypeId}", t?.Kind ?? WorkPermitKind.General, p.Places.Select(_closures.Name).ToList(), AreaClosed(p), expired, p.IsOpen && t is not null ? PermitRules.GasProblem(t, p.Gas, _journal.Now) : null,
            p.IsOpen ? Conflicts(p) : new(), p.Status is WorkPermitStatus.Approved || Live(p) ? _closures.Running(p.Places) : new(), p.Status == WorkPermitStatus.Requested && !Own(p), _store.Find<WorkOrder>(p.WorkOrderId)?.Number, t?.GasLimits ?? new());
    }
    public List<PermitView> List(bool open, int take = 200) => (open ? OpenPermits() : _store.Set<WorkPermit>().Where(p => p.Status == WorkPermitStatus.Closed || p.Status == WorkPermitStatus.Rejected || p.Status == WorkPermitStatus.Cancelled).OrderByDescending(p => p.Id).Take(take).ToList()).OrderByDescending(p => p.Id).Select(View).ToList();

    /// <summary>Šta se u isto vreme radi na istom mestu: druge dozvole i nalozi na kojima je rad u toku. Ruka je deo svog ostrva.</summary>
    public List<string> Conflicts(WorkPermit p)
    {
        var mine = _closures.Expand(p.Places).ToHashSet(); var place = NameMatcher.Plain(p.Location); var list = new List<string>();
        foreach (var o in OpenPermits().Where(o => o.Id != p.Id && o.Status != WorkPermitStatus.Requested))
        {
            // Nezatvorena dozvola traje i posle roka: radovi možda nisu gotovi.
            var until = Live(o) && o.ValidToUtc < _journal.Now ? DateTime.MaxValue : o.ValidToUtc;
            if (PermitRules.Overlap(p.ValidFromUtc, p.ValidToUtc, o.ValidFromUtc, until) && (_closures.Expand(o.Places).Any(mine.Contains) || NameMatcher.Plain(o.Location) == place)) list.Add($"Dozvola {o.Number} na istom mestu: {o.Work}");
        }
        var assets = _store.Set<MaintenanceAsset>().ToList().ToDictionary(a => a.Id);
        foreach (var o in _maintenance.OpenOrders().Where(o => o.Id != p.WorkOrderId && o.Status == WorkOrderStatus.InProgress))
            if (assets.TryGetValue(o.AssetId, out var a) && _closures.Expand(_maintenance.PlacesOf(a)).Any(mine.Contains)) list.Add($"Radni nalog {o.Number} na istom mestu: {o.Title}");
        return list;
    }

    // ---------- Zahtev i odobrenje ----------
    private WorkPermit Get(int id, int version, params WorkPermitStatus[] allowed)
    {
        var p = _store.Get<WorkPermit>(id); Concurrency.Check(p, version); return allowed.Contains(p.Status) ? p : throw TmsException.Conflict($"Dozvola {p.Number} nije u stanju u kom je to moguće.");
    }
    private void Event(WorkPermit p, WorkPermitStatus status, string? note) { p.Status = status; p.Events = p.Events.Append(new PermitEvent { AtUtc = _journal.Now, Status = status, By = _journal.Operator, Note = Clean(note), ValidToUtc = p.ValidToUtc }).ToList(); }
    private void CheckHours(WorkPermitType t, DateTime from, DateTime to) { if (t.MaxHours > 0 && to - from > TimeSpan.FromHours(t.MaxHours)) throw new TmsException($"Dozvola ove vrste traje najviše {t.MaxHours} sati."); }
    public WorkPermit Request(PermitInput input) => Write(null, input);
    public WorkPermit Edit(int id, PermitInput input) => Write(Get(id, input.Version, WorkPermitStatus.Requested), input);
    private WorkPermit Write(WorkPermit? p, PermitInput input)
    {
        Guard.Required(input.Work, "Opis radova"); Guard.Required(input.Location, "Mesto rada"); var t = _store.Get<WorkPermitType>(input.TypeId); if (!t.Active && p?.TypeId != t.Id) throw TmsException.Conflict($"Vrsta dozvole '{t.Name}' je isključena.");
        DateTime from = Audit.Utc(input.ValidFromUtc), to = Audit.Utc(input.ValidToUtc); if (to <= from) throw new TmsException("Kraj važenja mora biti posle početka."); if (to <= _journal.Now) throw new TmsException("Važenje dozvole je već prošlo."); CheckHours(t, from, to);
        if (input.WorkOrderId is { } order && !_store.Get<WorkOrder>(order).IsOpen) throw TmsException.Conflict("Radni nalog je završen; izaberite otvoren nalog."); var places = (input.Places ?? new()).DistinctBy(x => (x.Kind, x.PlaceId)).ToList(); _closures.Check(places);
        var points = (input.Isolations ?? new()).Where(i => !string.IsNullOrWhiteSpace(i.Point)).Select(i => new IsolationPoint { Point = i.Point.Trim(), Method = Clean(i.Method) }).ToList(); if (t.IsolationRequired && points.Count == 0) throw new TmsException("Ova vrsta dozvole traži bar jednu tačku isključenja.");
        var created = p is null; var before = p is null ? null : Audit.Copy(p);
        if (p is null)
        {
            var last = _store.Set<WorkPermit>().Select(x => x.Id).OrderByDescending(i => i).FirstOrDefault();
            p = _store.Add(new WorkPermit { Number = $"DR-{last + 1:000000}", RequestedByUserId = _op.UserId, RequestedBy = _op.Name, RequestedUtc = _journal.Now });
        }
        else { p.EditedByUserId = _op.UserId; p.EditedBy = _op.Name; }
        if (created || p.TypeId != t.Id) p.Measures = t.Measures.Select(m => new PermitMeasure { Text = m }).ToList();
        p.TypeId = t.Id; p.WorkOrderId = input.WorkOrderId; p.Work = input.Work!.Trim(); p.Location = input.Location!.Trim(); p.Places = places; p.Contractor = Clean(input.Contractor); p.Responsible = Clean(input.Responsible); p.ValidFromUtc = from; p.ValidToUtc = to; p.Isolations = points; p.Note = Clean(input.Note);
        if (created) { Event(p, WorkPermitStatus.Requested, null); _audit.Created(p); _journal.Write(LogCategory.Operator, $"Tražena dozvola za rad {p.Number}: {p.Work} ({p.Location})."); } else _audit.Updated(before!, p);
        return p;
    }
    public WorkPermit Approve(int id, int version, string? conflictNote)
    {
        var p = Get(id, version, WorkPermitStatus.Requested); if (Own(p)) throw new TmsException("Dozvolu odobrava drugo lice, a ne onaj ko ju je tražio ili menjao.", 403);
        if (p.ValidToUtc <= _journal.Now) throw new TmsException("Važenje dozvole je već prošlo."); if (Conflicts(p) is { Count: > 0 } clash && string.IsNullOrWhiteSpace(conflictNote)) throw new TmsException("Na istom mestu se u isto vreme radi još nešto. Upišite kako su radovi usklađeni.", 409, clash);
        var before = Audit.Copy(p); p.ApprovedByUserId = _op.UserId; p.ApprovedBy = _op.Name; p.ApprovedUtc = _journal.Now; p.ConflictNote = Clean(conflictNote); Event(p, WorkPermitStatus.Approved, p.ConflictNote); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Odobrena dozvola za rad {p.Number}."); return p;
    }
    public WorkPermit Reject(int id, int version, string? reason)
    {
        var p = Get(id, version, WorkPermitStatus.Requested); Guard.Required(reason, "Razlog"); var before = Audit.Copy(p); p.ClosedUtc = _journal.Now; Event(p, WorkPermitStatus.Rejected, reason); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Odbijena dozvola za rad {p.Number}. Razlog: {reason!.Trim()}"); return p;
    }

    // ---------- Mere pre početka ----------
    public WorkPermit Measure(int id, int version, int index, bool done)
    {
        var p = Get(id, version, WorkPermitStatus.Approved, WorkPermitStatus.Suspended); if (index < 0 || index >= p.Measures.Count) throw TmsException.NotFound("Mera"); var before = Audit.Copy(p);
        p.Measures = p.Measures.Select((m, i) => i != index ? m : new PermitMeasure { Text = m.Text, DoneUtc = done ? _journal.Now : null, DoneBy = done ? _journal.Operator : null }).ToList(); _audit.Updated(before, p); return p;
    }
    /// <summary>Upis merenja gasa. Vrednost van granica odmah prekida rad po dozvoli.</summary>
    public WorkPermit Gas(int id, int version, string? instrument, List<GasInput>? values)
    {
        var p = Get(id, version, WorkPermitStatus.Approved, WorkPermitStatus.Active, WorkPermitStatus.Suspended); var t = _store.Get<WorkPermitType>(p.TypeId); if (t.GasLimits.Count == 0) throw TmsException.Conflict("Najpre unesite granice za gas u vrsti dozvole.");
        Guard.Required(instrument, "Instrument"); if (values is null || values.Count == 0) throw new TmsException("Unesite bar jednu izmerenu vrednost."); var before = Audit.Copy(p); var added = new List<GasReading>();
        foreach (var v in values)
        {
            var l = t.GasLimits.FirstOrDefault(l => l.Gas.Equals(v.Gas?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new TmsException($"Gas '{v.Gas}' nije u vrsti dozvole.");
            added.Add(new GasReading { AtUtc = _journal.Now, Gas = l.Gas, Unit = l.Unit, Value = v.Value, Min = l.Min, Max = l.Max, Ok = PermitRules.InLimits(l, v.Value), Instrument = instrument!.Trim(), By = _journal.Operator });
        }
        p.Gas = p.Gas.Concat(added).ToList();
        if (p.Status == WorkPermitStatus.Active && added.Any(r => !r.Ok)) { Event(p, WorkPermitStatus.Suspended, "Merenje gasa je van granica."); _journal.Write(LogCategory.Operator, $"Rad po dozvoli {p.Number} je prekinut: merenje gasa je van granica."); }
        _audit.Updated(before, p); return p;
    }
    public WorkPermit Isolate(int id, int version, int index, string? lockNumber)
    {
        var p = Get(id, version, WorkPermitStatus.Approved, WorkPermitStatus.Suspended); if (index < 0 || index >= p.Isolations.Count) throw TmsException.NotFound("Tačka isključenja"); var before = Audit.Copy(p);
        p.Isolations = p.Isolations.Select((x, i) => i != index ? x : new IsolationPoint { Point = x.Point, Method = x.Method, LockNumber = Clean(lockNumber), IsolatedUtc = _journal.Now, IsolatedBy = _journal.Operator }).ToList(); _audit.Updated(before, p); return p;
    }
    public WorkPermit Restore(int id, int version, int index)
    {
        var p = _store.Get<WorkPermit>(id); if (p.Status == WorkPermitStatus.Active) throw TmsException.Conflict("Najpre prekinite rad po dozvoli, pa vraćajte energiju.");
        p = Get(id, version, WorkPermitStatus.Approved, WorkPermitStatus.Suspended); if (index < 0 || index >= p.Isolations.Count) throw TmsException.NotFound("Tačka isključenja"); if (p.Isolations[index] is not { IsolatedUtc: not null, RestoredUtc: null }) throw TmsException.Conflict("Ova tačka nije isključena.");
        var before = Audit.Copy(p); p.Isolations = p.Isolations.Select((x, i) => i != index ? x : new IsolationPoint { Point = x.Point, Method = x.Method, LockNumber = x.LockNumber, IsolatedUtc = x.IsolatedUtc, IsolatedBy = x.IsolatedBy, RestoredUtc = _journal.Now, RestoredBy = _journal.Operator }).ToList(); _audit.Updated(before, p); return p;
    }

    // ---------- Rad ----------
    /// <summary>Zatvara izabrana mesta za nova točenja pre početka rada, da se ono što teče u miru završi.</summary>
    public WorkPermit CloseArea(int id, int version)
    {
        var p = Get(id, version, WorkPermitStatus.Approved); if (p.ValidToUtc <= _journal.Now) throw new TmsException("Važenje dozvole je već prošlo."); if (p.Places.Count == 0) throw new TmsException("Na dozvoli nije izabrano nijedno mesto za zatvaranje."); _closures.Close(ClosureSource.Permit, p.Id, p.Number, p.Places); return p;
    }
    private void EnsureReady(WorkPermit p, DateTime? gasAfter)
    {
        var t = _store.Get<WorkPermitType>(p.TypeId); var now = _journal.Now; if (now < p.ValidFromUtc || now >= p.ValidToUtc) throw TmsException.Conflict("Dozvola u ovom trenutku ne važi.");
        if (p.Measures.FirstOrDefault(m => m.DoneUtc is null) is { } open) throw TmsException.Conflict($"Mera nije potvrđena: {open.Text}");
        if (p.Isolations.FirstOrDefault(i => i.IsolatedUtc is null || i.RestoredUtc is not null) is { } point) throw TmsException.Conflict($"Nije potvrđeno isključenje: {point.Point}");
        if (PermitRules.GasProblem(t, p.Gas, now) is { } gas) throw TmsException.Conflict(gas);
        if (t.GasRequired && gasAfter is { } after && t.GasLimits.Any(l => !p.Gas.Any(r => r.AtUtc >= after && r.Gas.Equals(l.Gas, StringComparison.OrdinalIgnoreCase)))) throw TmsException.Conflict("Posle prekida rada gas mora ponovo da se izmeri.");
    }
    public WorkPermit Start(int id, int version)
    {
        var p = Get(id, version, WorkPermitStatus.Approved); EnsureReady(p, null);
        // Mesto ostaje zatvoreno i kada rad još ne može da počne: tako se čeka samo da se završi ono što već teče.
        if (p.Places.Count > 0) _closures.Close(ClosureSource.Permit, p.Id, p.Number, p.Places);
        if (_closures.Running(p.Places) is { Count: > 0 } running) throw new TmsException("Mesto je zatvoreno za nova točenja. Rad može da počne kada se završi ono što je u toku.", 409, running) { KeepChanges = true };
        var before = Audit.Copy(p); p.StartedUtc = _journal.Now; Event(p, WorkPermitStatus.Active, null); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Počeo rad po dozvoli {p.Number}."); return p;
    }
    public WorkPermit Suspend(int id, int version, string? reason)
    {
        var p = Get(id, version, WorkPermitStatus.Active); Guard.Required(reason, "Razlog"); var before = Audit.Copy(p); Event(p, WorkPermitStatus.Suspended, reason); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Prekinut rad po dozvoli {p.Number}. Razlog: {reason!.Trim()}"); return p;
    }
    public WorkPermit Resume(int id, int version)
    {
        var p = Get(id, version, WorkPermitStatus.Suspended); EnsureReady(p, p.Events.LastOrDefault(e => e.Status == WorkPermitStatus.Suspended)?.AtUtc); if (_closures.Running(p.Places) is { Count: > 0 } running) throw new TmsException("Na mestu rada je nešto u toku.", 409, running);
        var before = Audit.Copy(p); Event(p, WorkPermitStatus.Active, null); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Nastavljen rad po dozvoli {p.Number}."); return p;
    }
    public WorkPermit Extend(int id, int version, DateTime until, string? note, string? conflictNote)
    {
        var p = Get(id, version, WorkPermitStatus.Approved, WorkPermitStatus.Active, WorkPermitStatus.Suspended); if (Own(p)) throw new TmsException("Dozvolu produžava drugo lice, a ne onaj ko ju je tražio ili menjao.", 403); Guard.Required(note, "Razlog");
        until = Audit.Utc(until); if (until <= p.ValidToUtc || until <= _journal.Now) throw new TmsException("Novi kraj važenja mora biti posle sadašnjeg."); CheckHours(_store.Get<WorkPermitType>(p.TypeId), p.ValidFromUtc, until);
        var before = Audit.Copy(p); var known = Conflicts(p); p.ValidToUtc = until;
        if (Conflicts(p).Except(known).ToList() is { Count: > 0 } clash && string.IsNullOrWhiteSpace(conflictNote)) { p.ValidToUtc = before.ValidToUtc; throw new TmsException("Na istom mestu se u isto vreme radi još nešto. Upišite kako su radovi usklađeni.", 409, clash); }
        p.ConflictNote = Clean(conflictNote) ?? p.ConflictNote; Event(p, p.Status, note); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Produžena dozvola za rad {p.Number}. Razlog: {note!.Trim()}"); return p;
    }
    private static void EnsureRestored(WorkPermit p) { if (p.Isolations.FirstOrDefault(i => i.IsolatedUtc is not null && i.RestoredUtc is null) is { } open) throw TmsException.Conflict($"Nije potvrđeno vraćanje: {open.Point}"); }
    public async Task<WorkPermit> CloseAsync(int id, int version, string? note, CancellationToken ct = default)
    {
        var p = Get(id, version, WorkPermitStatus.Active, WorkPermitStatus.Suspended); Guard.Required(note, "Stanje posle radova"); EnsureRestored(p);
        var before = Audit.Copy(p); p.ClosedUtc = _journal.Now; Event(p, WorkPermitStatus.Closed, note); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Zatvorena dozvola za rad {p.Number}: {note!.Trim()}"); await _closures.ReleaseAsync(ClosureSource.Permit, p.Id, ct); return p;
    }
    public async Task<WorkPermit> CancelAsync(int id, int version, string? reason, CancellationToken ct = default)
    {
        var p = Get(id, version, WorkPermitStatus.Requested, WorkPermitStatus.Approved); Guard.Required(reason, "Razlog"); EnsureRestored(p);
        var before = Audit.Copy(p); p.ClosedUtc = _journal.Now; Event(p, WorkPermitStatus.Cancelled, reason); _audit.Updated(before, p); _journal.Write(LogCategory.Operator, $"Otkazana dozvola za rad {p.Number}. Razlog: {reason!.Trim()}"); await _closures.ReleaseAsync(ClosureSource.Permit, p.Id, ct); return p;
    }

    // ---------- Štampa ----------
    public static string StatusText(WorkPermitStatus s) => s switch { WorkPermitStatus.Requested => "Zatražena", WorkPermitStatus.Approved => "Odobrena", WorkPermitStatus.Active => "Rad u toku", WorkPermitStatus.Suspended => "Rad prekinut", WorkPermitStatus.Closed => "Zatvorena", WorkPermitStatus.Rejected => "Odbijena", _ => "Otkazana" };
    /// <summary>Dozvola za štampu, na jeziku dokumenata terminala. Ono što još nije potvrđeno ostaje prazno za upis rukom.</summary>
    public (string Title, string Html) Print(int id)
    {
        var p = _store.Get<WorkPermit>(id); var v = View(p); var language = _terminal.Current().DocumentLanguage; string L(string s) => MessageCatalog.Translate(s, language); static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string At(DateTime? utc) => utc is { } u ? _terminal.ToLocal(u).ToString("dd.MM.yyyy. HH:mm", CultureInfo.InvariantCulture) : ""; static string N(decimal? d) => d?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
        var title = $"{L("Dozvola za rad")} {p.Number}"; var b = new StringBuilder($"<h1>{E(title)}</h1><p>{E(_terminal.Current().Name)}</p><table class=\"kv\">");
        void Kv(string label, string? value) => b.Append($"<tr><th>{E(L(label))}</th><td>{E(value)}</td></tr>");
        void Grid(string heading, string[] head, IEnumerable<string?[]> rows) { b.Append($"<h2>{E(L(heading))}</h2><table class=\"grid\"><tr>{string.Concat(head.Select(h => $"<th>{E(L(h))}</th>"))}</tr>"); foreach (var r in rows) b.Append($"<tr>{string.Concat(r.Select(c => $"<td>{E(c)}</td>"))}</tr>"); b.Append("</table>"); }
        Kv("Vrsta dozvole", v.TypeName); Kv("Stanje", L(StatusText(p.Status))); Kv("Opis radova", p.Work); Kv("Mesto rada", p.Location); Kv("Zatvoreno za točenje", string.Join(", ", v.Places)); Kv("Izvođač", p.Contractor); Kv("Odgovorno lice", p.Responsible); Kv("Važi od", At(p.ValidFromUtc)); Kv("Važi do", At(p.ValidToUtc)); Kv("Radni nalog", v.OrderNumber);
        Kv("Zatražio", $"{p.RequestedBy} {At(p.RequestedUtc)}".Trim()); Kv("Odobrio", $"{p.ApprovedBy} {At(p.ApprovedUtc)}".Trim()); if (p.ConflictNote is not null) Kv("Usklađenost sa drugim radovima", p.ConflictNote); if (p.Note is not null) Kv("Napomena", p.Note); b.Append("</table>");
        Grid("Mere pre početka", new[] { "Mera", "Potvrdio", "Vreme" }, p.Measures.Select(m => new[] { m.Text, m.DoneBy, At(m.DoneUtc) }));
        if (p.Isolations.Count > 0) Grid("Isključenja", new[] { "Tačka isključenja", "Način", "Katanac", "Isključio", "Vratio" }, p.Isolations.Select(i => new[] { i.Point, i.Method, i.LockNumber, $"{i.IsolatedBy} {At(i.IsolatedUtc)}".Trim(), $"{i.RestoredBy} {At(i.RestoredUtc)}".Trim() }));
        if (p.Gas.Count > 0 || v.GasLimits.Count > 0) Grid("Merenje gasa", new[] { "Gas", "Najmanje", "Najviše", "Izmereno", "Instrument", "Vreme" }, p.Gas.Count > 0 ? p.Gas.Select(g => new[] { $"{g.Gas} ({g.Unit})", N(g.Min), N(g.Max), N(g.Value), g.Instrument, At(g.AtUtc) }) : v.GasLimits.Select(g => new[] { $"{g.Gas} ({g.Unit})", N(g.Min), N(g.Max), "", "", "" }));
        Grid("Tok dozvole", new[] { "Vreme", "Stanje", "Lice", "Napomena" }, p.Events.Select(e => new[] { At(e.AtUtc), L(StatusText(e.Status)), e.By, e.Note is null ? null : L(e.Note) }));
        b.Append($"<p>{E(L("Potpis odgovornog lica: ____________________    Potpis lica koje odobrava: ____________________"))}</p>"); return (title, b.ToString());
    }
}
