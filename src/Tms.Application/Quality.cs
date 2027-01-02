using System.Security.Cryptography;
using Tms.Domain;

namespace Tms.Application;

public enum TankQualityState { NotRequired, Released, AwaitingSample, AwaitingDecision, Expired, Rejected }
/// <param name="CanLoad">Da li utovar iz rezervoara sme da počne.</param>
/// <param name="Reason">Zašto ne sme, i šta treba uraditi.</param>
public record TankQuality(int TankId, TankQualityState State, bool CanLoad, string? Reason, int? TestId, string? TestNumber, DateTime? ValidUntilUtc);
public enum QualityCheckState { Ok, BelowMin, AboveMax, Missing, NoLimit }
public record QualityCheck(string Property, string? Unit, string? Method, decimal? Value, decimal? Min, decimal? Max, QualityCheckState State);
public record QualityTestInput(int TankId, int? SublotId, DateTime? SampledUtc, string? Laboratory, string? CertificateNumber, DateTime? ValidUntilUtc, string? Note, List<QualityResult>? Results, int Version = 0);

/// <summary>
/// Kvalitet robe: zahtevi po materijalu, rezultati laboratorije i puštanje rezervoara. Odbijen uzorak zaustavlja utovar iz svakog
/// rezervoara; rezervoar koji traži puštanje mora biti pušten posle svake nove robe koja u njega uđe.
/// </summary>
public class QualityService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public QualityService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    public QualitySpec Save(QualitySpec spec)
    {
        Guard.Required(spec.Name, "Naziv"); _store.Get<Material>(spec.MaterialId);
        if (spec.Limits.Count == 0) throw new TmsException("Zahtev kvaliteta mora imati bar jedno svojstvo.");
        foreach (var l in spec.Limits)
        {
            Guard.Required(l.Property, "Svojstvo"); l.Property = l.Property.Trim();
            if (l.Min is { } min && l.Max is { } max && min > max) throw new TmsException($"Svojstvo {l.Property}: donja granica je veća od gornje.");
        }
        if (spec.Limits.GroupBy(l => l.Property, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new TmsException("Isto svojstvo je navedeno više puta.");
        // Rezultat se poredi sa jednim zahtevom; dva važeća bi mogla dati suprotan odgovor za isti uzorak.
        if (spec.Active && _store.Set<QualitySpec>().Any(x => x.Active && x.MaterialId == spec.MaterialId && x.Id != spec.Id)) throw TmsException.Conflict("Za ovaj materijal već postoji važeći zahtev kvaliteta.");
        if (spec.Id == 0) { _store.Add(spec); _audit.Created(spec); return spec; }
        var old = _store.Get<QualitySpec>(spec.Id); Concurrency.Check(old, spec.Version);
        var changes = Audit.Diff(old, spec);
        _store.Update(spec);
        var saved = _store.Get<QualitySpec>(spec.Id); _audit.Updated(saved, changes);
        return saved;
    }
    public void DeleteSpec(int id) { var s = _store.Get<QualitySpec>(id); _audit.Deleted(s); _store.Remove(s); }

    public QualityTest SaveTest(int id, QualityTestInput input)
    {
        var tank = _store.Get<Tank>(input.TankId);
        if (_store.Find<Sublot>(input.SublotId) is { } sublot && sublot.TankId != tank.Id) throw new TmsException("Sublot nije u izabranom rezervoaru.");
        var sampled = input.SampledUtc ?? _journal.Now;
        if (sampled > _journal.Now.AddMinutes(5)) throw new TmsException("Vreme uzorkovanja ne može biti u budućnosti.");
        if (input.ValidUntilUtc is { } until && until <= sampled) throw new TmsException("Rok važenja mora biti posle uzorkovanja.");
        var results = (input.Results ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Property)).ToList();
        if (results.GroupBy(r => r.Property.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new TmsException("Isto svojstvo je navedeno više puta.");
        foreach (var r in results) r.Property = r.Property.Trim();
        QualityTest test; QualityTest? before = null;
        if (id == 0) test = new QualityTest { Number = $"Q-{_store.Set<QualityTest>().Count() + 1:000000}" };
        else
        {
            test = _store.Get<QualityTest>(id); Concurrency.Check(test, input.Version);
            if (test.Verdict != QualityVerdict.Pending) throw TmsException.Conflict("O ovom uzorku je već odlučeno; za novi rezultat unesite nov uzorak.");
            before = Audit.Copy(test);
        }
        test.TankId = tank.Id; test.MaterialId = tank.MaterialId; test.SublotId = input.SublotId; test.SampledUtc = sampled; test.Laboratory = input.Laboratory; test.CertificateNumber = input.CertificateNumber;
        test.ValidUntilUtc = input.ValidUntilUtc; test.Note = input.Note; test.Results = results;
        if (before is null) { _store.Add(test); _audit.Created(test); _journal.Write(LogCategory.Operator, $"Uneto ispitivanje {test.Number} za rezervoar {tank.Name}."); }
        else _audit.Updated(before, test);
        return test;
    }

    /// <summary>Poredi rezultate sa važećim zahtevom za materijal. Rezultat koji zahtev ne pominje ostaje u spisku, bez ocene.</summary>
    public List<QualityCheck> Evaluate(QualityTest test)
    {
        var limits = _store.Set<QualitySpec>().Where(s => s.MaterialId == test.MaterialId && s.Active).ToList().SelectMany(s => s.Limits).ToList();
        decimal? Value(string property) => test.Results.FirstOrDefault(r => string.Equals(r.Property, property, StringComparison.OrdinalIgnoreCase))?.Value;
        var checks = limits.Select(l =>
        {
            var v = Value(l.Property);
            var state = v is null ? (l.Required ? QualityCheckState.Missing : QualityCheckState.NoLimit) : l.Min is { } min && v < min ? QualityCheckState.BelowMin : l.Max is { } max && v > max ? QualityCheckState.AboveMax : QualityCheckState.Ok;
            return new QualityCheck(l.Property, l.Unit, l.Method, v, l.Min, l.Max, state);
        }).ToList();
        checks.AddRange(test.Results.Where(r => limits.All(l => !string.Equals(l.Property, r.Property, StringComparison.OrdinalIgnoreCase))).Select(r => new QualityCheck(r.Property, null, null, r.Value, null, null, QualityCheckState.NoLimit)));
        return checks;
    }
    public static bool Fails(QualityCheck c) => c.State is QualityCheckState.BelowMin or QualityCheckState.AboveMax or QualityCheckState.Missing;

    /// <summary>Puštanje ili odbijanje robe. Puštanje van granica traži razlog i pravo premošćenja.</summary>
    public QualityTest Decide(int id, bool release, string? reason, bool mayDeviate)
    {
        var test = _store.Get<QualityTest>(id); var tank = _store.Get<Tank>(test.TankId);
        if (test.Verdict != QualityVerdict.Pending) throw TmsException.Conflict("O ovom uzorku je već odlučeno; za novi rezultat unesite nov uzorak.");
        if (test.MaterialId != tank.MaterialId) throw TmsException.Conflict("U rezervoaru je u međuvremenu druga vrsta robe; uzmite nov uzorak.");
        var failing = Evaluate(test).Where(Fails).ToList();
        var before = Audit.Copy(test);
        if (release && failing.Count > 0)
        {
            var details = failing.Select(Describe).ToList();
            if (!mayDeviate) throw new TmsException("Rezultati nisu u granicama; robu može pustiti samo korisnik sa pravom premošćenja, uz razlog.", 403, details);
            if (string.IsNullOrWhiteSpace(reason)) throw new TmsException("Rezultati nisu u granicama; za puštanje je obavezan razlog.", 409, details.Append("OVERRIDE_REQUIRED"));
            test.DeviationReason = reason.Trim();
            _journal.Write(LogCategory.Override, $"Uzorak {test.Number}: roba u rezervoaru {tank.Name} puštena uprkos odstupanju. Razlog: {test.DeviationReason}");
        }
        if (!release) { Guard.Required(reason, "Razlog"); test.Note = string.IsNullOrWhiteSpace(test.Note) ? reason!.Trim() : $"{test.Note}\n{reason!.Trim()}"; }
        test.Verdict = release ? QualityVerdict.Released : QualityVerdict.Rejected; test.DecidedUtc = _journal.Now; test.DecidedBy = _journal.Operator;
        _audit.Updated(before, test);
        _journal.Write(LogCategory.Operator, release ? $"Uzorak {test.Number}: roba u rezervoaru {tank.Name} je puštena." : $"Uzorak {test.Number}: roba u rezervoaru {tank.Name} je odbijena.");
        return test;
    }
    private static string Describe(QualityCheck c) => c.State switch
    {
        QualityCheckState.Missing => $"{c.Property}: nema rezultata.",
        QualityCheckState.BelowMin => $"{c.Property}: {c.Value:0.####} je ispod najmanje dozvoljenog {c.Min:0.####}.",
        _ => $"{c.Property}: {c.Value:0.####} je iznad najviše dozvoljenog {c.Max:0.####}."
    };

    public TankQuality TankState(Tank tank)
    {
        var tests = _store.Set<QualityTest>().Where(t => t.TankId == tank.Id && t.MaterialId == tank.MaterialId).ToList().OrderByDescending(t => t.SampledUtc).ThenByDescending(t => t.Id).ToList();
        var decided = tests.FirstOrDefault(t => t.Verdict != QualityVerdict.Pending);
        TankQuality Result(TankQualityState state, string? reason, QualityTest? t) => new(tank.Id, state, reason is null, reason, t?.Id, t?.Number, t?.ValidUntilUtc);
        if (decided is { Verdict: QualityVerdict.Rejected }) return Result(TankQualityState.Rejected, $"Rezervoar {tank.Name}: laboratorija je odbila robu (uzorak {decided.Number}). Uzmite nov uzorak ili sklonite robu.", decided);
        if (BlendGate.Blocks(_store, tank) is { } blend) return Result(TankQualityState.AwaitingSample, blend, null);
        if (!tank.RequiresRelease) return Result(TankQualityState.NotRequired, null, decided);
        var newest = LastFilled(tank.Id);
        var valid = decided is not null && (newest is null || decided.SampledUtc >= newest) ? decided : null;
        if (valid is null)
        {
            var pending = tests.FirstOrDefault(t => t.Verdict == QualityVerdict.Pending && (newest is null || t.SampledUtc >= newest));
            return pending is not null
                ? Result(TankQualityState.AwaitingDecision, $"Rezervoar {tank.Name}: uzorak {pending.Number} čeka odluku laboratorije.", pending)
                : Result(TankQualityState.AwaitingSample, $"Rezervoar {tank.Name}: roba nije puštena posle poslednjeg prijema. Uzmite uzorak i unesite rezultat.", null);
        }
        if (valid.ValidUntilUtc is { } until && until < _journal.Now) return Result(TankQualityState.Expired, $"Rezervoar {tank.Name}: puštanje po uzorku {valid.Number} je isteklo. Uzmite nov uzorak.", valid);
        return Result(TankQualityState.Released, null, valid);
    }
    /// <summary>Kada je u rezervoar poslednji put ušla roba. Sublot koji je napravilo poravnanje nije nova roba.</summary>
    private DateTime? LastFilled(int tankId)
    {
        var gains = _store.Set<StockAdjustment>().Where(a => a.TankId == tankId && a.Kind == AdjustmentKind.ReconciliationGain && a.SublotId != null).Select(a => a.SublotId!.Value).ToHashSet();
        return _store.Set<Sublot>().Where(s => s.TankId == tankId).ToList().Where(s => !gains.Contains(s.Id)).Select(s => (DateTime?)s.CreatedUtc).Max();
    }

    /// <summary>Poziva se pre svakog odobrenja utovara: zaustavlja utovar iz rezervoara čija roba nije puštena ili je odbijena.</summary>
    public void EnsureReleased(Tank tank)
    {
        if (TankState(tank) is { CanLoad: false } state) throw TmsException.Conflict(state.Reason!);
    }
    public List<TankQuality> States() => _store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(TankState).ToList();
}

/// <summary>Fajlovi uz zapise. Primaju se samo PDF, PNG i JPEG, prepoznati po sadržaju, a ne po imenu.</summary>
public class AttachmentService
{
    public const int MaxBytes = 10 * 1024 * 1024;
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public AttachmentService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    private void EnsureOwner(string entityType, int entityId)
    {
        switch (entityType)
        {
            case nameof(Tank): _store.Get<Tank>(entityId); break;
            case nameof(Sublot): _store.Get<Sublot>(entityId); break;
            case nameof(MaintenanceAsset): _store.Get<MaintenanceAsset>(entityId); break;
            case nameof(WorkOrder): _store.Get<WorkOrder>(entityId); break;
            case nameof(QualityTest): _store.Get<QualityTest>(entityId); break;
            case nameof(MeterCalibration): _store.Get<MeterCalibration>(entityId); break;
            case nameof(Material): _store.Get<Material>(entityId); break;
            case nameof(Shipment): _store.Get<Shipment>(entityId); break;
            case nameof(Credential): _store.Get<Credential>(entityId); break;
            case nameof(BioLot): _store.Get<BioLot>(entityId); break;
            default: throw new TmsException("Uz ovu vrstu zapisa se ne prilažu fajlovi.");
        }
    }
    /// <summary>Vrsta fajla po sadržaju, a ne po imenu; prazno za sve što se ne prihvata.</summary>
    public static string? Detect(byte[] d) =>
        d.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
        : d.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) ? "image/png"
        : d.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }) ? "image/jpeg" : null;

    public static string CleanName(string fileName)
    {
        var name = new string(Path.GetFileName(fileName.Replace('\\', '/')).Where(c => !char.IsControl(c) && c is not ('"' or '<' or '>')).ToArray()).Trim();
        return name.Length == 0 ? "document" : name.Length > 200 ? name[^200..] : name;
    }

    public Attachment Add(string entityType, int entityId, AttachmentKind kind, bool withDelivery, string fileName, byte[] data)
    {
        EnsureOwner(entityType, entityId);
        if (data.Length == 0) throw new TmsException("Fajl je prazan.");
        if (data.Length > MaxBytes) throw new TmsException("Fajl je veći od 10 MB.", 413);
        var type = Detect(data) ?? throw new TmsException("Prihvataju se samo PDF, PNG i JPEG fajlovi.", 415);
        var name = CleanName(fileName);
        var a = _store.Add(new Attachment
        {
            EntityType = entityType, EntityId = entityId, Kind = kind, WithDelivery = withDelivery, FileName = name, ContentType = type, SizeBytes = data.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(data)), UploadedUtc = _journal.Now, UploadedBy = _journal.Operator
        });
        _store.Add(new AttachmentContent { AttachmentId = a.Id, Data = data });
        _audit.Created(a);
        return a;
    }
    public List<Attachment> For(string entityType, int entityId) => _store.Set<Attachment>().Where(a => a.EntityType == entityType && a.EntityId == entityId).OrderBy(a => a.Id).ToList();
    public (Attachment Info, byte[] Data) Read(int id)
    {
        var a = _store.Get<Attachment>(id);
        var content = _store.Set<AttachmentContent>().FirstOrDefault(c => c.AttachmentId == id) ?? throw TmsException.NotFound("Sadržaj fajla");
        return (a, content.Data);
    }
    public void Delete(int id)
    {
        var a = _store.Get<Attachment>(id);
        if (_store.Set<Document>().Any(d => d.AttachmentId == id)) throw TmsException.Conflict("Fajl je već izdat uz otpremnicu i ne može se obrisati.");
        if (_store.Set<AttachmentContent>().FirstOrDefault(c => c.AttachmentId == id) is { } content) _store.Remove(content);
        _audit.Deleted(a); _store.Remove(a);
    }

    /// <summary>Fajlovi koji idu uz otpremu robe iz zadatih rezervoara i sublot-ova: uz sam zapis, uz materijal i uz uzorak po kome je roba puštena.</summary>
    public List<Attachment> ForDelivery(IReadOnlyCollection<SublotDraw> draws)
    {
        var tanks = draws.Select(d => d.TankId).ToHashSet(); var sublots = draws.Select(d => d.SublotId).ToHashSet(); var materials = draws.Select(d => d.MaterialId).ToHashSet();
        var tests = _store.Set<QualityTest>().Where(t => t.Verdict == QualityVerdict.Released && tanks.Contains(t.TankId)).ToList()
            .GroupBy(t => t.TankId).Select(g => g.OrderByDescending(t => t.SampledUtc).ThenByDescending(t => t.Id).First().Id).ToHashSet();
        return _store.Set<Attachment>().Where(a => a.WithDelivery).ToList().Where(a => a.EntityType switch
        {
            nameof(Tank) => tanks.Contains(a.EntityId), nameof(Sublot) => sublots.Contains(a.EntityId), nameof(Material) => materials.Contains(a.EntityId), nameof(QualityTest) => tests.Contains(a.EntityId), _ => false
        }).OrderBy(a => a.Id).ToList();
    }
}
