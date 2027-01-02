using Tms.Domain;

namespace Tms.Application;

/// <summary>
/// Zatvara i vraća opremu kroz iste oznake koje menja i čovek: rezervoar u radu, ruka aktivna, ostrvo u redu čekanja.
/// Točenje koje traje se ne prekida; zatvaranje sprečava samo nova. Opremi se ne šalje nikakva komanda.
/// </summary>
public class ClosureService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly QueueService _queue;
    public ClosureService(ITmsStore store, Journal journal, Directory dir, QueueService queue) { _store = store; _journal = journal; _dir = dir; _queue = queue; }

    private static IQueryable<EquipmentClosure> Open(ITmsStore store) => store.Set<EquipmentClosure>().Where(c => c.ReleasedUtc == null);
    /// <summary>Pred svako novo točenje: ruka ili njeno ostrvo su zatvoreni i kada je neko oznaku ručno vratio.</summary>
    public static void Ensure(ITmsStore store, Arm arm)
    {
        if (Open(store).FirstOrDefault(c => c.Kind == PlaceKind.Arm && c.PlaceId == arm.Id || c.Kind == PlaceKind.Bay && c.PlaceId == arm.BayId) is { } c)
            throw TmsException.Conflict($"{arm.Name} je van rada zbog {c.SourceNumber}; novo točenje nije dozvoljeno.");
    }
    /// <summary>Prepumpavanje staje samo zbog dozvole za rad: rezervoar u kvaru sme da se isprazni, a onaj u kome se radi ne sme da se dira.</summary>
    public static void EnsureNoPermit(ITmsStore store, params Tank[] tanks)
    {
        foreach (var t in tanks) if (Open(store).FirstOrDefault(c => c.Source == ClosureSource.Permit && c.Kind == PlaceKind.Tank && c.PlaceId == t.Id) is { } c) throw TmsException.Conflict($"Na rezervoaru {t.Name} se radi po dozvoli {c.SourceNumber}; prepumpavanje nije dozvoljeno.");
    }

    /// <summary>Druga radnja je završila sa rezervoarom: vraća se u rad samo ako ga ne drži nijedan nalog ni dozvola, inače kada poslednji završi.</summary>
    public static void Return(ITmsStore store, Tank tank, bool on)
    {
        var held = Open(store).Where(c => c.Kind == PlaceKind.Tank && c.PlaceId == tank.Id).ToList(); tank.InService = on && held.Count == 0;
        if (on) foreach (var c in held) c.WasOn = true;
    }

    public List<EquipmentClosure> Open() => Open(_store).OrderBy(c => c.Id).ToList();
    public string Name(WorkPlace p) => Name(p.Kind, p.PlaceId);
    public string Name(PlaceKind kind, int id) => kind switch { PlaceKind.Tank => _dir.Name<Tank>(id), PlaceKind.Arm => _dir.Name<Arm>(id), _ => _dir.Name<Bay>(id) };

    /// <summary>Ostrvo povlači sve svoje ruke: dok se na njemu radi, ne toči se ni na jednoj.</summary>
    public List<(PlaceKind Kind, int Id)> Expand(IEnumerable<WorkPlace> places)
    {
        var all = new List<(PlaceKind, int)>();
        foreach (var p in places) { all.Add((p.Kind, p.PlaceId)); if (p.Kind == PlaceKind.Bay) all.AddRange(_store.Set<Arm>().Where(a => a.BayId == p.PlaceId).Select(a => a.Id).ToList().Select(a => (PlaceKind.Arm, a))); }
        return all.Distinct().ToList();
    }
    public void Check(IEnumerable<WorkPlace> places)
    {
        foreach (var p in places) _ = p.Kind switch { PlaceKind.Tank => (Entity)_store.Get<Tank>(p.PlaceId), PlaceKind.Arm => _store.Get<Arm>(p.PlaceId), _ => _store.Get<Bay>(p.PlaceId) };
    }

    private bool? Flag(PlaceKind kind, int id) => kind switch { PlaceKind.Tank => _store.Find<Tank>(id)?.InService, PlaceKind.Arm => _store.Find<Arm>(id)?.Active, _ => _store.Find<Bay>(id)?.QueueEnabled };
    private void Set(PlaceKind kind, int id, bool on)
    {
        switch (kind)
        {
            case PlaceKind.Tank: if (_store.Find<Tank>(id) is { } t) t.InService = on; break;
            case PlaceKind.Arm: if (_store.Find<Arm>(id) is { } a) a.Active = on; break;
            default: if (_store.Find<Bay>(id) is { } b) b.QueueEnabled = on; break;
        }
    }

    public void Close(ClosureSource source, int sourceId, string number, IEnumerable<WorkPlace> places)
    {
        var open = Open(); var added = new List<string>();
        foreach (var (kind, id) in Expand(places))
        {
            var same = open.Where(c => c.Kind == kind && c.PlaceId == id).ToList(); if (Flag(kind, id) is not { } on || same.Any(c => c.Source == source && c.SourceId == sourceId)) continue;
            // Ono što je već bilo isključeno iz drugog razloga ne sme da se uključi kada se radovi završe.
            _store.Add(new EquipmentClosure { Kind = kind, PlaceId = id, Source = source, SourceId = sourceId, SourceNumber = number, WasOn = same.Count > 0 ? same[0].WasOn : on, ClosedUtc = _journal.Now });
            Set(kind, id, false); added.Add(Name(kind, id));
        }
        if (added.Count > 0) _journal.Write(LogCategory.Operator, $"{number}: van rada su {string.Join(", ", added)}.");
    }

    /// <summary>Vraća ono što više nijedan nalog ni dozvola ne drži zatvorenim, i poziva vozila koja su na to čekala.</summary>
    public async Task ReleaseAsync(ClosureSource source, int sourceId, CancellationToken ct = default)
    {
        var open = Open(); var mine = open.Where(c => c.Source == source && c.SourceId == sourceId).ToList(); if (mine.Count == 0) return;
        var back = new List<string>(); var still = new List<string>();
        foreach (var c in mine)
        {
            c.ReleasedUtc = _journal.Now;
            if (open.Any(x => x.ReleasedUtc is null && x.Kind == c.Kind && x.PlaceId == c.PlaceId)) { still.Add(Name(c.Kind, c.PlaceId)); continue; }
            // Rezervoar u kome još traje promena robe vraća se tek kada se ona završi.
            if (c.WasOn && c.Kind == PlaceKind.Tank && _store.Set<TankChangeover>().FirstOrDefault(x => x.TankId == c.PlaceId && x.Status == ChangeoverStatus.Open) is { } change) { change.WasInService = true; still.Add(Name(c.Kind, c.PlaceId)); continue; }
            if (c.WasOn) { Set(c.Kind, c.PlaceId, true); back.Add(Name(c.Kind, c.PlaceId)); }
        }
        if (back.Count > 0) _journal.Write(LogCategory.Operator, $"{mine[0].SourceNumber}: u rad se vraćaju {string.Join(", ", back)}.");
        if (still.Count > 0) _journal.Write(LogCategory.Operator, $"{mine[0].SourceNumber} je završen, ali van rada zbog drugih radova ostaju {string.Join(", ", still)}.");
        await _queue.DispatchAsync(ct);
    }

    /// <summary>Oznaka koju je neko ručno vratio dok radovi traju ponovo se skida.</summary>
    public void Tick()
    {
        foreach (var g in Open().GroupBy(c => (c.Kind, c.PlaceId)))
        {
            if (Flag(g.Key.Kind, g.Key.PlaceId) != true) continue;
            Set(g.Key.Kind, g.Key.PlaceId, false); foreach (var c in g) c.WasOn = true;
            _journal.Write(LogCategory.Operator, $"{Name(g.Key.Kind, g.Key.PlaceId)} je vraćen u rad dok traje {g.First().SourceNumber}; oznaka je ponovo skinuta.");
        }
    }

    /// <summary>Šta na tim mestima upravo teče. Dok ičega ima, rad po dozvoli ne sme da počne.</summary>
    public List<string> Running(IEnumerable<WorkPlace> places)
    {
        var all = Expand(places); var arms = all.Where(p => p.Kind == PlaceKind.Arm).Select(p => p.Id).ToHashSet(); var tanks = all.Where(p => p.Kind == PlaceKind.Tank).Select(p => p.Id).ToHashSet(); var list = new List<string>();
        foreach (var a in _store.Set<MeterAuthorization>().Where(a => a.Open).ToList().Where(a => arms.Contains(a.ArmId) || a.TankId is { } t && tanks.Contains(t) || a.TankIds.Any(tanks.Contains)))
            list.Add($"Na mestu {_dir.Name<Arm>(a.ArmId)} točenje je u toku; ne prekida se, a novo nije moguće.");
        if (tanks.Count == 0) return list;
        foreach (var t in _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.InProgress).ToList().Where(t => tanks.Contains(t.SourceTankId) || tanks.Contains(t.DestinationTankId))) list.Add($"Prepumpavanje {t.Number} je u toku.");
        foreach (var m in _store.Set<BulkMovement>().Where(m => m.Status == BulkStatus.InProgress).ToList().Where(m => tanks.Contains(m.TankId))) list.Add($"Pretovar {m.Number} je u toku.");
        return list;
    }

    /// <summary>Šta zatvaranje menja u radu koji je već započet: upozorenje, ne zabrana.</summary>
    public List<string> Impact(IReadOnlyCollection<WorkPlace> places)
    {
        var list = Running(places); var all = Expand(places); var arms = all.Where(p => p.Kind == PlaceKind.Arm).Select(p => p.Id).ToHashSet(); var tanks = all.Where(p => p.Kind == PlaceKind.Tank).Select(p => p.Id).ToHashSet();
        if (arms.Count > 0)
            foreach (var e in _queue.Open().Where(e => e.Status is QueueStatus.Called or QueueStatus.Entered or QueueStatus.AtBay or QueueStatus.Loading && e.Plan.Any(p => arms.Contains(p.ArmId))))
                if (_store.Find<Shipment>(e.ShipmentId) is { } s && s.Loadable().Any(x => x.Status != SegmentStatus.Done && e.Plan.Any(p => p.SegmentNumber == x.Number && arms.Contains(p.ArmId))))
                    list.Add($"Vozilo {_dir.Registration(s)} ima plan točenja na ovoj opremi ({_dir.Name<Bay>(e.BayId)}); rasporedite ga ponovo.");
        if (tanks.Count > 0 && _store.Set<Arm>().ToList().Where(a => a.Tanks.Any(t => tanks.Contains(t.TankId))).Select(a => a.Name).ToList() is { Count: > 0 } feeding)
            list.Add($"Iz ovog rezervoara toče {string.Join(", ", feeding)}; dok ne dobiju drugi rezervoar, vozila se na njih ne pozivaju.");
        return list;
    }
}
