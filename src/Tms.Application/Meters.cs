using System.Globalization;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum MeterState { Valid, DueSoon, Expired, NeverCalibrated, Inactive }
/// <param name="VolumeSinceL">Koliko je robe prošlo kroz merilo od poslednjeg baždarenja.</param>
public record MeterView(Meter Meter, string? Arm, string? Bay, MeterState State, MeterCalibration? Last, DateOnly? DueDay, int? DaysLeft, decimal VolumeSinceL, decimal? VolumeLeftL);
public record CalibrationInput(CalibrationKind Kind, DateTime AtUtc, List<CalibrationRun> Runs, decimal? FactorAfter, DateOnly? ValidUntil, string? CertificateNumber, string? PerformedBy, string? Note);
public record CalibrationPreview(decimal Ratio, decimal ErrorPercent, decimal SpreadPercent, bool WithinLimits, decimal SuggestedFactor);

/// <summary>Merila protoka: faktori, baždarenja, rokovi i blokada točenja preko merila kome je rok prošao.</summary>
public class MeterService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly TerminalService _terminal;
    public MeterService(ITmsStore store, Journal journal, Audit audit, Directory dir, TerminalService terminal) { _store = store; _journal = journal; _audit = audit; _dir = dir; _terminal = terminal; }

    private DateOnly Day(DateTime utc) => DateOnly.FromDateTime(_terminal.ToLocal(utc));
    public List<MeterCalibration> Calibrations(int meterId) => _store.Set<MeterCalibration>().Where(c => c.MeterId == meterId).OrderByDescending(c => c.AtUtc).ThenByDescending(c => c.Id).ToList();

    /// <summary>Količina kroz merilo u periodu, na 15 °C. Ručno unete količine nisu prošle kroz merilo.</summary>
    public decimal Volume(Meter m, DateTime? fromUtc, DateTime toUtc) => m.ArmId is not { } arm ? 0
        : _store.Set<Transaction>().Where(t => t.ArmId == arm && !t.Manual && (fromUtc == null || t.EndedUtc > fromUtc) && t.EndedUtc <= toUtc).Sum(t => t.NetVolumeL15);

    public MeterView View(Meter m)
    {
        var last = Calibrations(m.Id).FirstOrDefault(); var arm = _store.Find<Arm>(m.ArmId); var today = Day(_journal.Now);
        var since = Volume(m, last?.AtUtc, _journal.Now); decimal? left = m.IntervalVolumeL > 0 ? m.IntervalVolumeL - since : null;
        var due = last is { Passed: true } ? last.ValidUntil : null; int? days = due is null ? null : due.Value.DayNumber - today.DayNumber;
        var state = !m.Active ? MeterState.Inactive : last is null ? MeterState.NeverCalibrated : !last.Passed || days < 0 || left <= 0 ? MeterState.Expired
            : days <= m.WarnDays || left <= m.IntervalVolumeL * 0.1m ? MeterState.DueSoon : MeterState.Valid;
        return new MeterView(m, arm?.Name, arm is null ? null : _dir.Name<Bay>(arm.BayId), state, last, due, days, since, left);
    }
    public List<MeterView> Overview() => _store.Set<Meter>().OrderBy(m => m.Id).ToList().Select(View).ToList();

    public Meter Save(Meter m)
    {
        Guard.Required(m.Name, "Naziv");
        if (m.AppliedFactor is < 0.9m or > 1.1m) throw new TmsException("Faktor merila mora biti između 0,9 i 1,1.");
        if (m.AllowedErrorPercent <= 0 || m.AllowedSpreadPercent <= 0) throw new TmsException("Dozvoljena greška i rasipanje moraju biti veći od nule.");
        if (m.IntervalMonths < 0 || m.IntervalVolumeL < 0 || m.WarnDays < 0) throw new TmsException("Rokovi ne mogu biti negativni.");
        if (m.ArmId is { } arm)
        {
            _store.Get<Arm>(arm);
            if (_store.Set<Meter>().FirstOrDefault(x => x.ArmId == arm && x.Active && x.Id != m.Id) is { } other && m.Active) throw TmsException.Conflict($"Na tom mestu je već merilo {other.Name}. Prvo ga isključite.");
        }
        if (m.Id == 0) { _store.Add(m); _audit.Created(m); return m; }
        var old = _store.Get<Meter>(m.Id); Concurrency.Check(old, m.Version);
        var changes = Audit.Diff(old, m);
        _store.Update(m); var saved = _store.Get<Meter>(m.Id); _audit.Updated(saved, changes);
        return saved;
    }

    /// <summary>Otvara merilo za svaku ruku i istovarno mesto koje ga još nema, sa oznakom iz opisa opreme.</summary>
    public int CreateFromArms()
    {
        var covered = _store.Set<Meter>().Where(m => m.Active && m.ArmId != null).Select(m => m.ArmId!.Value).ToHashSet(); var n = 0;
        foreach (var arm in _store.Set<Arm>().OrderBy(a => a.Id).ToList().Where(a => !covered.Contains(a.Id)))
        { Save(new Meter { Name = string.IsNullOrWhiteSpace(arm.MeteringSystem) ? arm.Name : arm.MeteringSystem, ArmId = arm.Id }); n++; }
        return n;
    }

    public CalibrationPreview Preview(int meterId, List<CalibrationRun> runs)
    {
        var m = _store.Get<Meter>(meterId); CalibrationResult r = null!;
        Guard.Run(() => r = MeterCalibrationRules.Evaluate(runs, m.AllowedErrorPercent, m.AllowedSpreadPercent));
        return new CalibrationPreview(r.Ratio, r.ErrorPercent, r.SpreadPercent, r.Passed, Math.Round(m.AppliedFactor * r.Ratio, 5));
    }

    public MeterCalibration Calibrate(int meterId, CalibrationInput input)
    {
        var m = _store.Get<Meter>(meterId); var p = Preview(meterId, input.Runs); var at = Audit.Utc(input.AtUtc); var previous = Calibrations(meterId).FirstOrDefault();
        if (at > _journal.Now.AddMinutes(5)) throw new TmsException("Vreme baždarenja je u budućnosti.");
        if (previous is not null && at <= previous.AtUtc) throw new TmsException("Postoji novije baždarenje ovog merila.");
        var after = input.FactorAfter ?? p.SuggestedFactor;
        if (after is < 0.9m or > 1.1m) throw new TmsException("Faktor merila mora biti između 0,9 i 1,1.");
        // Merilo prolazi ako je posle upisa novog faktora u granicama, i ako su probna točenja dovoljno blizu jedno drugom.
        var left = Math.Abs(after / (m.AppliedFactor * p.Ratio) - 1) * 100m; var passed = left <= m.AllowedErrorPercent && p.SpreadPercent <= m.AllowedSpreadPercent;
        var volume = Volume(m, previous?.AtUtc, at);
        var valid = !passed ? null : input.ValidUntil ?? (m.IntervalMonths > 0 ? Day(at).AddMonths(m.IntervalMonths) : (DateOnly?)null);
        if (valid < Day(at)) throw new TmsException("Rok važenja je pre dana baždarenja.");
        var c = _store.Add(new MeterCalibration { MeterId = m.Id, Kind = input.Kind, AtUtc = at, Runs = input.Runs, FactorBefore = m.AppliedFactor, Ratio = p.Ratio, ErrorPercent = p.ErrorPercent, SpreadPercent = p.SpreadPercent, Passed = passed, FactorAfter = after,
            ValidUntil = valid, CertificateNumber = input.CertificateNumber, PerformedBy = input.PerformedBy, Note = input.Note, VolumeSinceL = volume, EffectL = Math.Round(volume * (p.Ratio - 1), 1), Operator = _journal.Operator });
        var before = Audit.Copy(m); m.AppliedFactor = after;
        _audit.Created(c); _audit.Updated(before, m);
        _journal.Write(LogCategory.Operator, $"Merilo {m.Name}: baždarenje {(passed ? "uspelo" : "nije uspelo")}, greška {p.ErrorPercent.ToString("0.###", CultureInfo.InvariantCulture)} %, faktor {after.ToString("0.00000", CultureInfo.InvariantCulture)}.");
        return c;
    }

    public void Delete(int id)
    {
        var m = _store.Get<Meter>(id);
        if (_store.Set<MeterCalibration>().Any(c => c.MeterId == id)) throw TmsException.Conflict("Merilo ima baždarenja i ne može se obrisati; isključite ga.");
        _audit.Deleted(m); _store.Remove(m);
    }

    /// <summary>Pred točenje: merilo kome je rok prošao zaustavlja rad samo ako je tako podešeno.</summary>
    public void EnsureUsable(Arm arm)
    {
        ClosureService.Ensure(_store, arm);
        if (_store.Set<Meter>().FirstOrDefault(m => m.ArmId == arm.Id && m.Active && m.BlockWhenExpired) is not { } m) return;
        if (View(m).State is MeterState.Expired or MeterState.NeverCalibrated) throw TmsException.Conflict($"Merilo {m.Name} nema važeće baždarenje; točenje preko {arm.Name} nije dozvoljeno.");
    }
}
