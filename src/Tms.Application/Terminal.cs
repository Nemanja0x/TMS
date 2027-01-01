using Tms.Domain;

namespace Tms.Application;

/// <summary>Podešavanja terminala i vreme po satu terminala.</summary>
public class TerminalService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit;
    public TerminalService(ITmsStore store, Journal journal, Audit audit) { _store = store; _journal = journal; _audit = audit; }

    public static readonly string[] Languages = { "en", "sr" };

    /// <summary>Sačuvana podešavanja, ili podrazumevana dok ih niko nije sačuvao (tada je Id 0).</summary>
    public TerminalSettings Current() => _store.Set<TerminalSettings>().OrderBy(x => x.Id).FirstOrDefault() ?? new TerminalSettings();

    public TerminalSettings Save(TerminalSettings input)
    {
        Guard.Required(input.Name, "Naziv terminala"); Guard.Required(input.Currency, "Valuta");
        if (input.Currency.Trim().Length != 3) throw new TmsException("Valuta je oznaka od tri slova, npr. EUR.");
        if (!string.IsNullOrWhiteSpace(input.TimeZone) && !TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone.Trim(), out _)) throw new TmsException($"Nepoznata vremenska zona '{input.TimeZone}'.");
        if (!Languages.Contains(input.DocumentLanguage)) throw new TmsException("Jezik dokumenata nije podržan.");
        if (input.EarlyMinutes < 0 || input.LateMinutes < 0) throw new TmsException("Broj minuta ne može biti negativan.");
        var pack = Domain.Rules.CountryPacks.All.FirstOrDefault(p => p.Code == input.CountryPack) ?? throw new TmsException("Nepoznat paket zemlje.");
        input.ExciseNumber = string.IsNullOrWhiteSpace(input.ExciseNumber) ? null : input.ExciseNumber.Trim().ToUpperInvariant();
        if (input.ExciseNumber is not null && !Domain.Rules.CountryPacks.Valid(pack.OperatorPattern, input.ExciseNumber)) throw new TmsException($"Akcizni broj '{input.ExciseNumber}' nije ispravnog oblika.");
        if (input.TruckCheckRequired && !_store.Set<ChecklistTemplate>().Any(t => t.Active && t.Purpose == ChecklistPurpose.Truck)) throw TmsException.Conflict("Nema uključene kontrolne liste za cisterne.");
        input.Name = input.Name.Trim(); input.Currency = input.Currency.Trim().ToUpperInvariant(); input.TimeZone = string.IsNullOrWhiteSpace(input.TimeZone) ? null : input.TimeZone.Trim();
        var old = _store.Set<TerminalSettings>().OrderBy(x => x.Id).FirstOrDefault();
        if (old is null) { input.Id = 0; _store.Add(input); _audit.Created(input); }
        else
        {
            Concurrency.Check(old, input.Version); input.Id = old.Id;
            var changes = Audit.Diff(old, input);
            _store.Update(input); _audit.Updated(_store.Get<TerminalSettings>(old.Id), changes);
        }
        _journal.Write(LogCategory.Operator, "Izmenjena podešavanja terminala.");
        return Current();
    }

    public TimeZoneInfo Zone => Current().TimeZone is { Length: > 0 } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Local;
    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
    /// <summary>Lokalno vreme u UTC. Čas koji ne postoji (prelazak na letnje vreme) pomera se na prvi koji postoji.</summary>
    public DateTime ToUtc(DateTime local) => ToUtc(local, Zone);
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>Granice perioda kome pripada zadati trenutak: dan, nedelja od ponedeljka ili mesec, po satu terminala.</summary>
    public (DateTime FromUtc, DateTime ToUtc) Period(QuotaPeriod period, DateTime utc)
    {
        if (period == QuotaPeriod.Total) return (DateTime.MinValue, DateTime.MaxValue);
        var day = ToLocal(utc).Date;
        var (from, to) = period switch
        {
            QuotaPeriod.Day => (day, day.AddDays(1)),
            QuotaPeriod.Week => (day.AddDays(-(((int)day.DayOfWeek + 6) % 7)), day.AddDays(7 - ((int)day.DayOfWeek + 6) % 7)),
            _ => (new DateTime(day.Year, day.Month, 1), new DateTime(day.Year, day.Month, 1).AddMonths(1))
        };
        return (ToUtc(from), ToUtc(to));
    }
}
