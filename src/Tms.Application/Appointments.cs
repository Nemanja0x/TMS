using Tms.Domain;

namespace Tms.Application;

public record Slot(int ScheduleId, string Schedule, DateTime StartUtc, DateTime EndUtc, int Capacity, int Booked, bool Open);
public record AppointmentView(int Id, string Number, DateTime StartUtc, DateTime EndUtc, AppointmentStatus Status, int CarrierId, string Carrier, int? VehicleId, string? Registration, int? ShipmentId, string? ShipmentNumber, DateTime? ArrivedUtc, string? Note);
/// <param name="Reason">Zašto baš taj termin.</param>
public record SlotSuggestion(int ShipmentId, string ShipmentNumber, string Registration, string Carrier, int CarrierId, int? VehicleId, int ScheduleId, DateTime StartUtc, DateTime EndUtc, int Booked, int Capacity, string Reason, string? Problem);
public record BookRequest(int ScheduleId, DateTime StartUtc, int CarrierId, int? VehicleId, int? ShipmentId, string? Note);

/// <summary>Zakazivanje termina: prevoznik bira slobodan termin, vozilo se u čekaonici prijavljuje u svoje vreme.</summary>
public class AppointmentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal;
    public AppointmentService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal) { _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; }

    public SlotSchedule Save(SlotSchedule s)
    {
        Guard.Required(s.Name, "Naziv");
        s.Days = s.Days.Distinct().OrderBy(d => ((int)d + 6) % 7).ToList();
        if (s.Days.Count == 0) throw new TmsException("Raspored mora važiti bar jedan dan u nedelji.");
        if (s.StartMinute < 0 || s.EndMinute > 24 * 60 || s.EndMinute <= s.StartMinute) throw new TmsException("Radno vreme nije ispravno.");
        if (s.SlotMinutes < 5 || s.SlotMinutes > s.EndMinute - s.StartMinute) throw new TmsException("Dužina termina mora biti bar 5 minuta i stati u radno vreme.");
        if (s.Capacity < 1) throw new TmsException("Broj vozila po terminu mora biti bar 1.");
        if (s.Id == 0) { _store.Add(s); _audit.Created(s); return s; }
        var old = _store.Get<SlotSchedule>(s.Id); Concurrency.Check(old, s.Version);
        var changes = Audit.Diff(old, s);
        _store.Update(s);
        var saved = _store.Get<SlotSchedule>(s.Id); _audit.Updated(saved, changes);
        return saved;
    }
    public void DeleteSchedule(int id)
    {
        var s = _store.Get<SlotSchedule>(id); var now = _journal.Now;
        if (_store.Set<Appointment>().Any(a => a.ScheduleId == id && a.Status == AppointmentStatus.Booked && a.EndUtc > now)) throw TmsException.Conflict("Po ovom rasporedu ima zakazanih termina; prvo ih otkažite ili isključite raspored.");
        _audit.Deleted(s); _store.Remove(s);
    }

    /// <summary>Svi termini zadatog dana (po satu terminala) sa brojem zauzetih mesta.</summary>
    public List<Slot> Slots(DateOnly day)
    {
        var zone = _terminal.Zone; var date = day.ToDateTime(TimeOnly.MinValue);
        var slots = new List<Slot>();
        foreach (var s in _store.Set<SlotSchedule>().Where(x => x.Active).OrderBy(x => x.Id).ToList().Where(x => x.Days.Contains(day.DayOfWeek)))
            for (var m = s.StartMinute; m + s.SlotMinutes <= s.EndMinute; m += s.SlotMinutes)
            {
                var local = date.AddMinutes(m);
                if (zone.IsInvalidTime(local)) continue;            // čas koji tog dana ne postoji (prelazak na letnje vreme)
                var start = TerminalService.ToUtc(local, zone);
                slots.Add(new Slot(s.Id, s.Name, start, start.AddMinutes(s.SlotMinutes), s.Capacity, 0, false));
            }
        if (slots.Count == 0) return slots;
        var from = slots.Min(x => x.StartUtc); var to = slots.Max(x => x.EndUtc); var now = _journal.Now;
        var taken = _store.Set<Appointment>().Where(a => a.Status != AppointmentStatus.Cancelled && a.StartUtc >= from && a.StartUtc < to).ToList().GroupBy(a => (a.ScheduleId, a.StartUtc)).ToDictionary(g => g.Key, g => g.Count());
        return slots.Select(x => { var n = taken.GetValueOrDefault((x.ScheduleId, x.StartUtc)); return x with { Booked = n, Open = n < x.Capacity && x.EndUtc > now }; }).OrderBy(x => x.StartUtc).ThenBy(x => x.ScheduleId).ToList();
    }

    public Appointment Book(BookRequest r)
    {
        if (_store.Find<Company>(r.CarrierId) is not { } carrier || !carrier.Types.HasFlag(CompanyType.Carrier)) throw new TmsException("Polje 'Prevoznik' je obavezno.");
        if (_store.Find<Vehicle>(r.VehicleId) is { } vehicle && vehicle.CarrierId != carrier.Id) throw new TmsException("Vozilo ne pripada izabranom prevozniku.");
        var start = DateTime.SpecifyKind(r.StartUtc, DateTimeKind.Utc);
        var slot = Slots(DateOnly.FromDateTime(_terminal.ToLocal(start))).FirstOrDefault(x => x.ScheduleId == r.ScheduleId && x.StartUtc == start) ?? throw new TmsException("Izabrani termin ne postoji u rasporedu.");
        if (!slot.Open) throw TmsException.Conflict(slot.Booked >= slot.Capacity ? "Termin je popunjen; izaberite drugi." : "Termin je prošao; izaberite drugi.");
        var vehicleId = r.VehicleId;
        if (r.ShipmentId is { } sid)
        {
            var s = _store.Get<Shipment>(sid);
            if (s.Type is not (ShipmentType.TruckLoading or ShipmentType.TruckReceipt)) throw new TmsException("Termin se zakazuje za naloge autocisterni.");
            if (s.Status is not (ShipmentStatus.Created or ShipmentStatus.PartiallyLoaded)) throw TmsException.Conflict("Nalog je već utovaren ili poništen.");
            if (s.CarrierId != carrier.Id) throw new TmsException("Nalog ne pripada izabranom prevozniku.");
            if (Upcoming().Any(a => a.ShipmentId == sid)) throw TmsException.Conflict("Nalog već ima zakazan termin.");
            vehicleId ??= s.VehicleId;
        }
        if (vehicleId is not null && Upcoming().Any(a => a.VehicleId == vehicleId && a.StartUtc < slot.EndUtc && a.EndUtc > slot.StartUtc)) throw TmsException.Conflict("Vozilo u to vreme već ima zakazan termin.");
        var number = (_store.Set<Appointment>().OrderByDescending(a => a.Id).Select(a => (int?)a.Id).FirstOrDefault() ?? 0) + 1;
        var ap = _store.Add(new Appointment { Number = $"T-{number:000000}", ScheduleId = slot.ScheduleId, StartUtc = slot.StartUtc, EndUtc = slot.EndUtc, CarrierId = carrier.Id, VehicleId = vehicleId, ShipmentId = r.ShipmentId, Note = r.Note });
        _audit.Created(ap);
        _journal.Write(LogCategory.Operator, $"Zakazan termin {ap.Number} za prevoznika {carrier.Name}.", r.ShipmentId);
        return ap;
    }
    /// <summary>
    /// Predlog termina za naloge koji ga nemaju: najbliži planiranom vremenu sa naloga, a bez njega najslobodniji termin prvog dana kada ga ima.
    /// Samo predlaže; zakazuje čovek, kroz iste provere. Predlozi se međusobno ne sudaraju.
    /// </summary>
    public List<SlotSuggestion> Suggest(Func<Shipment, string?> problem, int take = 20)
    {
        var now = _journal.Now; var upcoming = Upcoming(); var has = upcoming.Where(a => a.ShipmentId is not null).Select(a => a.ShipmentId!.Value).ToHashSet(); var days = new Dictionary<DateOnly, List<Slot>>(); var extra = new Dictionary<(int, DateTime), int>(); var result = new List<SlotSuggestion>();
        var inQueue = _store.Set<QueueEntry>().Where(q => q.Status != QueueStatus.Completed && q.Status != QueueStatus.Removed && q.Status != QueueStatus.TimedOut).Select(q => q.ShipmentId).ToList().ToHashSet(); var held = upcoming.Where(a => a.VehicleId is not null).Select(a => (Vehicle: a.VehicleId!.Value, a.StartUtc, a.EndUtc)).ToList();
        List<Slot> Day(DateOnly d) => days.TryGetValue(d, out var s) ? s : days[d] = Slots(d);
        var open = _store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.TruckReceipt) && s.Status == ShipmentStatus.Created && s.CarrierId != null).OrderByDescending(s => s.Id).Take(500).ToList();
        foreach (var s in open.Where(s => !has.Contains(s.Id) && !inQueue.Contains(s.Id) && (s.ValidTo is null || s.ValidTo > now)).OrderBy(s => s.PlannedStart ?? s.ValidTo ?? DateTime.MaxValue).ThenBy(s => s.Id))
        {
            if (result.Count >= take) break;
            var from = new[] { now, s.ValidFrom ?? now }.Max(); var until = new[] { s.ValidTo ?? now.AddDays(7), now.AddDays(14) }.Min(); var planned = s.PlannedStart is { } p && p > now ? p : (DateTime?)null; (Slot Slot, int Booked)? best = null;
            bool Fits(Slot x) => x.Open && x.StartUtc >= from && x.EndUtc <= until && x.Booked + extra.GetValueOrDefault((x.ScheduleId, x.StartUtc)) < x.Capacity && (s.VehicleId is not { } v || !held.Any(h => h.Vehicle == v && h.StartUtc < x.EndUtc && h.EndUtc > x.StartUtc));
            var first = DateOnly.FromDateTime(_terminal.ToLocal(planned ?? from));
            for (var i = 0; i < 14 && best is null; i++)
            {
                var fits = Day(first.AddDays(i)).Where(Fits).Select(x => (Slot: x, Booked: x.Booked + extra.GetValueOrDefault((x.ScheduleId, x.StartUtc)))).ToList(); if (fits.Count == 0) continue;
                best = planned is { } at && i == 0 ? fits.MinBy(x => Math.Abs((x.Slot.StartUtc - at).TotalMinutes)) : fits.OrderBy(x => (double)x.Booked / x.Slot.Capacity).ThenBy(x => x.Slot.StartUtc).First();
            }
            if (best is not { } b) continue;
            extra[(b.Slot.ScheduleId, b.Slot.StartUtc)] = extra.GetValueOrDefault((b.Slot.ScheduleId, b.Slot.StartUtc)) + 1; if (s.VehicleId is { } vehicle) held.Add((vehicle, b.Slot.StartUtc, b.Slot.EndUtc));
            result.Add(new(s.Id, s.Number, _dir.Registration(s), _dir.Name<Company>(s.CarrierId), s.CarrierId!.Value, s.VehicleId, b.Slot.ScheduleId, b.Slot.StartUtc, b.Slot.EndUtc, b.Booked, b.Slot.Capacity, planned is null ? "Najslobodniji termin prvog dana kada ga ima." : "Najbliži planiranom vremenu sa naloga.", problem(s)));
        }
        return result;
    }
    public Appointment Cancel(int id)
    {
        var a = _store.Get<Appointment>(id);
        if (a.Status != AppointmentStatus.Booked) throw TmsException.Conflict("Otkazati se može samo termin na koji vozilo još nije stiglo.");
        var before = Audit.Copy(a); a.Status = AppointmentStatus.Cancelled; _audit.Updated(before, a);
        _journal.Write(LogCategory.Operator, $"Otkazan termin {a.Number}.", a.ShipmentId);
        return a;
    }

    private List<Appointment> Upcoming()
    {
        var oldest = _journal.Now.AddMinutes(-_terminal.Current().LateMinutes);
        return _store.Set<Appointment>().Where(a => a.Status == AppointmentStatus.Booked && a.EndUtc >= oldest).ToList();
    }

    /// <summary>
    /// Vozilo ulazi u red: njegov termin se beleži kao iskorišćen. Kada terminal traži termin, vozač bez njega (ili van svog vremena)
    /// ne može sam u red; dispečer ga i tada može dodati ručno.
    /// </summary>
    public void Arrive(Shipment s, bool driver)
    {
        var settings = _terminal.Current(); var now = _journal.Now;
        var mine = Upcoming().Where(a => a.ShipmentId == s.Id || a.ShipmentId is null && a.VehicleId is not null && a.VehicleId == s.VehicleId).OrderBy(a => a.StartUtc).ToList();
        var current = mine.FirstOrDefault(a => now >= a.StartUtc.AddMinutes(-settings.EarlyMinutes) && now <= a.EndUtc.AddMinutes(settings.LateMinutes));
        if (current is not null) { current.Status = AppointmentStatus.Arrived; current.ArrivedUtc = now; current.ShipmentId ??= s.Id; return; }
        if (!settings.AppointmentRequired || !driver) return;
        throw TmsException.Conflict(mine.FirstOrDefault() is { } next ? $"Vaš termin počinje {_terminal.ToLocal(next.StartUtc):dd.MM. 'u' HH:mm}; prijava je moguća {settings.EarlyMinutes} min ranije." : "Za ovo vozilo nije zakazan termin. Javite se dispečeru.");
    }

    public List<AppointmentView> List(DateTime fromUtc, DateTime toUtc)
    {
        var late = _terminal.Current().LateMinutes; var now = _journal.Now;
        return _store.Set<Appointment>().Where(a => a.StartUtc >= fromUtc && a.StartUtc < toUtc).OrderBy(a => a.StartUtc).ThenBy(a => a.Id).ToList().Select(a =>
        {
            var s = _store.Find<Shipment>(a.ShipmentId);
            var status = a.Status == AppointmentStatus.Booked && a.EndUtc.AddMinutes(late) < now ? AppointmentStatus.Missed
                : a.Status == AppointmentStatus.Arrived && s?.Status is ShipmentStatus.Loaded or ShipmentStatus.Processed ? AppointmentStatus.Completed : a.Status;
            var units = _dir.UnitsOf(a.VehicleId);
            return new AppointmentView(a.Id, a.Number, a.StartUtc, a.EndUtc, status, a.CarrierId, _dir.Name<Company>(a.CarrierId), a.VehicleId, units.Count == 0 ? null : string.Join(" / ", units.Select(u => u.RegistrationNumber)), a.ShipmentId, s?.Number, a.ArrivedUtc, a.Note);
        }).ToList();
    }
}
