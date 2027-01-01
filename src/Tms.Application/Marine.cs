using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <param name="ExperienceFactor">Koliko je ovaj brod do sada pokazivao prema obali (brod / obala); prazno dok nema dovoljno pretovara.</param>
/// <param name="ShipAdjustedL15">Količina po brodu podeljena tim odnosom.</param>
public record CargoSummary(int Line, decimal ShoreL15, decimal ShoreKg, decimal? ShipL15, decimal? ShipAdjustedL15, decimal? BillL15, Deviation ShoreToBill, Deviation ShipToShore, decimal RemainingL15);
public record VesselCallView(VesselCall Call, string Vessel, string? Berth, List<BulkFinding> Findings, LaytimeResult? Laytime, List<CargoSummary> Cargo, List<BulkProgress> Movements, List<int> OverdueChecks, decimal? ExperienceFactor, int ExperienceCalls);
public enum VesselStep { Accept, Ready, Berth, HosesOn, HosesOff, Depart, Cancel }
public record VesselStepInput(VesselStep Step, DateTime? AtUtc, int? TemplateId, string? OverrideReason);
public record CargoFigures(decimal? ShipBeforeL15, decimal? ShipAfterL15, string? BillOfLading, decimal? BillL15, decimal? BillKg);
public record CheckAnswerInput(CheckAnswer Answer, string? Note);

/// <summary>Pristan: najava i prihvatanje broda, vez, kontrolna lista, pretovar, vreme stajanja i prekostojnica.</summary>
public class MarineService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly BulkService _bulk; private readonly OutboundService _outbound; private readonly TerminalService _terminal;
    private readonly DocumentService _documents; private readonly Microsoft.Extensions.Options.IOptions<TmsOptions> _options;
    public MarineService(ITmsStore store, Journal journal, Directory dir, Records records, BulkService bulk, OutboundService outbound, TerminalService terminal, DocumentService documents, Microsoft.Extensions.Options.IOptions<TmsOptions> options)
    { _store = store; _journal = journal; _dir = dir; _records = records; _bulk = bulk; _outbound = outbound; _terminal = terminal; _documents = documents; _options = options; }

    // ---------- Matični podaci ----------
    public Vessel Save(Vessel v)
    {
        Guard.Required(v.Name, "Naziv"); v.Name = v.Name.Trim(); v.RegistrationNumber = string.IsNullOrWhiteSpace(v.RegistrationNumber) ? null : v.RegistrationNumber.Trim().ToUpperInvariant().Replace("IMO", "").Trim();
        if (v.LengthM <= 0 || v.DraftM <= 0 || v.DeadweightT <= 0) throw new TmsException("Dužina, gaz i nosivost broda moraju biti veći od nule.");
        if (v is { Kind: VesselKind.Seagoing, RegistrationNumber: { } imo } && !ImoNumber.Valid(imo)) throw new TmsException("IMO broj nije ispravan: ima 7 cifara, a poslednja je kontrolna.");
        if (v.RegistrationNumber is { } r && _store.Set<Vessel>().Any(x => x.Id != v.Id && x.RegistrationNumber == r)) throw TmsException.Conflict("Brod sa tim brojem već postoji.");
        return _records.Save(v);
    }
    public Berth Save(Berth b)
    {
        Guard.Required(b.Name, "Naziv");
        if (b.MaxLengthM <= 0 || b.MaxDraftM <= 0 || b.MaxDeadweightT <= 0) throw new TmsException("Najveća dužina, gaz i nosivost moraju biti veći od nule.");
        foreach (var m in b.MaterialIds) _store.Get<Material>(m);
        return _records.Save(b);
    }
    public ChecklistTemplate Save(ChecklistTemplate t)
    {
        Guard.Required(t.Name, "Naziv"); t.Questions.RemoveAll(q => string.IsNullOrWhiteSpace(q.Text));
        if (t.Questions.Count == 0) throw new TmsException("Lista mora imati bar jedno pitanje.");
        if (t.Questions.Any(q => q.RepeatHours < 0)) throw new TmsException("Razmak ponavljanja ne može biti negativan.");
        return _records.Save(t);
    }
    public void DeleteVessel(int id) { if (_store.Set<VesselCall>().Any(c => c.VesselId == id)) throw TmsException.Conflict("Brod ima pristajanja; umesto brisanja ga blokirajte."); _records.Delete<Vessel>(id); }
    public void DeleteBerth(int id) { if (_store.Set<VesselCall>().Any(c => c.BerthId == id)) throw TmsException.Conflict("Vez je korišćen; umesto brisanja ga isključite."); _records.Delete<Berth>(id); }
    public void DeleteTemplate(int id) => _records.Delete<ChecklistTemplate>(id);

    // ---------- Najava ----------
    public VesselCall Save(VesselCall c)
    {
        var vessel = _store.Get<Vessel>(c.VesselId); if (c.BerthId is not null) _store.Get<Berth>(c.BerthId.Value);
        var errors = new List<string>();
        if (c.EtaUtc == default) errors.Add("Očekivani dolazak je obavezan.");
        if (c.PlannedHours <= 0) errors.Add("Planirano trajanje mora biti veće od nule.");
        if (c.Cargo.Count == 0) errors.Add("Unesite bar jednu stavku tereta.");
        if (c.AllowedHours < 0 || c.NoticeHours < 0 || c.DemurragePerDay < 0 || c.DespatchPerDay < 0) errors.Add("Ugovoreno vreme i iznosi ne mogu biti negativni.");
        foreach (var x in c.Cargo)
        {
            if (_store.Find<Material>(x.MaterialId) is null) errors.Add("Roba je obavezna na svakoj stavci tereta.");
            if (_store.Find<Company>(x.OwnerId) is null) errors.Add("Vlasnik je obavezan na svakoj stavci tereta.");
            if (x.NominatedL15 <= 0) errors.Add("Najavljena količina mora biti veća od nule.");
        }
        if (errors.Count > 0) throw new TmsException("Najava broda nije ispravna.", 400, errors.Distinct());
        if (c.Id == 0)
        {
            var n = 1; foreach (var x in c.Cargo) { x.Line = n++; x.Closed = false; }
            c.Number = $"B-{_store.Set<VesselCall>().Count() + 1:000000}"; c.Status = VesselCallStatus.Announced; c.Checklist = new(); c.Stoppages = new(); c.ReadyUtc = c.BerthedUtc = c.HosesOnUtc = c.HosesOffUtc = c.DepartedUtc = null;
            return _records.Save(c);
        }
        var old = Open(c.Id); var moved = _bulk.Of(BulkSource.Vessel, c.Id).Where(m => m.Status is BulkStatus.InProgress or BulkStatus.Completed).ToList();
        if (old.BerthedUtc is not null && (old.BerthId != c.BerthId || old.VesselId != c.VesselId)) throw TmsException.Conflict("Brod je vezan; brod i vez se više ne mogu menjati.");
        var next = old.Cargo.Select(x => x.Line).Append(0).Max() + 1;
        foreach (var x in c.Cargo)
        {
            if (old.Cargo.FirstOrDefault(o => o.Line == x.Line) is not { } o) { x.Line = next++; x.Closed = false; continue; }
            x.Closed = o.Closed;
            if (moved.Any(m => m.Line == x.Line) && (o.MaterialId != x.MaterialId || o.OwnerId != x.OwnerId || o.Direction != x.Direction)) throw TmsException.Conflict($"Stavka {x.Line} je u pretovaru; menja se samo količina.");
        }
        if (moved.Any(m => c.Cargo.All(x => x.Line != m.Line))) throw TmsException.Conflict("Stavka po kojoj je roba pretovarena ne može se obrisati.");
        c.Number = old.Number; c.Status = old.Status; c.Checklist = old.Checklist; c.Stoppages = old.Stoppages; c.ReadyUtc = old.ReadyUtc; c.BerthedUtc = old.BerthedUtc; c.HosesOnUtc = old.HosesOnUtc; c.HosesOffUtc = old.HosesOffUtc; c.DepartedUtc = old.DepartedUtc;
        return _records.Save(c);
    }
    private VesselCall Open(int id)
    {
        var c = _store.Get<VesselCall>(id);
        return c.Status is VesselCallStatus.Departed or VesselCallStatus.Cancelled ? throw TmsException.Conflict("Pristajanje je zaključeno.") : c;
    }

    /// <summary>Da li brod staje na vez, da li mu važi pregled i da li je vez tada slobodan.</summary>
    public List<BulkFinding> Findings(VesselCall c)
    {
        var list = new List<BulkFinding>(); void Add(bool blocking, string text) => list.Add(new BulkFinding(blocking, text));
        if (c.Status is VesselCallStatus.Departed or VesselCallStatus.Cancelled) return list;
        var v = _store.Get<Vessel>(c.VesselId); var arrival = DateOnly.FromDateTime(_terminal.ToLocal(c.BerthedUtc ?? c.EtaUtc));
        if (v.Blocked) Add(true, $"Brod {v.Name} je blokiran: {v.BlockReason ?? "-"}");
        if (v.InspectionValidUntil is null) Add(false, $"Brodu {v.Name} nije upisano do kada važi pregled."); else if (v.InspectionValidUntil < arrival) Add(true, $"Brodu {v.Name} pregled važi do {v.InspectionValidUntil:yyyy-MM-dd}.");
        if (_store.Find<Berth>(c.BerthId) is not { } b) { Add(true, "Vez nije izabran."); return list; }
        if (!b.Active) Add(true, $"Vez {b.Name} nije u radu.");
        if (v.LengthM > b.MaxLengthM) Add(true, $"Brod je dugačak {v.LengthM:0.#} m, a vez {b.Name} prima do {b.MaxLengthM:0.#} m.");
        if (v.DraftM > b.MaxDraftM) Add(true, $"Gaz broda je {v.DraftM:0.#} m, a na vezu {b.Name} je dozvoljen do {b.MaxDraftM:0.#} m.");
        if (v.DeadweightT > b.MaxDeadweightT) Add(true, $"Nosivost broda je {v.DeadweightT:0} t, a vez {b.Name} prima do {b.MaxDeadweightT:0} t.");
        foreach (var m in c.Cargo.Select(x => x.MaterialId).Distinct().Where(m => b.MaterialIds.Count > 0 && !b.MaterialIds.Contains(m))) Add(true, $"Vez {b.Name} nije predviđen za {_dir.Name<Material>(m)}.");
        (DateTime From, DateTime To) Window(VesselCall x) { var from = x.BerthedUtc ?? x.EtaUtc; var end = from.AddHours((double)x.PlannedHours); return (from, x.BerthedUtc is not null && end < _journal.Now ? _journal.Now : end); }
        var mine = Window(c);
        foreach (var o in _store.Set<VesselCall>().Where(x => x.Id != c.Id && x.BerthId == b.Id && x.Status != VesselCallStatus.Departed && x.Status != VesselCallStatus.Cancelled).ToList())
            if (o.BerthedUtc is not null && c.BerthedUtc is null && mine.From <= _journal.Now) Add(true, $"Na vezu {b.Name} je brod {_dir.Name<Vessel>(o.VesselId)} ({o.Number}).");
            else if (Window(o) is var w && w.From < mine.To && mine.From < w.To) Add(false, $"Na vezu {b.Name} se u isto vreme očekuje brod {_dir.Name<Vessel>(o.VesselId)} ({o.Number}).");
        return list;
    }

    public VesselCall Step(int id, VesselStepInput input)
    {
        var c = Open(id); var before = Audit.Copy(c); var at = input.AtUtc ?? _journal.Now;
        if (at > _journal.Now.AddMinutes(5)) throw new TmsException("Vreme događaja ne može biti u budućnosti.");
        void After(DateTime? earlier, string what) { if (earlier is { } e && at < e) throw new TmsException($"Vreme je pre događaja '{what}'."); }
        void Status(params VesselCallStatus[] allowed) { if (!allowed.Contains(c.Status)) throw TmsException.Conflict("U ovom stanju pristajanja taj korak nije moguć."); }
        switch (input.Step)
        {
            case VesselStep.Accept: Status(VesselCallStatus.Announced); Override(c, Findings(c), input.OverrideReason); c.Status = VesselCallStatus.Accepted; break;
            case VesselStep.Ready: Status(VesselCallStatus.Accepted, VesselCallStatus.Berthed); c.ReadyUtc = at; break;
            case VesselStep.Berth:
                Status(VesselCallStatus.Accepted);
                if (_store.Set<VesselCall>().Any(x => x.Id != c.Id && x.BerthId == c.BerthId && (x.Status == VesselCallStatus.Berthed || x.Status == VesselCallStatus.Completed))) throw TmsException.Conflict("Na vezu je drugi brod.");
                Override(c, Findings(c), input.OverrideReason);
                var template = _store.Find<ChecklistTemplate>(input.TemplateId) ?? _store.Set<ChecklistTemplate>().Where(t => t.Purpose == ChecklistPurpose.Vessel && t.Active).OrderBy(t => t.Id).FirstOrDefault();
                c.Checklist = template?.Questions.Select((q, i) => new ChecklistItem { No = i + 1, Text = q.Text, RepeatHours = q.RepeatHours }).ToList() ?? new();
                c.BerthedUtc = at; c.Status = VesselCallStatus.Berthed; break;
            case VesselStep.HosesOn: Status(VesselCallStatus.Berthed); After(c.BerthedUtc, "vezivanje"); c.HosesOnUtc = at; break;
            case VesselStep.HosesOff:
                Status(VesselCallStatus.Berthed); if (c.HosesOnUtc is null) throw TmsException.Conflict("Creva nisu priključena."); After(c.HosesOnUtc, "priključenje creva");
                if (_bulk.Of(BulkSource.Vessel, id).Any(m => m.Status == BulkStatus.InProgress)) throw TmsException.Conflict("Prvo završite pretovar koji je u toku.");
                foreach (var s in c.Stoppages.Where(s => s.ToUtc is null)) s.ToUtc = at;
                c.HosesOffUtc = at; c.Status = VesselCallStatus.Completed; break;
            case VesselStep.Depart:
                Status(VesselCallStatus.Completed); After(c.HosesOffUtc, "skidanje creva"); c.DepartedUtc = at; c.Status = VesselCallStatus.Departed; break;
            case VesselStep.Cancel:
                if (_bulk.Of(BulkSource.Vessel, id).Any(m => m.Status is BulkStatus.InProgress or BulkStatus.Completed)) throw TmsException.Conflict("Roba je već pretovarena; pristajanje se ne može otkazati.");
                Guard.Required(input.OverrideReason, "Razlog"); c.Status = VesselCallStatus.Cancelled; c.Note = input.OverrideReason; break;
        }
        _records.Changed(before, c, $"Pristajanje {c.Number}: {StepName(input.Step)}, {at:yyyy-MM-dd HH:mm} UTC.");
        if (input.Step == VesselStep.Depart) Finished(c);
        return c;
    }
    private static string StepName(VesselStep s) => s switch { VesselStep.Accept => "prihvaćeno", VesselStep.Ready => "brod je spreman", VesselStep.Berth => "brod je vezan", VesselStep.HosesOn => "creva su priključena", VesselStep.HosesOff => "creva su skinuta", VesselStep.Depart => "brod je isplovio", _ => "otkazano" };
    private void Override(VesselCall c, List<BulkFinding> findings, string? reason)
    {
        var blocking = findings.Where(f => f.Blocking).Select(f => f.Text).ToList(); if (blocking.Count == 0) return;
        if (string.IsNullOrWhiteSpace(reason)) throw new TmsException("Pristajanje ne ispunjava uslove. Operater može premostiti blokadu uz navođenje razloga.", 409, blocking.Append("OVERRIDE_REQUIRED"));
        _journal.Write(LogCategory.Override, $"Premošćena blokada za pristajanje {c.Number}. Razlog: {reason}");
    }

    // ---------- Kontrolna lista i zastoji ----------
    public VesselCall Answer(int id, int no, CheckAnswerInput a)
    {
        var c = Open(id); var item = c.Checklist.FirstOrDefault(x => x.No == no) ?? throw TmsException.NotFound("Pitanje"); var before = Audit.Copy(c);
        if (a.Answer == CheckAnswer.No && string.IsNullOrWhiteSpace(a.Note)) throw new TmsException("Uz odgovor 'ne' napišite šta nije u redu.");
        item.Answer = a.Answer; item.Note = a.Note?.Trim(); item.By = _journal.Operator; item.AtUtc = _journal.Now;
        _records.Changed(before, c, null); return c;
    }
    public List<int> Overdue(VesselCall c) => c.HosesOnUtc is null || c.HosesOffUtc is not null ? new() : c.Checklist.Where(x => x.RepeatHours > 0 && x.AtUtc is { } at && at.AddHours(x.RepeatHours) < _journal.Now).Select(x => x.No).ToList();
    public VesselCall AddStoppage(int id, Stoppage s)
    {
        var c = Open(id); var before = Audit.Copy(c); Guard.Required(s.Reason, "Razlog");
        if (s.FromUtc == default) s.FromUtc = _journal.Now;
        if (s.ToUtc < s.FromUtc) throw new TmsException("Kraj zastoja je pre početka.");
        if (s.CountsPercent is < 0 or > 100) throw new TmsException("Deo koji ulazi u vreme stajanja je od 0 do 100 %.");
        c.Stoppages.Add(s); _records.Changed(before, c, $"Pristajanje {c.Number}: zastoj, {s.Reason}."); return c;
    }
    public VesselCall EndStoppage(int id, int index, DateTime? at)
    {
        var c = Open(id); if (index < 0 || index >= c.Stoppages.Count) throw TmsException.NotFound("Zastoj"); var before = Audit.Copy(c); var s = c.Stoppages[index]; var end = at ?? _journal.Now;
        if (end < s.FromUtc) throw new TmsException("Kraj zastoja je pre početka."); s.ToUtc = end; _records.Changed(before, c, $"Pristajanje {c.Number}: kraj zastoja, {s.Reason}."); return c;
    }
    public VesselCall RemoveStoppage(int id, int index)
    {
        var c = Open(id); if (index < 0 || index >= c.Stoppages.Count) throw TmsException.NotFound("Zastoj"); var before = Audit.Copy(c); var s = c.Stoppages[index];
        c.Stoppages.RemoveAt(index); _records.Changed(before, c, $"Pristajanje {c.Number}: obrisan zastoj, {s.Reason}."); return c;
    }

    // ---------- Pretovar ----------
    private decimal Booked(int callId, int line) => _bulk.Of(BulkSource.Vessel, callId).Where(m => m.Line == line && m.Status == BulkStatus.Completed).Sum(m => m.BookedL15 ?? 0);
    private BulkJob Job(VesselCall c, VesselCargo x) => new(BulkSource.Vessel, c.Id, x.Line, c.Number, x.Direction, x.MaterialId, x.OwnerId, Math.Max(0, x.NominatedL15 - Booked(c.Id, x.Line)));
    private static VesselCargo Line(VesselCall c, int line) => c.Cargo.FirstOrDefault(x => x.Line == line) ?? throw TmsException.NotFound("Stavka tereta");
    public Task<BulkMovement> StartCargoAsync(int id, int line, BulkStart input, CancellationToken ct = default)
    {
        var c = Open(id); var x = Line(c, line);
        if (c.Status != VesselCallStatus.Berthed || c.HosesOnUtc is null) throw TmsException.Conflict("Pretovar počinje kada je brod vezan i kada su creva priključena.");
        if (x.Closed) throw TmsException.Conflict("Stavka tereta je zaključena.");
        if (input.Interface) throw new TmsException("Mešavina serija postoji samo kod cevovoda.");
        var overdue = Overdue(c);
        var open = c.Checklist.Where(i => i.Answer is CheckAnswer.Open or CheckAnswer.No || overdue.Contains(i.No)).Select(i => new BulkFinding(true, $"Kontrolna lista, {i.No}: {i.Text}")).ToList();
        Override(c, open, input.OverrideReason);
        return _bulk.StartAsync(Job(c, x), input, ct);
    }
    public VesselCall Figures(int id, int line, CargoFigures f)
    {
        var c = Open(id); var x = Line(c, line); var before = Audit.Copy(c);
        if (f.ShipBeforeL15 < 0 || f.ShipAfterL15 < 0 || f.BillL15 < 0 || f.BillKg < 0) throw new TmsException("Količina ne može biti negativna.");
        if (f is { ShipBeforeL15: { } b, ShipAfterL15: { } a } && (x.Direction == TransactionDirection.Receipt ? a > b : a < b)) throw new TmsException(x.Direction == TransactionDirection.Receipt ? "Posle istovara na brodu ne može biti više robe nego pre." : "Posle utovara na brodu ne može biti manje robe nego pre.");
        x.ShipBeforeL15 = f.ShipBeforeL15; x.ShipAfterL15 = f.ShipAfterL15; x.BillOfLading = f.BillOfLading?.Trim(); x.BillL15 = f.BillL15; x.BillKg = f.BillKg;
        _records.Changed(before, c, $"Pristajanje {c.Number}: upisane količine za stavku {line}."); return c;
    }
    public VesselCall CloseLine(int id, int line)
    {
        var c = Open(id); var x = Line(c, line); var before = Audit.Copy(c);
        if (_bulk.Of(BulkSource.Vessel, id).Any(m => m.Line == line && m.Status == BulkStatus.InProgress)) throw TmsException.Conflict("Prvo završite pretovar koji je u toku.");
        x.Closed = true; _records.Changed(before, c, $"Pristajanje {c.Number}: zaključena stavka {line}."); return c;
    }

    /// <summary>Odnos mera broda i obale iz ranijih pristajanja. Bez bar pet pretovara nije pouzdan, pa se ne primenjuje.</summary>
    public (decimal? Factor, int Calls) Experience(int vesselId, int exceptCallId)
    {
        var calls = _store.Set<VesselCall>().Where(c => c.VesselId == vesselId && c.Id != exceptCallId && c.Status == VesselCallStatus.Departed).OrderByDescending(c => c.Id).Take(20).ToList();
        var ratios = calls.Select(c => (Ship: c.Cargo.Where(x => x is { ShipBeforeL15: not null, ShipAfterL15: not null } && Booked(c.Id, x.Line) > 0).Sum(x => Math.Abs(x.ShipBeforeL15!.Value - x.ShipAfterL15!.Value)),
            Shore: c.Cargo.Where(x => x is { ShipBeforeL15: not null, ShipAfterL15: not null }).Sum(x => Booked(c.Id, x.Line)))).Where(x => x.Ship > 0 && x.Shore > 0 && Math.Abs(x.Ship / x.Shore - 1) < 0.02m).ToList();
        return (ratios.Count < 5 ? null : Math.Round(ratios.Sum(r => r.Ship) / ratios.Sum(r => r.Shore), 5), ratios.Count);
    }

    public async Task<VesselCallView> ViewAsync(int id, CancellationToken ct = default)
    {
        var c = _store.Get<VesselCall>(id); var findings = Findings(c); var movements = new List<BulkProgress>(); var (factor, calls) = Experience(c.VesselId, id);
        foreach (var m in _bulk.Of(BulkSource.Vessel, id)) movements.Add(await _bulk.ProgressAsync(m, c.Cargo.FirstOrDefault(x => x.Line == m.Line) is { } x ? Job(c, x).RemainingL15 : 0, ct));
        return new VesselCallView(c, _dir.Name<Vessel>(c.VesselId), c.BerthId is null ? null : _dir.Name<Berth>(c.BerthId), findings, Laytime.Compute(c, _journal.Now), Cargo(c, factor), movements, Overdue(c), factor, calls);
    }
    private List<CargoSummary> Cargo(VesselCall c, decimal? factor)
    {
        var done = _bulk.Of(BulkSource.Vessel, c.Id).Where(m => m.Status == BulkStatus.Completed).ToList(); var allowed = _options.Value.BulkDeviationPercent;
        return c.Cargo.Select(x =>
        {
            decimal shore = done.Where(m => m.Line == x.Line).Sum(m => m.BookedL15 ?? 0), kg = done.Where(m => m.Line == x.Line).Sum(m => m.BookedKg ?? 0);
            decimal? ship = x is { ShipBeforeL15: { } b, ShipAfterL15: { } a } ? Math.Abs(b - a) : null, adjusted = ship is null || factor is null ? null : Math.Round(ship.Value / factor.Value, 0);
            return new CargoSummary(x.Line, shore, kg, ship, adjusted, x.BillL15, DeviationCheck.Compare(x.BillL15 ?? 0, x.BillKg, x.BillL15 is null || shore == 0 ? null : shore, shore == 0 ? null : kg, allowed),
                DeviationCheck.Compare(shore, null, shore == 0 ? null : adjusted ?? ship, null, allowed), Math.Max(0, x.NominatedL15 - shore));
        }).ToList();
    }

    /// <summary>Brod je isplovio: zapisnik o vremenu i količinama, i obaveštenje vlasnicima tereta, svakom samo o njegovom.</summary>
    private void Finished(VesselCall c)
    {
        var cargo = Cargo(c, Experience(c.VesselId, c.Id).Factor);
        var doc = _documents.VesselReport(c, Laytime.Compute(c, _journal.Now), cargo); _documents.Print(new[] { doc });
        _outbound.Notify(NotificationKind.BulkCompleted, company =>
        {
            var lines = c.Cargo.Where(x => company is null || x.OwnerId == company).ToList(); if (lines.Count == 0) return null;
            return new NoticeContent($"Završeno je pristajanje {c.Number}, brod {_dir.Name<Vessel>(c.VesselId)}", lines.Select(x => $"{_dir.Name<Material>(x.MaterialId)}: {cargo.First(s => s.Line == x.Line).ShoreL15:0} L15").ToList(),
                new { call = c.Number, vessel = _dir.Name<Vessel>(c.VesselId), c.DepartedUtc, cargo = lines.Select(x => new { direction = x.Direction.ToString(), material = _store.Find<Material>(x.MaterialId)?.Code, quantityL15 = cargo.First(s => s.Line == x.Line).ShoreL15, x.BillOfLading }) },
                company is null ? new[] { doc.Id } : null);
        });
    }
}
