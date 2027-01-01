using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record BatchView(PipelineBatch Batch, DateTime StartUtc, DateTime EndUtc, decimal BookedL15, decimal InterfaceL15, Deviation Difference, List<BulkFinding> Findings, List<BulkProgress> Movements);
public record BatchComplete(decimal? CarrierL15, string? CarrierTicket, string? Note);

/// <summary>Cevovod: redosled serija, predviđeno vreme dolaska, promena rezervoara, mešavina na granici serija i predaja robe po listiću.</summary>
public class PipelineService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly BulkService _bulk; private readonly OutboundService _outbound; private readonly DocumentService _documents;
    public PipelineService(ITmsStore store, Journal journal, Directory dir, Records records, BulkService bulk, OutboundService outbound, DocumentService documents)
    { _store = store; _journal = journal; _dir = dir; _records = records; _bulk = bulk; _outbound = outbound; _documents = documents; }

    public Pipeline Save(Pipeline p)
    {
        Guard.Required(p.Name, "Naziv"); Guard.Positive(p.RateM3h, "Protok");
        if (p.AllowedPercent < 0) throw new TmsException("Dozvoljena razlika ne može biti negativna.");
        if (p.OperatorId is not null) _store.Get<Company>(p.OperatorId.Value);
        return _records.Save(p);
    }
    public void DeletePipeline(int id) { if (_store.Set<PipelineBatch>().Any(b => b.PipelineId == id)) throw TmsException.Conflict("Cevovod ima serije; umesto brisanja ga isključite."); _records.Delete<Pipeline>(id); }

    public PipelineBatch Save(PipelineBatch b)
    {
        var pipe = _store.Get<Pipeline>(b.PipelineId); _store.Get<Material>(b.MaterialId); _store.Get<Company>(b.OwnerId); Guard.Positive(b.NominatedL15, "Najavljena količina");
        if (!pipe.Active) throw TmsException.Conflict("Cevovod nije u radu.");
        if (b.PlannedUtc == default) throw new TmsException("Planirani početak je obavezan.");
        if (_store.Find<Tank>(b.TankId) is { } tank && tank.MaterialId != b.MaterialId) throw TmsException.Conflict($"Rezervoar {tank.Name} sadrži drugu robu ({_dir.Name<Material>(tank.MaterialId)}).");
        if (b.Id == 0)
        {
            b.Number = $"C-{_store.Set<PipelineBatch>().Count() + 1:000000}"; b.Status = BatchStatus.Planned; b.CompletedUtc = null; b.CarrierL15 = null; b.CarrierTicket = null;
            b.Sequence = _store.Set<PipelineBatch>().Where(x => x.PipelineId == b.PipelineId).Select(x => x.Sequence).ToList().Append(0).Max() + 1;
            return _records.Save(b);
        }
        var old = _store.Get<PipelineBatch>(b.Id);
        if (old.Status is BatchStatus.Completed or BatchStatus.Cancelled) throw TmsException.Conflict("Serija je zaključena.");
        if (old.Status == BatchStatus.InProgress && (old.MaterialId != b.MaterialId || old.OwnerId != b.OwnerId || old.Direction != b.Direction || old.PipelineId != b.PipelineId)) throw TmsException.Conflict("Serija je u toku; menja se samo količina, rezervoar i napomena.");
        b.Number = old.Number; b.Status = old.Status; b.Sequence = old.Sequence; b.CompletedUtc = old.CompletedUtc; b.CarrierL15 = old.CarrierL15; b.CarrierTicket = old.CarrierTicket;
        return _records.Save(b);
    }
    /// <summary>Pomera planiranu seriju za jedno mesto napred ili nazad.</summary>
    public void Move(int id, bool earlier)
    {
        var b = _store.Get<PipelineBatch>(id); if (b.Status != BatchStatus.Planned) throw TmsException.Conflict("Redosled se menja samo planiranim serijama.");
        var planned = _store.Set<PipelineBatch>().Where(x => x.PipelineId == b.PipelineId && x.Status == BatchStatus.Planned).OrderBy(x => x.Sequence).ToList(); var i = planned.FindIndex(x => x.Id == id) + (earlier ? -1 : 1);
        if (i < 0 || i >= planned.Count) return;
        (b.Sequence, planned[i].Sequence) = (planned[i].Sequence, b.Sequence);
        _journal.Write(LogCategory.Operator, $"Serija {b.Number}: promenjen redosled.");
    }

    private List<BulkMovement> Movements(int id) => _bulk.Of(BulkSource.Pipeline, id);
    private decimal Booked(int id) => Movements(id).Where(m => m.Status == BulkStatus.Completed).Sum(m => m.BookedL15 ?? 0);
    private BulkJob Job(PipelineBatch b) => new(BulkSource.Pipeline, b.Id, 0, b.Number, b.Direction, b.MaterialId, b.OwnerId, Math.Max(0, b.NominatedL15 - Booked(b.Id)));

    public async Task<BulkMovement> StartAsync(int id, BulkStart input, CancellationToken ct = default)
    {
        var b = _store.Get<PipelineBatch>(id);
        if (b.Status is BatchStatus.Completed or BatchStatus.Cancelled) throw TmsException.Conflict("Serija je zaključena.");
        if (_store.Set<PipelineBatch>().FirstOrDefault(x => x.Id != id && x.PipelineId == b.PipelineId && x.Status == BatchStatus.InProgress) is { } other) throw TmsException.Conflict($"Kroz cevovod je u toku serija {other.Number}; prvo je zaključite.");
        if (Movements(id).Any(m => m.Status == BulkStatus.InProgress)) throw TmsException.Conflict("Završite prijem u sadašnji rezervoar, pa nastavite u sledeći.");
        var m = await _bulk.StartAsync(Job(b), input, ct);
        b.Status = BatchStatus.InProgress;
        return m;
    }

    /// <summary>Zaključuje seriju i poredi naše merenje sa listićem prevoznika.</summary>
    public PipelineBatch Complete(int id, BatchComplete input)
    {
        var b = _store.Get<PipelineBatch>(id); var before = Audit.Copy(b);
        if (b.Status != BatchStatus.InProgress) throw TmsException.Conflict("Serija nije u toku.");
        if (Movements(id).Any(m => m.Status == BulkStatus.InProgress)) throw TmsException.Conflict("Prvo završite pretovar koji je u toku.");
        if (Booked(id) <= 0) throw TmsException.Conflict("Po seriji ništa nije proknjiženo; umesto zaključivanja je otkažite.");
        if (input.CarrierL15 is <= 0) throw new TmsException("Količina po listiću prevoznika mora biti veća od nule.");
        b.CarrierL15 = input.CarrierL15; b.CarrierTicket = input.CarrierTicket?.Trim(); b.Note = input.Note?.Trim() ?? b.Note; b.Status = BatchStatus.Completed; b.CompletedUtc = _journal.Now;
        var difference = Difference(b); var doc = _documents.BatchReport(b, Movements(id).Where(m => m.Status == BulkStatus.Completed).ToList(), difference); _documents.Print(new[] { doc });
        _records.Changed(before, b, $"Serija {b.Number} zaključena: {Booked(id):0} L15.");
        _outbound.Notify(NotificationKind.BulkCompleted, company => company is not null && company != b.OwnerId ? null : new NoticeContent($"Završena je serija {b.Number}, {_dir.Name<Pipeline>(b.PipelineId)}", new[] { $"{_dir.Name<Material>(b.MaterialId)}: {Booked(id):0} L15" },
            new { batch = b.Number, carrierBatch = b.CarrierNumber, direction = b.Direction.ToString(), material = _store.Find<Material>(b.MaterialId)?.Code, quantityL15 = Booked(id), b.CarrierL15 }, new[] { doc.Id }));
        return b;
    }
    public PipelineBatch Cancel(int id, string? reason)
    {
        var b = _store.Get<PipelineBatch>(id); Guard.Required(reason, "Razlog"); var before = Audit.Copy(b);
        if (b.Status is BatchStatus.Completed or BatchStatus.Cancelled) throw TmsException.Conflict("Serija je zaključena.");
        if (Movements(id).Any(m => m.Status is BulkStatus.InProgress or BulkStatus.Completed)) throw TmsException.Conflict("Po seriji je roba već pretovarena; zaključite je umesto otkazivanja.");
        b.Status = BatchStatus.Cancelled; b.Note = reason!.Trim(); _records.Changed(before, b, $"Serija {b.Number} otkazana. Razlog: {b.Note}");
        return b;
    }
    private Deviation Difference(PipelineBatch b) { var booked = Booked(b.Id); return DeviationCheck.Compare(b.CarrierL15 ?? 0, null, b.CarrierL15 is null || booked == 0 ? null : booked, null, _store.Find<Pipeline>(b.PipelineId)?.AllowedPercent ?? 0); }

    /// <summary>
    /// Raspored: serija počinje kada se prethodna završi, a ne pre planiranog početka. Mesto u rezervoaru se računa kroz ceo raspored,
    /// pa se vidi i da li će prethodna serija popuniti rezervoar u koji treba da stigne sledeća.
    /// </summary>
    public async Task<List<BatchView>> ScheduleAsync(int pipelineId, bool all = false, CancellationToken ct = default)
    {
        var pipe = _store.Get<Pipeline>(pipelineId); var list = new List<BatchView>(); DateTime? free = null; var added = new Dictionary<int, decimal>();
        var batches = _store.Set<PipelineBatch>().Where(b => b.PipelineId == pipelineId).ToList();
        foreach (var b in batches.Where(b => b.Status == BatchStatus.InProgress).Concat(batches.Where(b => b.Status == BatchStatus.Planned).OrderBy(b => b.Sequence)))
        {
            var moves = new List<BulkProgress>(); foreach (var m in Movements(b.Id)) moves.Add(await _bulk.ProgressAsync(m, Job(b).RemainingL15, ct));
            var start = moves.Where(m => m.Movement.Status is BulkStatus.InProgress or BulkStatus.Completed).Select(m => (DateTime?)m.Movement.StartedUtc).Min() ?? (free is { } f && f > b.PlannedUtc ? f : b.PlannedUtc);
            if (b.Status == BatchStatus.Planned && start < _journal.Now) start = _journal.Now;
            var job = Job(b); var running = moves.FirstOrDefault(m => m.Movement.Status == BulkStatus.InProgress); var left = Math.Max(0, job.RemainingL15 - (running?.MovedL15 ?? 0));
            var end = running?.FinishUtc ?? (b.Status == BatchStatus.InProgress ? _journal.Now : start).AddHours((double)(left / 1000m / pipe.RateM3h));
            var findings = new List<BulkFinding>();
            if (b.Status == BatchStatus.Planned)
            {
                if (_store.Find<Tank>(b.TankId) is not { } tank) findings.Add(new(false, "Rezervoar nije izabran."));
                else
                {
                    var before = added.GetValueOrDefault(tank.Id); findings = await _bulk.CheckTankAsync(job with { RemainingL15 = job.RemainingL15 + (b.Direction == TransactionDirection.Receipt ? before : -before) }, tank, ct);
                    added[tank.Id] = before + (b.Direction == TransactionDirection.Receipt ? job.RemainingL15 : -job.RemainingL15);
                }
                if (start > b.PlannedUtc.AddHours(1)) findings.Add(new(false, "Prethodna serija se završava posle planiranog početka."));
            }
            else if (_store.Find<Tank>(b.TankId) is { } used) added[used.Id] = b.Direction == TransactionDirection.Receipt ? left : -left;
            free = end; list.Add(View(b, start, end, findings, moves));
        }
        if (all) foreach (var b in batches.Where(b => b.Status is BatchStatus.Completed or BatchStatus.Cancelled).OrderByDescending(b => b.Id).Take(100))
        {
            var moves = Movements(b.Id).Select(m => new BulkProgress(m, m.BookedL15, null, null)).ToList();
            list.Add(View(b, moves.Count == 0 ? b.PlannedUtc : moves.Min(m => m.Movement.StartedUtc), b.CompletedUtc ?? b.PlannedUtc, new(), moves));
        }
        return list;
    }
    private BatchView View(PipelineBatch b, DateTime start, DateTime end, List<BulkFinding> findings, List<BulkProgress> moves) =>
        new(b, start, end, Booked(b.Id), moves.Where(m => m.Movement is { Interface: true, Status: BulkStatus.Completed }).Sum(m => m.Movement.BookedL15 ?? 0), Difference(b), findings, moves);
}
