using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record BlendLineInput(int SourceTankId, int OwnerId, decimal PlannedL15);
public record BlendInput(int TankId, List<BlendLineInput> Components, int MixingMinutes = 0, string? Note = null, int Version = 0);
public record BlendStep(int Version = 0, string? Reason = null, int? Line = null, decimal? Quantity = null);
/// <summary>Odakle je koja količina u mešavini: izvorni sublot, vlasnik, i sublot koji je nastao.</summary>
public record BlendTrace(string SourceTank, string SourceSublot, string Owner, string Material, decimal QuantityL15, string Sublot, string Transfer);
/// <param name="SourceL15">Biogorivo u sastojcima.</param>
/// <param name="BookedL15">Biogorivo koje će bilans računati po matičnim podacima odredišne robe.</param>
public record BlendBio(BioKind Kind, decimal SourceL15, decimal BookedL15);
public record BlendView(BlendOrder Order, string Tank, string Material, decimal HeelL15, decimal RoomL, List<BlendFinding> Findings, List<PropertyEstimate> Estimates, List<BlendTrace> Trace, List<BlendBio> Bio, List<string> Notes, DateTime? MixedFromUtc);

/// <summary>Mešanje u rezervoaru, od nacrta do puštanja. Pumpe i mešalicu vodi automatika; ovde se vodi evidencija i odobrenje.</summary>
public class BlendOrderService
{
    private readonly BlendKit _kit; private readonly GoodsBooking _booking; private readonly BlendQualityService _quality; private readonly StockService _stock; private readonly TankHistoryService _history; private readonly OwnershipService _ownership; private readonly ITankGauging _gauging;
    public BlendOrderService(BlendKit kit, GoodsBooking booking, BlendQualityService quality, StockService stock, TankHistoryService history, OwnershipService ownership, ITankGauging gauging)
    { _gauging = gauging; _kit = kit; _booking = booking; _quality = quality; _stock = stock; _history = history; _ownership = ownership; }

    private const string What = "Nalog za mešanje";
    private static readonly BlendStatus[] Editable = { BlendStatus.Draft };
    public List<BlendOrder> List() => _kit.Store.Set<BlendOrder>().OrderByDescending(b => b.Id).Take(200).ToList();
    private BlendOrder Get(int id, int version, params BlendStatus[] allowed)
    {
        var b = _kit.Need<BlendOrder>(id, What, version);
        if (allowed.Length > 0 && !allowed.Contains(b.Status)) throw TmsException.Conflict($"Nalog {b.Number} je u stanju '{StatusText(b.Status)}', pa ova radnja nije moguća.");
        return b;
    }
    public static string StatusText(BlendStatus s) => s switch
    {
        BlendStatus.Draft => "Nacrt", BlendStatus.Approved => "Odobren", BlendStatus.InProgress => "Prepumpava se", BlendStatus.Mixing => "Meša se", BlendStatus.AwaitingSample => "Čeka uzorak", BlendStatus.Released => "Pušten", _ => "Otkazan"
    };

    private BlendOrder Draft(BlendInput input)
    {
        var tank = _kit.Store.Find<Tank>(input.TankId) ?? throw new TmsException("Polje 'Odredišni rezervoar' je obavezno.");
        if (input.Components is null || input.Components.Count == 0) throw new TmsException("Nalog mora imati bar jedan sastojak.");
        if (input.MixingMinutes < 0) throw new TmsException("Broj minuta ne može biti negativan.");
        var lines = input.Components.Select((c, i) =>
        {
            var source = _kit.Store.Find<Tank>(c.SourceTankId) ?? throw new TmsException("Polje 'Izvorni rezervoar' je obavezno.");
            _kit.Store.Get<Company>(c.OwnerId); Guard.Positive(c.PlannedL15, "Količina");
            return new BlendComponent { Line = i + 1, SourceTankId = source.Id, MaterialId = source.MaterialId, OwnerId = c.OwnerId, PlannedL15 = c.PlannedL15 };
        }).ToList();
        if (lines.GroupBy(l => (l.SourceTankId, l.OwnerId)).Any(g => g.Count() > 1)) throw new TmsException("Isti rezervoar i vlasnik su navedeni više puta.");
        return new BlendOrder { TankId = tank.Id, MaterialId = tank.MaterialId, Components = lines, MixingMinutes = input.MixingMinutes, Note = input.Note?.Trim() };
    }

    public BlendOrder Save(int id, BlendInput input)
    {
        var next = Draft(input);
        if (id == 0)
        {
            next.Number = _kit.Next<BlendOrder>("M"); next.CreatedUtc = _kit.Journal.Now; next.CreatedBy = _kit.Journal.Operator; _kit.Store.Add(next); _kit.Audit.Created(next);
            _kit.Journal.Write(LogCategory.Operator, $"Napravljen nalog za mešanje {next.Number} u rezervoaru {_kit.Dir.Name<Tank>(next.TankId)}.");
            return next;
        }
        var b = Get(id, input.Version, Editable); var before = Audit.Copy(b);
        b.TankId = next.TankId; b.MaterialId = next.MaterialId; b.Components = next.Components; b.MixingMinutes = next.MixingMinutes; b.Note = next.Note;
        _kit.Audit.Updated(before, b);
        return b;
    }

    // ---------- Provere i račun ----------
    /// <summary>Koliko još staje, po knjigama i po meraču, uzimajući nepovoljnije od ta dva.</summary>
    private async Task<decimal> RoomAsync(Tank tank, CancellationToken ct)
    {
        var level = _kit.Booked(tank.Id);
        try { level = Math.Max(level, (await _gauging.ReadAsync(tank, ct)).VolumeL); } catch (TmsException ex) when (ex.StatusCode == 503) { /* merač ne radi: ostaje knjiženo stanje */ }
        return Math.Max(0, _kit.Capacity(tank) - level);
    }
    private static decimal Done(BlendOrder b) => b.Components.Sum(c => c.ActualL15 ?? 0);
    private decimal Heel(BlendOrder b) => Math.Max(0, _kit.Booked(b.TankId) - Done(b));

    private List<PropertyEstimate> Estimate(BlendOrder b, decimal heel)
    {
        var tank = _kit.Store.Get<Tank>(b.TankId); var sources = new List<EstimateSource>();
        if (heel > 0) sources.Add(new(tank.Name, heel, _quality.Values(tank)));
        foreach (var c in b.Components) { var s = _kit.Store.Get<Tank>(c.SourceTankId); sources.Add(new(s.Name, c.ActualL15 ?? c.PlannedL15, _quality.Values(s))); }
        return _quality.Estimate(b.MaterialId, sources);
    }

    public async Task<List<BlendFinding>> CheckAsync(BlendOrder b, List<PropertyEstimate>? estimates = null, CancellationToken ct = default)
    {
        var f = new List<BlendFinding>(); void Add(FindingLevel level, string text, string? advice = null) => f.Add(new(level, text, advice));
        var tank = _kit.Store.Get<Tank>(b.TankId); var heel = Heel(b); var open = b.Components.Where(c => c.ActualL15 is null).ToList();
        if (!tank.InService) Add(FindingLevel.Stop, $"Rezervoar {tank.Name} nije u radu.");
        try { TankGuard.EnsureAllowed(_kit.Store, tank); } catch (TmsException ex) { Add(FindingLevel.Stop, ex.Message); }
        if (tank.MaterialId != b.MaterialId) Add(FindingLevel.Stop, $"Rezervoar {tank.Name} je promenio robu otkako je nalog napravljen.", "Napravite nov nalog.");
        foreach (var other in _kit.Store.Set<BlendOrder>().Where(x => x.Id != b.Id && x.TankId == b.TankId && (x.Status == BlendStatus.Approved || x.Status == BlendStatus.InProgress || x.Status == BlendStatus.Mixing)).ToList())
            Add(other.Status == BlendStatus.Approved ? FindingLevel.Warning : FindingLevel.Stop, $"Za isti rezervoar postoji nalog {other.Number} ({StatusText(other.Status)}).");
        var room = await RoomAsync(tank, ct); var coming = open.Sum(c => c.PlannedL15);
        if (coming > room) Add(FindingLevel.Stop, $"U rezervoar {tank.Name} staje još {BlendKit.N(room)} L, a nalog dodaje {BlendKit.N(coming)} L.", "Smanjite količine ili izaberite drugi rezervoar.");
        var formula = _quality.Formulas().FirstOrDefault(x => x.MaterialId == b.MaterialId); var total = b.Components.Sum(c => c.ActualL15 ?? c.PlannedL15);
        foreach (var g in b.Components.GroupBy(c => c.MaterialId))
        {
            var part = formula?.Parts.FirstOrDefault(p => p.MaterialId == g.Key); var name = _kit.Dir.Name<Material>(g.Key); var share = total <= 0 ? 0 : g.Sum(c => c.ActualL15 ?? c.PlannedL15) / total * 100m;
            if (part is null)
            {
                if (g.Key == b.MaterialId) continue;
                if (formula is null) Add(FindingLevel.Reason, $"Nije upisano šta sme da se meša u robu {_kit.Dir.Name<Material>(b.MaterialId)}.", "Upišite dozvoljene sastojke u pravilima ili navedite razlog.");
                else Add(FindingLevel.Stop, $"Roba {name} nije među dozvoljenim sastojcima.");
            }
            else if (part.MinPercent > Math.Round(share, 3) || part.MaxPercent < Math.Round(share, 3)) Add(FindingLevel.Stop, $"Udeo robe {name} je {share:0.##} %, a dozvoljeno je od {part.MinPercent ?? 0:0.##} do {part.MaxPercent ?? 100:0.##} %.");
        }
        foreach (var c in open)
        {
            var source = _kit.Store.Get<Tank>(c.SourceTankId); var values = _quality.Values(source);
            if (source.Id == tank.Id) { Add(FindingLevel.Stop, "Roba koja je već u odredišnom rezervoaru ne navodi se kao sastojak; računa se sama."); continue; }
            if (!source.InService) Add(FindingLevel.Stop, $"Rezervoar {source.Name} nije u radu.");
            if (source.MaterialId != c.MaterialId) Add(FindingLevel.Stop, $"Rezervoar {source.Name} je promenio robu otkako je nalog napravljen.", "Napravite nov nalog.");
            if (_stock.Refuses(tank, c.OwnerId) is { } refusal) Add(FindingLevel.Stop, refusal);
            var available = _kit.Available(source.Id, c.OwnerId);
            if (c.PlannedL15 > available) Add(FindingLevel.Stop, $"Vlasnik {_kit.Dir.Name<Company>(c.OwnerId)} u rezervoaru {source.Name} ima {BlendKit.N(available)} L, a nalog traži {BlendKit.N(c.PlannedL15)} L.");
            else if (_ownership.Overview(c.OwnerId).FirstOrDefault(o => o.MaterialId == c.MaterialId) is { } stock && c.PlannedL15 > stock.Available) Add(FindingLevel.Warning, $"Deo robe {stock.Material} vlasnika {stock.Owner} je obećan nalozima koji čekaju utovar; slobodno je {BlendKit.N(Math.Max(0, stock.Available))} L.");
            if (BlendGate.Blocks(_kit.Store, source) is { } blocked) Add(FindingLevel.Stop, blocked);
            if (values.Verdict == QualityVerdict.Rejected) Add(FindingLevel.Reason, $"Roba u rezervoaru {source.Name} je odbijena po uzorku {values.TestNumber}.", "Navedite zašto sme u mešavinu.");
            else if (values.TestNumber is null) Add(FindingLevel.Warning, $"Rezervoar {source.Name} nema nijedno ispitivanje, pa se mešavina ne može izračunati.");
            else if (values.Stale) Add(FindingLevel.Warning, $"Uzorak {values.TestNumber} iz rezervoara {source.Name} je uzet pre poslednjeg prijema; račun može da odstupa.");
        }
        foreach (var e in (estimates ?? Estimate(b, heel)).Where(e => e.State is EstimateState.Above or EstimateState.Below))
            Add(FindingLevel.Reason, $"Račun za {e.Property}: {e.Value:0.####} je van granica.", "Promenite odnos ili navedite razlog. Konačnu reč ima laboratorija.");
        var bio = Bio(b); if (bio.Any(x => Math.Abs(x.SourceL15 - x.BookedL15) > Math.Max(1, total * 0.001m))) Add(FindingLevel.Warning, $"Biogoriva u sastojcima ima {BlendKit.N(bio.Sum(x => x.SourceL15))} L, a po matičnim podacima mešavine računaće se {BlendKit.N(bio.Sum(x => x.BookedL15))} L.", "Proverite udeo biogoriva upisan uz robu, zbog bilansa mase.");
        return f.Distinct().ToList();
    }

    /// <summary>Biogorivo u sastojcima prema onome što će bilans mase računati za odredišnu robu.</summary>
    private List<BlendBio> Bio(BlendOrder b)
    {
        var target = _kit.Store.Get<Material>(b.MaterialId); var total = b.Components.Sum(c => c.ActualL15 ?? c.PlannedL15); var result = new Dictionary<BioKind, (decimal Source, decimal Booked)>();
        foreach (var c in b.Components) if (_kit.Store.Get<Material>(c.MaterialId) is { BioKind: not BioKind.None, BioPercent: > 0 } m) { var old = result.GetValueOrDefault(m.BioKind); result[m.BioKind] = (old.Source + (c.ActualL15 ?? c.PlannedL15) * m.BioPercent / 100m, old.Booked); }
        if (target is { BioKind: not BioKind.None, BioPercent: > 0 }) { var old = result.GetValueOrDefault(target.BioKind); result[target.BioKind] = (old.Source, total * target.BioPercent / 100m); }
        return result.Select(x => new BlendBio(x.Key, Math.Round(x.Value.Source, 1), Math.Round(x.Value.Booked, 1))).ToList();
    }

    public async Task<BlendView> ViewAsync(BlendOrder b, CancellationToken ct = default)
    {
        var tank = _kit.Store.Get<Tank>(b.TankId); var live = b.Status is BlendStatus.Draft or BlendStatus.Approved or BlendStatus.InProgress; var heel = live ? Heel(b) : 0;
        List<PropertyEstimate> estimates;
        if (live) estimates = Estimate(b, heel);
        else
        {
            // Posle mešanja se pokazuje račun koji je odobren, uz rezultat laboratorije, da se vidi koliko je bio tačan.
            var limits = _quality.Limits(b.MaterialId); var lab = _kit.Store.Find<QualityTest>(b.TestId)?.Results ?? new();
            estimates = b.Estimates.Select(e => { var l = limits.FirstOrDefault(x => BlendQualityService.Same(x.Property, e.Property)); return new PropertyEstimate(e.Property, l?.Unit, e.Value, _quality.RuleFor(e.Property).Kind, true, e.Approximate, l?.Min, l?.Max, EstimateState.NoLimit, "Račun iz trenutka odobrenja.", lab.FirstOrDefault(r => BlendQualityService.Same(r.Property, e.Property))?.Value); }).ToList();
        }
        var findings = live ? await CheckAsync(b, estimates, ct) : new();
        var trace = b.Components.SelectMany(c => c.TransferIds).Select(id => _kit.Store.Get<TankTransfer>(id)).Where(t => t.Status == TransferStatus.Completed).Select(t => new BlendTrace(_kit.Dir.Name<Tank>(t.SourceTankId), _kit.Store.Get<Sublot>(t.SourceSublotId).Number, _kit.Dir.Name<Company>(t.OwnerId), _kit.Dir.Name<Material>(t.MaterialId), t.TransferredQuantity ?? 0, _kit.Store.Get<Sublot>(t.CreatedSublotId!.Value).Number, t.Number)).ToList();
        var notes = new List<string> { "Račun nije rezultat laboratorije. Roba se toči tek kada uzorak bude pušten.", "Vlasništvo se ne menja: svaki vlasnik u mešavini ima onoliko koliko je dao.", "Mešanjem se akciza ne obračunava. Obračun nastaje pri otpremi, po stopi proizvoda koji se izdaje." };
        return new(b, tank.Name, _kit.Dir.Name<Material>(b.MaterialId), heel, await RoomAsync(tank, ct), findings, estimates, trace, Bio(b), notes, b.Status == BlendStatus.Mixing ? b.PumpedUtc!.Value.AddMinutes(b.MixingMinutes) : null);
    }
    public Task<BlendView> ViewAsync(int id, CancellationToken ct = default) => ViewAsync(Get(id, 0), ct);
    public Task<BlendView> PreviewAsync(BlendInput input, CancellationToken ct = default) { var b = Draft(input); b.Number = "-"; return ViewAsync(b, ct); }

    private static void Ensure(List<BlendFinding> findings, string? reason)
    {
        if (findings.Where(x => x.Level == FindingLevel.Stop).Select(x => x.Text).ToList() is { Count: > 0 } stops) throw new TmsException("Mešanje nije moguće dok se ne ispravi sledeće.", 409, stops);
        if (string.IsNullOrWhiteSpace(reason) && findings.Where(x => x.Level == FindingLevel.Reason).Select(x => x.Text).ToList() is { Count: > 0 } asks) throw new TmsException("Provera ima primedbe; za nastavak je obavezan razlog.", 409, asks);
    }

    // ---------- Koraci ----------
    public async Task<BlendOrder> ApproveAsync(int id, BlendStep step, CancellationToken ct = default)
    {
        var b = Get(id, step.Version, BlendStatus.Draft); _kit.EnsureOther(b.CreatedBy); var estimates = Estimate(b, Heel(b));
        Ensure(await CheckAsync(b, estimates, ct), step.Reason); var before = Audit.Copy(b);
        b.Status = BlendStatus.Approved; b.ApprovedUtc = _kit.Journal.Now; b.ApprovedBy = _kit.Journal.Operator; b.ApprovalReason = string.IsNullOrWhiteSpace(step.Reason) ? null : step.Reason.Trim();
        b.Estimates = estimates.Select(e => new BlendEstimate { Property = e.Property, Value = e.Value, Approximate = e.Approximate }).ToList();
        _kit.Audit.Updated(before, b); _kit.Journal.Write(b.ApprovalReason is null ? LogCategory.Operator : LogCategory.Override, $"Odobreno mešanje {b.Number}. Razlog: {b.ApprovalReason ?? "-"}");
        return b;
    }
    /// <summary>Odobren nalog se vraća u nacrt kada treba menjati količine; posle izmene se ponovo odobrava.</summary>
    public BlendOrder Reopen(int id, BlendStep step)
    {
        var b = Get(id, step.Version, BlendStatus.Approved); var before = Audit.Copy(b); b.Status = BlendStatus.Draft; b.ApprovedUtc = null; b.ApprovedBy = null; b.ApprovalReason = null; b.Estimates = new(); _kit.Audit.Updated(before, b);
        return b;
    }

    public async Task<BlendOrder> StartAsync(int id, BlendStep step, CancellationToken ct = default)
    {
        var b = Get(id, step.Version, BlendStatus.Approved); var tank = _kit.Store.Get<Tank>(b.TankId);
        // Razlog dat pri odobrenju važi i ovde, ali nova zabrana zaustavlja i odobren nalog.
        Ensure(await CheckAsync(b, null, ct), step.Reason ?? b.ApprovalReason);
        if (_kit.Busy(tank.Id)) throw TmsException.Conflict($"Na rezervoaru {tank.Name} je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.");
        foreach (var source in b.Components.Select(c => _kit.Store.Get<Tank>(c.SourceTankId)).Where(s => _kit.Busy(s.Id, receiptOnly: true))) throw TmsException.Conflict($"U rezervoar {source.Name} upravo stiže roba; njen kvalitet još nije poznat.");
        b.MeasuredStartL = await MeasureAsync(tank, $"Početak mešanja {b.Number}", ct);
        b.Status = BlendStatus.InProgress; b.StartedUtc = _kit.Journal.Now;
        _kit.Journal.Write(LogCategory.Workflow, $"Počelo mešanje {b.Number} u rezervoaru {tank.Name}; točenje iz njega je zaustavljeno.");
        return b;
    }
    private async Task<decimal?> MeasureAsync(Tank tank, string note, CancellationToken ct) { try { return (await _history.MeasureAsync(tank, note, ct)).VolumeL; } catch (TmsException ex) when (ex.StatusCode == 503) { return null; } }

    /// <summary>Sastojak je prepumpan: upisuje se stvarna količina i odmah knjiži.</summary>
    public async Task<BlendOrder> PumpedAsync(int id, BlendStep step, CancellationToken ct = default)
    {
        var b = Get(id, step.Version, BlendStatus.InProgress); var c = b.Components.FirstOrDefault(x => x.Line == step.Line) ?? throw new TmsException("Izaberite sastojak.");
        if (c.ActualL15 is not null) throw TmsException.Conflict("Količina za taj sastojak je već upisana.");
        var quantity = step.Quantity ?? c.PlannedL15; Guard.Positive(quantity, "Količina");
        Tank tank = _kit.Store.Get<Tank>(b.TankId), source = _kit.Store.Get<Tank>(c.SourceTankId); var room = await RoomAsync(tank, ct);
        if (quantity > room) throw TmsException.Conflict($"U rezervoar {tank.Name} staje još {BlendKit.N(room)} L, a nalog dodaje {BlendKit.N(quantity)} L.");
        if (source.MaterialId != c.MaterialId) throw TmsException.Conflict($"Rezervoar {source.Name} je promenio robu otkako je nalog napravljen.");
        if (_quality.Values(source) is { Verdict: QualityVerdict.Rejected } bad && b.ApprovalReason is null) throw TmsException.Conflict($"Roba u rezervoaru {source.Name} je u međuvremenu odbijena po uzorku {bad.TestNumber}.");
        c.TransferIds = _booking.Move(source, tank, c.OwnerId, quantity, $"Mešanje {b.Number}"); c.ActualL15 = quantity; c.BookedUtc = _kit.Journal.Now; c.BookedBy = _kit.Journal.Operator;
        _kit.Journal.Write(LogCategory.Stock, $"Mešanje {b.Number}: {quantity:0.#} L15 iz rezervoara {source.Name} u {tank.Name}.");
        return b;
    }
    /// <summary>Pogrešno upisana količina jednog sastojka, dok prepumpavanje još traje.</summary>
    public BlendOrder UndoLine(int id, BlendStep step)
    {
        var b = Get(id, step.Version, BlendStatus.InProgress); Guard.Required(step.Reason, "Razlog"); var c = b.Components.FirstOrDefault(x => x.Line == step.Line && x.TransferIds.Count > 0) ?? throw new TmsException("Izaberite sastojak.");
        _booking.Undo(c.TransferIds); c.TransferIds = new(); c.ActualL15 = null; c.BookedUtc = null; c.BookedBy = null;
        _kit.Journal.Write(LogCategory.Operator, $"Mešanje {b.Number}: poništen unos za sastojak {c.Line}. Razlog: {step.Reason!.Trim()}");
        return b;
    }
    public BlendOrder FinishPumping(int id, BlendStep step)
    {
        var b = Get(id, step.Version, BlendStatus.InProgress); if (b.Components.All(c => c.ActualL15 is null)) throw TmsException.Conflict("Nijedan sastojak nije upisan.");
        if (b.Components.Any(c => c.ActualL15 is null) && string.IsNullOrWhiteSpace(step.Reason)) throw new TmsException("Nisu upisani svi sastojci; za nastavak je obavezan razlog.", 409);
        foreach (var c in b.Components.Where(c => c.ActualL15 is null)) c.ActualL15 = 0;
        // Od ovog trenutka važi račun po stvarnim količinama; njega kasnije poredimo sa laboratorijom.
        b.Estimates = Estimate(b, Heel(b)).Select(e => new BlendEstimate { Property = e.Property, Value = e.Value, Approximate = e.Approximate }).ToList();
        b.Status = BlendStatus.Mixing; b.PumpedUtc = _kit.Journal.Now; _kit.Journal.Write(LogCategory.Workflow, $"Mešanje {b.Number}: prepumpavanje je završeno, roba se meša.");
        return b;
    }
    public async Task<BlendOrder> FinishMixingAsync(int id, BlendStep step, CancellationToken ct = default)
    {
        var b = Get(id, step.Version, BlendStatus.Mixing); var left = b.PumpedUtc!.Value.AddMinutes(b.MixingMinutes) - _kit.Journal.Now;
        if (left > TimeSpan.Zero)
        {
            if (string.IsNullOrWhiteSpace(step.Reason)) throw new TmsException($"Mešanje treba da traje još {Math.Ceiling(left.TotalMinutes):0} min; za raniji kraj je obavezan razlog.", 409);
            _kit.Journal.Write(LogCategory.Override, $"Mešanje {b.Number} je skraćeno. Razlog: {step.Reason.Trim()}");
        }
        var tank = _kit.Store.Get<Tank>(b.TankId); b.MeasuredEndL = await MeasureAsync(tank, $"Kraj mešanja {b.Number}", ct); b.MixedUtc = _kit.Journal.Now; b.Status = BlendStatus.AwaitingSample;
        _kit.Journal.Write(LogCategory.Workflow, $"Mešanje {b.Number} je završeno; rezervoar {tank.Name} čeka uzorak.");
        return b;
    }
    /// <summary>Kada laboratorija pusti uzorak uzet posle mešanja, nalog se zatvara sam.</summary>
    public int ReleasePassed()
    {
        var n = 0;
        foreach (var b in _kit.Store.Set<BlendOrder>().Where(b => b.Status == BlendStatus.AwaitingSample).ToList())
        {
            var tank = _kit.Store.Get<Tank>(b.TankId); if (BlendGate.Passed(_kit.Store, tank, b.MixedUtc ?? b.CreatedUtc) is not { } test) continue;
            b.Status = BlendStatus.Released; b.TestId = test.Id; b.ReleasedUtc = _kit.Journal.Now; n++;
            _kit.Journal.Write(LogCategory.Workflow, $"Mešavina {b.Number} je puštena po uzorku {test.Number}.");
        }
        return n;
    }
    /// <summary>Otkazivanje. Ako je nešto proknjiženo, knjiženje se poništava: to je za pogrešan unos, a ne za robu koja je stvarno pomešana.</summary>
    public BlendOrder Cancel(int id, BlendStep step)
    {
        var b = Get(id, step.Version); if (b.Status == BlendStatus.Cancelled) throw TmsException.Conflict("Nalog za mešanje je već otkazan.");
        Guard.Required(step.Reason, "Razlog"); var booked = b.Components.SelectMany(c => c.TransferIds).ToList(); var before = Audit.Copy(b);
        if (booked.Count > 0)
        {
            if (_kit.Busy(b.TankId)) throw TmsException.Conflict($"Na rezervoaru {_kit.Dir.Name<Tank>(b.TankId)} je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.");
            _booking.Undo(booked); foreach (var c in b.Components) { c.ActualL15 = null; c.TransferIds = new(); c.BookedUtc = null; c.BookedBy = null; }
        }
        b.Status = BlendStatus.Cancelled; b.CancelledUtc = _kit.Journal.Now; b.CancelReason = step.Reason!.Trim();
        _kit.Audit.Updated(before, b); _kit.Journal.Write(LogCategory.Operator, $"Otkazano mešanje {b.Number}. Razlog: {b.CancelReason}");
        return b;
    }
}
