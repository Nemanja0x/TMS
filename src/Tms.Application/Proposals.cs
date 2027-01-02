using System.Globalization;
using System.Text.Json;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record QueueStep(int EntryId, int QueueNumber, string Vehicle, int WasPosition, int Position, int BeforeMinutes, int AfterMinutes);

/// <summary>
/// Predlozi koji čekaju čoveka. Prihvatanje ide kroz postojeće servise i traži isto pravo kao ručni unos, pa predlog ne može
/// da zaobiđe nijednu proveru. Čovek pre prihvatanja može da ispravi svako polje.
/// </summary>
public class ProposalService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IOperatorContext _op; private readonly Directory _dir; private readonly OrderService _orders; private readonly ContinuityService _continuity; private readonly QualityService _quality;
    private readonly CredentialService _credentials; private readonly MasterDataService _master; private readonly QueueService _queue; private readonly BalanceService _balance; private readonly AttachmentService _attachments; private readonly EquipmentService _equipment; private readonly ImportService _import;
    public ProposalService(ITmsStore store, Journal journal, IOperatorContext op, Directory dir, OrderService orders, ContinuityService continuity, QualityService quality, CredentialService credentials, MasterDataService master, QueueService queue, BalanceService balance, AttachmentService attachments, EquipmentService equipment, ImportService import)
    { _store = store; _journal = journal; _op = op; _dir = dir; _orders = orders; _continuity = continuity; _quality = quality; _credentials = credentials; _master = master; _queue = queue; _balance = balance; _attachments = attachments; _equipment = equipment; _import = import; }

    /// <summary>Pravo koje traži ista radnja na svom ekranu.</summary>
    public static string[] Needs(AiProposalKind kind) => kind switch
    {
        AiProposalKind.Order => new[] { Permissions.OrdersEdit }, AiProposalKind.LateEntry => new[] { Permissions.ManualTransaction }, AiProposalKind.QualityTest => new[] { Permissions.QualityManage },
        AiProposalKind.Credential => new[] { Permissions.ComplianceManage, Permissions.MasterEdit }, AiProposalKind.BlockUnit or AiProposalKind.SetupImport => new[] { Permissions.MasterEdit }, AiProposalKind.QueueOrder => new[] { Permissions.QueueManage },
        AiProposalKind.LossReview => new[] { Permissions.StockManage }, AiProposalKind.DevicePoints => new[] { Permissions.EquipmentManage }, _ => new[] { Permissions.Assistant }
    };
    public bool May(AiProposalKind kind) => Needs(kind).Any(_op.Has);
    private bool Visible(AiProposal p) => May(p.Kind) && p.Kind != AiProposalKind.Note || _store.Find<AiTask>(p.TaskId) is { } t && t.UserId == _op.UserId && t.RequestedBy == _journal.Operator;
    public AiProposal Get(int id) => _store.Find<AiProposal>(id) is { } p && Visible(p) ? p : throw TmsException.NotFound("Predlog");
    public List<AiProposal> List(AiProposalStatus? status, int? taskId, int take = 100) => _store.Set<AiProposal>().Where(p => (status == null || p.Status == status) && (taskId == null || p.TaskId == taskId)).OrderByDescending(p => p.Id).Take(1000).ToList().Where(Visible).Take(Math.Clamp(take, 1, 500)).ToList();
    public AiFile File(int proposalId) => _store.Find<AiFile>(_store.Find<AiTask>(Get(proposalId).TaskId)?.FileId) ?? throw TmsException.NotFound("Fajl");

    public async Task<AiProposal> AcceptAsync(int id, JsonElement? payload, CancellationToken ct = default)
    {
        var p = Get(id); if (p.Status != AiProposalStatus.Open) throw TmsException.Conflict("O ovom predlogu je već odlučeno ili je istekao.");
        if (!May(p.Kind)) throw new TmsException($"Nemate pravo za ovu radnju: {Permissions.All.First(x => x.Key == Needs(p.Kind)[0]).Description}.", 403);
        var json = payload is { ValueKind: JsonValueKind.Object } given ? given.GetRawText() : p.Payload; var (type, result, final) = await RunAsync(p, json, ct);
        p.Edited = !Same(p.Payload, final); p.Payload = final; p.Status = AiProposalStatus.Accepted; p.DecidedBy = _journal.Operator; p.DecidedUtc = _journal.Now; p.ResultType = type; p.ResultId = result;
        _journal.Write(LogCategory.Operator, $"Prihvaćen predlog pomoćnika #{p.Id}: {p.Title}.");
        return p;
    }
    public AiProposal Reject(int id, string? note)
    {
        var p = Get(id); if (p.Status != AiProposalStatus.Open) throw TmsException.Conflict("O ovom predlogu je već odlučeno ili je istekao.");
        p.Status = AiProposalStatus.Rejected; p.DecidedBy = _journal.Operator; p.DecidedUtc = _journal.Now; p.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        _journal.Write(LogCategory.Operator, $"Odbijen predlog pomoćnika #{p.Id}: {p.Title}."); return p;
    }

    private async Task<(string? Type, int? Id, string Payload)> RunAsync(AiProposal p, string json, CancellationToken ct)
    {
        T Read<T>() { try { return JsonSerializer.Deserialize<T>(json, AssistantService.Json) ?? throw new JsonException(); } catch (JsonException) { throw new TmsException("Polja predloga nisu ispravna."); } }
        string Text(object o) => JsonSerializer.Serialize(o, o.GetType(), AssistantService.Json);
        switch (p.Kind)
        {
            case AiProposalKind.Order:
                // Samo polja koja predlog nosi: ostala (stanje, realizovano, cena) se ne primaju preko njega.
                var o = Read<Order>(); var order = new Order { Type = o.Type, PartnerId = o.PartnerId, ReceiverId = o.ReceiverId, StockOwnerId = o.StockOwnerId, ProductId = o.ProductId, MaterialId = o.MaterialId, Quantity = o.Quantity, Uom = "L15", ExternalId = o.ExternalId, DeliveryAddress = o.DeliveryAddress, Note = o.Note, ValidFrom = o.ValidFrom, ValidTo = o.ValidTo };
                var payload = Text(order); return (nameof(Order), _orders.Save(order).Id, payload);
            case AiProposalKind.LateEntry: var late = Read<LateInput>(); var entry = await _continuity.EnterAsync(late, ct); Attach(p, nameof(Shipment), late.ShipmentId, AttachmentKind.Other); return (nameof(Shipment), entry.ShipmentId, Text(late));
            case AiProposalKind.QualityTest: var q = Read<QualityTestInput>(); var test = _quality.SaveTest(0, q); Attach(p, nameof(QualityTest), test.Id, AttachmentKind.QualityCertificate); return (nameof(QualityTest), test.Id, Text(q));
            case AiProposalKind.Credential: var c = Read<Credential>(); c.Id = 0; c.Version = 0; c.Revoked = false; var text = Text(c); var saved = _credentials.Save(c); Attach(p, nameof(Credential), saved.Id, AttachmentKind.Other); return (nameof(Credential), saved.Id, text);
            case AiProposalKind.Note: var n = Read<NotePayload>(); Guard.Required(n.Text, "Tekst"); if (n.Text.Length > 2000) throw new TmsException("Zapis može imati najviše 2000 znakova."); _journal.Write(LogCategory.Operator, n.Text.Trim()); return (null, null, Text(n));
            case AiProposalKind.BlockUnit: var b = Read<BlockPayload>(); Guard.Required(b.Reason, "Razlog"); _master.SetBlocked(b.UnitId, true, b.Reason.Trim()); return (nameof(TransportUnit), b.UnitId, Text(b));
            case AiProposalKind.QueueOrder: var order2 = Read<QueuePayload>(); await _queue.ReorderAsync(order2.EntryIds, ct); return (null, null, Text(order2));
            case AiProposalKind.SetupImport: var list = Read<SetupListPayload>(); _import.Apply(list, true); return (null, null, Text(list));
            case AiProposalKind.DevicePoints: var d = Read<PointsPayload>(); return (nameof(Equipment), _equipment.ApplyPoints(d), Text(d));
            default: var l = Read<LossPayload>(); _balance.Review(l.BalanceId, l.Cause, l.Note); return (nameof(DailyBalance), l.BalanceId, Text(l));
        }
    }
    private void Attach(AiProposal p, string type, int id, AttachmentKind kind) { if (_store.Find<AiFile>(_store.Find<AiTask>(p.TaskId)?.FileId) is { } f) _attachments.Add(type, id, kind, false, f.FileName, f.Data); }
    private static bool Same(string a, string b) { using var x = JsonDocument.Parse(a); using var y = JsonDocument.Parse(b); return JsonElement.DeepEquals(x.RootElement, y.RootElement); }

    /// <summary>Koliko je predloga prihvaćeno bez izmene, ispravljeno i odbijeno; po tome se vidi kome zadatku se može verovati.</summary>
    public List<AiAccuracy> Accuracy(int days = 90)
    {
        var since = _journal.Now.AddDays(-Math.Clamp(days, 1, 3660));
        return _store.Set<AiProposal>().Where(p => p.DecidedUtc >= since).Select(p => new { p.Kind, p.ByRules, p.Status, p.Edited }).ToList().GroupBy(p => (p.Kind, p.ByRules)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.ByRules)
            .Select(g => new AiAccuracy(g.Key.Kind, g.Key.ByRules, g.Count(x => x.Status == AiProposalStatus.Accepted && !x.Edited), g.Count(x => x.Status == AiProposalStatus.Accepted && x.Edited), g.Count(x => x.Status == AiProposalStatus.Rejected))).ToList();
    }

    // ---------- Redosled poziva ----------
    public const decimal DefaultFlowLpm = 2000m; public const double FixedMinutes = 12;
    private (QueuePlan? Plan, List<QueueEntry> Waiting) PlanQueue()
    {
        var open = _queue.Open(); var waiting = open.Where(e => e.Status == QueueStatus.Waiting).OrderBy(e => e.Rank).ToList(); var now = _journal.Now; var arms = _store.Set<Arm>().ToList(); var flow = Flow();
        var due = _store.Set<Appointment>().Where(a => a.Status == AppointmentStatus.Arrived && a.ShipmentId != null && a.StartUtc <= now && a.EndUtc >= now.AddHours(-12)).Select(a => a.ShipmentId!.Value).ToList().ToHashSet();
        double Minutes(Shipment s) => FixedMinutes + (double)(s.Loadable().Where(x => x.Status != SegmentStatus.Done).Sum(x => Math.Max(0, x.OrderedQuantity - x.LoadedQuantity)) / flow);
        var bays = _store.Set<Bay>().Where(b => b.QueueEnabled && b.Kind == BayKind.TruckLoading).OrderBy(b => b.Id).ToList(); var busy = new List<QueueBay>();
        foreach (var bay in bays)
        {
            var there = open.Where(e => e.BayId == bay.Id && !e.SlotReleased && e.Status != QueueStatus.Waiting).Select(e => Math.Max(3, (_store.Find<Shipment>(e.ShipmentId) is { } s ? Minutes(s) : FixedMinutes) - (e.Status >= QueueStatus.AtBay && e.CalledUtc is { } c ? Math.Min(FixedMinutes, (now - c).TotalMinutes) : 0))).ToList();
            busy.Add(new QueueBay(bay.Id, there.Concat(Enumerable.Repeat(0d, Math.Max(0, bay.MaxVehicles - there.Count))).ToList()));
        }
        var jobs = waiting.Select(e =>
        {
            var s = _store.Get<Shipment>(e.ShipmentId); var (top, bottom) = _queue.FillOptions(s);
            var can = bays.Where(b => QueueAllocator.Choose(s, new[] { new BayLoad(new Bay { Id = b.Id, Name = b.Name, Kind = b.Kind, QueueEnabled = true, MaxVehicles = int.MaxValue }, arms.Where(a => a.BayId == b.Id).ToList(), 0, 0) }, top, bottom, out _) is not null).Select(b => b.Id).ToList();
            return new QueueJob(e.Id, e.Priority, (now - e.EnteredUtc).TotalMinutes, Minutes(s), due.Contains(s.Id), can);
        }).ToList();
        return (QueuePlanner.Plan(jobs, busy), waiting);
    }
    /// <summary>Stvaran protok iz poslednjih točenja; dok ih nema dovoljno, uzima se uobičajen.</summary>
    private decimal Flow()
    {
        var rates = _store.Set<Transaction>().Where(t => !t.Manual && !t.Reversed && t.Direction == TransactionDirection.Dispatch).OrderByDescending(t => t.Id).Take(200).Select(t => new { t.NetVolumeL15, t.StartedUtc, t.EndedUtc }).ToList()
            .Where(t => (t.EndedUtc - t.StartedUtc).TotalMinutes >= 1).Select(t => t.NetVolumeL15 / (decimal)(t.EndedUtc - t.StartedUtc).TotalMinutes).OrderBy(x => x).ToList();
        return rates.Count < 20 ? DefaultFlowLpm : Math.Clamp(rates[rates.Count / 2], 300m, 6000m);
    }

    /// <summary>Predlog boljeg redosleda, po pravilima: objašnjenje su same brojke. Prazno kada sadašnji red ne treba dirati.</summary>
    public (AiProposal? Proposal, List<QueueStep> Steps) ProposeQueue()
    {
        var (plan, waiting) = PlanQueue(); foreach (var old in _store.Set<AiProposal>().Where(p => p.Kind == AiProposalKind.QueueOrder && p.Status == AiProposalStatus.Open).ToList()) old.Status = AiProposalStatus.Expired;
        if (plan is null) return (null, new());
        // Vozila kojima nijedno ostrvo ne odgovara ostaju na kraju, istim redom.
        var ids = plan.Order.Concat(waiting.Select(e => e.Id).Where(i => !plan.Order.Contains(i))).ToList(); var steps = Steps(ids, waiting, plan);
        var moved = steps.Where(s => s.Position < s.WasPosition).OrderByDescending(s => s.BeforeMinutes - s.AfterMinutes).FirstOrDefault();
        var reason = $"Ukupno čekanje je kraće oko {plan.Saved:0} min, a nijedno vozilo ne čeka više od {Math.Ceiling(Math.Max(0, plan.LongestDelay)):0} min duže.";
        var p = _store.Add(new AiProposal { Kind = AiProposalKind.QueueOrder, Title = "Redosled poziva", Reason = reason, Payload = JsonSerializer.Serialize(new QueuePayload(ids), AssistantService.Json), ByRules = true, CreatedUtc = _journal.Now, Findings = moved is null ? new() : new() { $"Vozilo {moved.Vehicle} može ranije: sa mesta {moved.WasPosition} na mesto {moved.Position}." } });
        return (p, steps);
    }
    private List<QueueStep> Steps(List<int> ids, List<QueueEntry> waiting, QueuePlan plan) => ids.Select((id, i) =>
    {
        var e = waiting.First(w => w.Id == id); return new QueueStep(id, e.QueueNumber, _store.Find<Shipment>(e.ShipmentId) is { } s ? _dir.Registration(s) : "-", waiting.IndexOf(e) + 1, i + 1, (int)Math.Round(plan.Before.GetValueOrDefault(id)), (int)Math.Round(plan.After.GetValueOrDefault(id)));
    }).ToList();
}
