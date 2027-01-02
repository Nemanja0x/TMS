using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Simulation;

/// <summary>Izmišljen portal: pamti poslato u memoriji i odgovara odmah. Oznake počinju sa PROBA-, ništa ne ide državi. Primaoca glumi čovek dugmadima za probu.</summary>
public class SimulatedDeliveryNotes : IDeliveryNoteGateway, IDeliveryNoteTrial
{
    private readonly SimulatedPlant _plant; private readonly TimeProvider _clock; private readonly object _lock = new(); private int _next;
    private readonly Dictionary<string, DeliveryRequestResult> _requests = new(); private readonly Dictionary<string, string> _xml = new(); private readonly HashSet<string> _numbers = new(); private readonly List<(bool Outgoing, DeliveryEvent Event)> _events = new();
    public SimulatedDeliveryNotes(SimulatedPlant plant, TimeProvider clock) { _plant = plant; _clock = clock; }
    public bool Simulated => true; public string? Problem => null; public void EnsureReady() { }
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
    private string Id() => $"PROBA-{Now:yyMMddHHmmss}-{++_next:0000}";

    public Task SubmitAsync(string requestId, string xml, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_requests.ContainsKey(requestId)) return Task.CompletedTask; var (root, number, code) = DeliveryNoteXml.Head(xml);
            if (root == "DespatchAdvice" && !_numbers.Add(number)) { _requests[requestId] = new(DeliveryRequestState.Failed, null, "DocumentNumberAlreadyExists", $"Broj {number} već postoji."); return Task.CompletedTask; }
            var id = Id(); _xml[id] = xml; _requests[requestId] = new(DeliveryRequestState.Done, id, null, null); if (code == 1) _numbers.Remove(number);
            _plant.Log("eOtpremnica", $"Simulacija: primljena poruka {root} za {number}"); return Task.CompletedTask;
        }
    }
    public Task<DeliveryRequestResult?> ResultAsync(string requestId, DateOnly day, CancellationToken ct = default) { lock (_lock) return Task.FromResult(_requests.GetValueOrDefault(requestId)); }
    public Task<List<DeliveryEvent>> EventsAsync(bool outgoing, DateOnly day, CancellationToken ct = default) { lock (_lock) return Task.FromResult(_events.Where(e => e.Outgoing == outgoing).Select(e => e.Event).TakeLast(200).ToList()); }
    public Task<string> XmlAsync(bool outgoing, bool receipt, string documentId, CancellationToken ct = default) { lock (_lock) return Task.FromResult(_xml.GetValueOrDefault(documentId) ?? throw new TmsException("Dokument ne postoji u simulaciji.", 404)); }
    public Task<byte[]?> ViewAsync(string documentId, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);

    public void Confirm(DeliveryNote n) { lock (_lock) _events.Add((true, new(Id(), DeliveryEventKind.Confirmed, Now, n.OfficialId, n.Number, null, null, false))); }
    public void Receipt(DeliveryNote n, List<DeliveryNoteLine> lines)
    {
        lock (_lock)
        {
            if (n.Status == DeliveryNoteStatus.Sent) _events.Add((true, new(Id(), DeliveryEventKind.Confirmed, Now, n.OfficialId, n.Number, null, null, false)));
            var copy = new DeliveryNote { Number = n.Number, Direction = TransactionDirection.Receipt, Sender = n.Sender.Copy(), Receiver = n.Receiver.Copy(), Carrier = n.Carrier?.Copy(), From = n.From.Copy(), To = n.To.Copy(), Transport = n.Transport, Vehicle = n.Vehicle, IssuedOn = n.IssuedOn, Lines = lines };
            var id = Id(); var number = $"PROBA-PR-{n.Number}"; _xml[id] = DeliveryNoteXml.ReceiptOf(copy, number, DateOnly.FromDateTime(Now), _clock.GetUtcNow(), "Proba"); _events.Add((true, new(Id(), DeliveryEventKind.ReceiptCreated, Now, n.OfficialId, n.Number, id, number, false)));
        }
    }
    public void Incoming(DeliveryNote n) { lock (_lock) { var id = Id(); _xml[id] = DeliveryNoteXml.Note(n, DateOnly.FromDateTime(Now), _clock.GetUtcNow(), _clock.GetUtcNow().AddHours(4)); _events.Add((false, new(Id(), DeliveryEventKind.Created, Now, id, n.Number, null, null, false))); } }
}
