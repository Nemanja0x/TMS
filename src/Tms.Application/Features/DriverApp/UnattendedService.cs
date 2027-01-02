using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public record UnattendedState(UnattendedPlan Plan, DateTime EndUtc, DateTime StopUtc, bool Stopping);
public class UnattendedClock { public DateTime? NextUtc { get; set; } }

/// <summary>
/// Da li nalog sme dalje kada na terminalu nema operatera. Red čekanja i odobravanje utovara pitaju ovaj servis; on ništa ne pokreće i ništa ne gasi.
/// Dok nijedan plan nije uključen, ne menja ništa.
/// </summary>
public class UnattendedService
{
    public const string Prefix = "Rad bez posade: ";
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly TerminalService _terminal; private readonly Records _records; private readonly Directory _dir;
    public UnattendedService(ITmsStore store, Journal journal, TerminalService terminal, Records records, Directory dir) { _store = store; _journal = journal; _terminal = terminal; _records = records; _dir = dir; }

    private (UnattendedPlan Plan, UnattendedWindow Window, DateTime Local)? Now()
    {
        var plans = _store.Set<UnattendedPlan>().Where(p => p.Active).OrderBy(p => p.Id).ToList(); if (plans.Count == 0) return null;
        var now = _journal.Now; var local = _terminal.ToLocal(now);
        foreach (var p in plans) if (!(p.CrewUntilUtc > now) && UnattendedRules.Window(p, local) is { } w) return (p, w, local);
        return null;
    }
    public UnattendedState? Current() => Now() is var (p, w, local) ? new(p, _terminal.ToUtc(w.EndLocal), _terminal.ToUtc(w.StopLocal), p.StoppedUtc is not null || local >= w.StopLocal) : null;

    /// <summary>Zašto nalog sada ne sme dalje; null kada sme ili kada je posada na terminalu.</summary>
    public string? Refusal(Shipment s)
    {
        if (Now() is not var (p, w, local)) return null;
        var check = _store.Set<TruckCheck>().Where(c => c.ShipmentId == s.Id).OrderByDescending(c => c.Id).FirstOrDefault(); var version = _store.Set<DriverAppSettings>().OrderBy(x => x.Id).FirstOrDefault()?.SafetyVersion ?? 0;
        var facts = new UnattendedFacts(s.Originals().Select(x => (x.ProductId, _dir.Name<Product>(x.ProductId))).Distinct().ToList(), s.CarrierId, _dir.Name<Company>(s.CarrierId), s.Originals().Sum(x => x.OrderedQuantity),
            _store.Set<Appointment>().Any(a => a.ShipmentId == s.Id && a.Status != AppointmentStatus.Cancelled), _store.Find<Person>(s.DriverId)?.HasPin == true,
            version > 0 && _store.Set<SafetyAcknowledgement>().Any(a => a.ShipmentId == s.Id && a.SafetyVersion == version && a.DriverId == s.DriverId),
            check is { Items.Count: > 0 } && check.Items.All(i => i.Answer is CheckAnswer.Yes or CheckAnswer.NotApplicable));
        return UnattendedRules.Refusal(p, w, local, facts);
    }
    public void Ensure(Shipment s) { if (Refusal(s) is { } reason) throw TmsException.Conflict(reason); }

    // ---------- Podešavanje ----------
    public UnattendedPlan Save(UnattendedPlan p)
    {
        Guard.Required(p.Name, "Naziv");
        if (p.StartMinute is < 0 or >= 1440 || p.EndMinute is < 0 or > 1440 || p.StartMinute == p.EndMinute) throw new TmsException("Početak i kraj rada bez posade nisu ispravni.");
        if (p.StopBeforeEndMinutes < 0 || p.EscalateAfterMinutes < 1 || p.StuckMinutes < 1 || p.MaxQuantityL15 < 0) throw new TmsException("Minuti i najveća količina moraju biti pozitivni brojevi.");
        if (p.Active)
        {
            if (p.Days.Count == 0) throw new TmsException("Izaberite dane za rad bez posade.");
            if (p.ProductIds.Count == 0 || p.CarrierIds.Count == 0) throw new TmsException("Izaberite dozvoljene proizvode i prevoznike za rad bez posade.");
            if (p.MaxQuantityL15 <= 0) throw new TmsException("Upišite najveću količinu po nalogu za rad bez posade.");
            if (string.IsNullOrWhiteSpace(p.DutyName) || string.IsNullOrWhiteSpace(p.DutyPhone)) throw new TmsException("Rad bez posade se ne može uključiti bez dežurne osobe i njenog telefona.");
            if (p.RequireSafety && (_store.Set<DriverAppSettings>().OrderBy(x => x.Id).FirstOrDefault()?.SafetyVersion ?? 0) == 0) throw new TmsException("Prvo unesite bezbednosno obaveštenje, jer ga plan traži.");
        }
        if (_store.Find<UnattendedPlan>(p.Id) is { } old) { p.StoppedUtc = old.StoppedUtc; p.StopReason = old.StopReason; p.CrewUntilUtc = old.CrewUntilUtc; }
        return _records.Save(p);
    }
    public UnattendedPlan Stop(int id, int version, string? reason)
    {
        Guard.Required(reason, "Razlog"); var p = _store.Get<UnattendedPlan>(id); Concurrency.Check(p, version);
        p.StoppedUtc = _journal.Now; p.StopReason = reason!.Trim();
        _journal.Write(LogCategory.Override, $"Rad bez posade '{p.Name}': nova odobravanja su obustavljena. Razlog: {p.StopReason}");
        return p;
    }
    public UnattendedPlan Resume(int id, int version)
    {
        var p = _store.Get<UnattendedPlan>(id); Concurrency.Check(p, version); p.StoppedUtc = null; p.StopReason = null;
        _journal.Write(LogCategory.Override, $"Rad bez posade '{p.Name}': nova odobravanja su ponovo dozvoljena.");
        return p;
    }
    /// <summary>Operater je na terminalu: do isteka pravila za rad bez posade ne važe. 0 minuta vraća rad bez posade.</summary>
    public UnattendedPlan Crew(int id, int version, int minutes)
    {
        if (minutes is < 0 or > 1440) throw new TmsException("Prisustvo posade se upisuje za najviše 24 sata.");
        var p = _store.Get<UnattendedPlan>(id); Concurrency.Check(p, version); p.CrewUntilUtc = minutes == 0 ? null : _journal.Now.AddMinutes(minutes);
        if (minutes == 0) _journal.Write(LogCategory.Override, $"Plan '{p.Name}': posada je napustila terminal, važe pravila za rad bez posade.");
        else _journal.Write(LogCategory.Override, $"Plan '{p.Name}': posada je na terminalu narednih {minutes} min.");
        return p;
    }
    public UnattendedAlert Take(int id, int version)
    {
        var a = _store.Get<UnattendedAlert>(id); Concurrency.Check(a, version); if (a.TakenUtc is not null) throw TmsException.Conflict("Upozorenje je već preuzeto.");
        a.TakenUtc = _journal.Now; a.TakenBy = _journal.Operator; _journal.Write(LogCategory.Operator, $"Preuzeto upozorenje: {a.Text}", a.ShipmentId);
        return a;
    }
    public List<UnattendedAlert> Alerts() => _store.Set<UnattendedAlert>().OrderByDescending(a => a.Id).Take(100).ToList();
    public static string Clock(int minute) => $"{minute / 60:00}:{(minute % 60).ToString("00", CultureInfo.InvariantCulture)}";
}

/// <summary>Takt za rad bez posade: pronalazi šta je zapelo, javlja dežurnom, prosleđuje dalje i nastavlja red kada period prođe.</summary>
public class UnattendedWatch
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly UnattendedService _unattended; private readonly QueueService _queue; private readonly OutboundService _outbound; private readonly Directory _dir; private readonly UnattendedClock _clock;
    public UnattendedWatch(ITmsStore store, Journal journal, UnattendedService unattended, QueueService queue, OutboundService outbound, Directory dir, UnattendedClock clock) { _store = store; _journal = journal; _unattended = unattended; _queue = queue; _outbound = outbound; _dir = dir; _clock = clock; }

    public async Task TickAsync(CancellationToken ct = default)
    {
        var now = _journal.Now; if (now < (_clock.NextUtc ?? now)) return;
        _clock.NextUtc = now.AddMinutes(1);
        foreach (var old in _store.Set<DriverLink>().Where(l => l.ExpiresUtc < now.AddDays(-90)).ToList()) _store.Remove(old);
        if (!_store.Set<UnattendedPlan>().Any()) return;
        var open = _queue.Open();
        if (_unattended.Current() is { } state)
        {
            foreach (var e in open)
            {
                var s = _store.Get<Shipment>(e.ShipmentId); var vehicle = _dir.Registration(s);
                if (e.Status == QueueStatus.Waiting) { if (_unattended.Refusal(s) is not null) Raise(state.Plan, "refused", s.Id, $"Vozilo {vehicle} čeka, a bez posade ne sme dalje."); }
                else if (s.Status == ShipmentStatus.Error) Raise(state.Plan, "error", s.Id, $"Vozilo {vehicle}: utovar je stao zbog greške na nalogu {s.Number}.");
                else if (e.Status is QueueStatus.Entered or QueueStatus.AtBay or QueueStatus.Loading && e.CalledUtc is { } called && now - called > TimeSpan.FromMinutes(state.Plan.StuckMinutes)) Raise(state.Plan, "stuck", s.Id, $"Vozilo {vehicle} je na terminalu duže od {state.Plan.StuckMinutes} min, a utovar nije završen.");
            }
        }
        // Nepreuzeto upozorenje ide dalje i kada se period u međuvremenu završi.
        foreach (var a in _store.Set<UnattendedAlert>().Where(a => a.TakenUtc == null && a.EscalatedUtc == null).ToList())
        {
            if (_store.Find<UnattendedPlan>(a.PlanId) is not { } plan || now - a.RaisedUtc < TimeSpan.FromMinutes(plan.EscalateAfterMinutes)) continue;
            a.EscalatedUtc = now; _journal.Write(LogCategory.Workflow, $"Upozorenje nije preuzeto za {plan.EscalateAfterMinutes} min i prosleđeno je dalje: {a.Text}", a.ShipmentId);
            Send("Nepreuzeto upozorenje sa terminala bez posade", a, plan.EscalationName ?? plan.DutyName, plan.EscalationPhone ?? plan.DutyPhone);
        }
        // Kada period prođe ili se obustava skine, vozilo ne treba da čeka sledeći događaj u redu.
        if (open.Any(e => e.Status == QueueStatus.Waiting && e.WaitingReason?.StartsWith(UnattendedService.Prefix, StringComparison.Ordinal) == true && _unattended.Refusal(_store.Get<Shipment>(e.ShipmentId)) is null)) await _queue.DispatchAsync(ct);
    }
    private void Raise(UnattendedPlan plan, string code, int shipmentId, string text)
    {
        if (_store.Set<UnattendedAlert>().Any(a => a.ShipmentId == shipmentId && a.Code == code && a.PlanId == plan.Id)) return;
        var alert = _store.Add(new UnattendedAlert { PlanId = plan.Id, ShipmentId = shipmentId, Code = code, Text = text, RaisedUtc = _journal.Now });
        _journal.Write(LogCategory.Workflow, $"Upozorenje za dežurnog: {text}", shipmentId);
        Send("Upozorenje sa terminala bez posade", alert, plan.DutyName, plan.DutyPhone);
    }
    // Ide kroz ista pravila obaveštavanja kao rokovi: ko je na spisku, dobija mejl ili webhook. Servis ne zove telefonom.
    private void Send(string subject, UnattendedAlert a, string name, string phone) => _outbound.Internal(NotificationKind.DeadlineDue, subject, new[] { a.Text, $"Zove se: {name}, {phone}" }, new { code = a.Code, a.ShipmentId, a.RaisedUtc }, $"unattended-{a.Id}-{(a.EscalatedUtc is null ? 1 : 2)}");
}
