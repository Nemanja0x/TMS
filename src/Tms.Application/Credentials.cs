using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public enum CredentialState { Valid, DueSoon, Expired, Missing }
public record CredentialView(int TypeId, string Type, CredentialSubject Subject, int SubjectId, string Name, int? CarrierId, CredentialState State, bool Blocking, DateOnly? ValidUntil, int? DaysLeft, int? CredentialId, string? Number);

/// <summary>
/// Dozvole, obuke i pregledi koje terminal traži. Ono što je obavezno zaustavlja vozilo još na prijavi, a ne tek na ostrvu.
/// Pregled cisterne po kontrolnoj listi se radi na licu mesta i traži se pre samog pretakanja.
/// </summary>
public class CredentialService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Directory _dir; private readonly Records _records; private readonly TerminalService _terminal;
    public CredentialService(ITmsStore store, Journal journal, Directory dir, Records records, TerminalService terminal) { _store = store; _journal = journal; _dir = dir; _records = records; _terminal = terminal; }
    private DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));

    public CredentialType Save(CredentialType t)
    {
        Guard.Required(t.Name, "Naziv"); if (t.WarnDays < 0 || t.ValidMonths < 0) throw new TmsException("Broj dana i meseci ne može biti negativan.");
        if (t.Subject != CredentialSubject.TransportUnit) t.UnitKinds = new();
        return _records.Save(t);
    }
    public void DeleteType(int id) { if (_store.Set<Credential>().Any(c => c.TypeId == id)) throw TmsException.Conflict("Po ovoj vrsti postoje upisane dozvole; umesto brisanja je isključite."); _records.Delete<CredentialType>(id); }
    public Credential Save(Credential c)
    {
        var type = _store.Get<CredentialType>(c.TypeId); _ = SubjectName(type.Subject, c.SubjectId) ?? throw new TmsException("Izaberite na koga se dozvola odnosi.");
        if (c.ValidUntil is null && type.ValidMonths > 0) c.ValidUntil = (c.IssuedOn ?? throw new TmsException("Upišite datum izdavanja ili rok važenja.")).AddMonths(type.ValidMonths);
        if (c.IssuedOn is { } issued && c.ValidUntil is { } until && until < issued) throw new TmsException("Rok važenja je pre datuma izdavanja.");
        return _records.Save(c);
    }
    public void Delete(int id) => _records.Delete<Credential>(id);
    private string? SubjectName(CredentialSubject kind, int id) => kind switch { CredentialSubject.Driver => _store.Find<Person>(id)?.FullName, CredentialSubject.TransportUnit => _store.Find<TransportUnit>(id)?.RegistrationNumber, _ => _store.Find<Company>(id)?.Name };

    private CredentialView View(CredentialType t, int id, string name, int? carrier, List<Credential> all)
    {
        // Merodavan je zapis koji najduže važi; opozvan se ne računa.
        var best = all.Where(c => c.TypeId == t.Id && c.SubjectId == id && !c.Revoked).OrderByDescending(c => c.ValidUntil ?? DateOnly.MaxValue).ThenByDescending(c => c.Id).FirstOrDefault();
        int? days = best?.ValidUntil is { } until ? until.DayNumber - Today.DayNumber : null;
        var state = best is null ? CredentialState.Missing : days < 0 ? CredentialState.Expired : days <= t.WarnDays ? CredentialState.DueSoon : CredentialState.Valid;
        return new(t.Id, t.Name, t.Subject, id, name, carrier, state, t.Blocking, best?.ValidUntil, days, best?.Id, best?.Number);
    }

    /// <summary>Ko šta ima i šta mu nedostaje, za sve vozače, vozila i prevoznike ili samo za jednog prevoznika.</summary>
    public List<CredentialView> Overview(int? carrierId = null)
    {
        var all = _store.Set<Credential>().ToList(); var list = new List<CredentialView>();
        foreach (var t in _store.Set<CredentialType>().Where(t => t.Active).OrderBy(t => t.Id).ToList())
        {
            if (t.Subject == CredentialSubject.Driver) list.AddRange(_store.Set<Person>().Where(p => p.Type == PersonType.TruckDriver && (carrierId == null || p.CarrierId == carrierId)).ToList().Select(p => View(t, p.Id, p.FullName, p.CarrierId, all)));
            else if (t.Subject == CredentialSubject.TransportUnit) list.AddRange(_store.Set<TransportUnit>().Where(u => carrierId == null || u.CarrierId == carrierId).ToList().Where(u => t.UnitKinds.Count == 0 ? u.Kind is not (TransportUnitKind.Locomotive or TransportUnitKind.Wagon) : t.UnitKinds.Contains(u.Kind)).Select(u => View(t, u.Id, u.RegistrationNumber, u.CarrierId, all)));
            else list.AddRange(_store.Set<Company>().ToList().Where(c => c.Types.HasFlag(CompanyType.Carrier) && (carrierId is null || c.Id == carrierId)).Select(c => View(t, c.Id, c.Name, c.Id, all)));
        }
        return list.OrderByDescending(v => v.State).ThenBy(v => v.DaysLeft).ThenBy(v => v.Name).ToList();
    }

    /// <summary>Šta nalogu nedostaje. Traži se samo ono što važi za robu na nalogu.</summary>
    public List<CredentialView> For(Shipment s)
    {
        var types = _store.Set<CredentialType>().Where(t => t.Active).ToList(); if (types.Count == 0) return new();
        var groups = s.Originals().SelectMany(x => x.MaterialId is { } m ? new[] { m } : _store.Find<Product>(x.ProductId)?.Components.Where(c => !c.IsAdditive).Select(c => c.MaterialId).ToArray() ?? Array.Empty<int>()).Distinct().Select(id => _store.Find<Material>(id)?.Group).ToHashSet();
        var all = _store.Set<Credential>().ToList(); var units = _dir.UnitsOf(s.VehicleId); var driver = _store.Find<Person>(s.DriverId); var carrier = _store.Find<Company>(s.CarrierId ?? driver?.CarrierId); var list = new List<CredentialView>();
        foreach (var t in types.Where(t => t.Groups.Count == 0 || t.Groups.Any(g => groups.Contains(g))))
        {
            if (t.Subject == CredentialSubject.Driver) { if (driver is not null) list.Add(View(t, driver.Id, driver.FullName, driver.CarrierId, all)); }
            else if (t.Subject == CredentialSubject.Carrier) { if (carrier is not null) list.Add(View(t, carrier.Id, carrier.Name, carrier.Id, all)); }
            else list.AddRange(units.Where(u => t.UnitKinds.Count == 0 || t.UnitKinds.Contains(u.Kind)).Select(u => View(t, u.Id, u.RegistrationNumber, u.CarrierId, all)));
        }
        return list;
    }
    public static string Describe(CredentialView v) => v.State == CredentialState.Missing ? $"{v.Name}: nedostaje '{v.Type}'." : v.State == CredentialState.Expired ? $"{v.Name}: '{v.Type}' je isteklo {v.ValidUntil:dd.MM.yyyy.}" : $"{v.Name}: '{v.Type}' ističe {v.ValidUntil:dd.MM.yyyy.}";

    /// <summary>Sve što sprečava da se nalog otvori vozaču: osnovne provere i obavezne dozvole.</summary>
    public List<string> Problems(Shipment s) => AdmissionRules.Check(s, _store.Find<Person>(s.DriverId), _dir.UnitsOf(s.VehicleId), _journal.Now)
        .Concat(For(s).Where(v => v.Blocking && v.State is CredentialState.Missing or CredentialState.Expired && v.Blocking).Select(Describe)).ToList();

    // ---------- Pregled cisterne ----------
    public TruckCheck? Check(int shipmentId) => _store.Set<TruckCheck>().Where(c => c.ShipmentId == shipmentId).OrderByDescending(c => c.Id).FirstOrDefault();
    public TruckCheck StartCheck(int shipmentId, int? templateId)
    {
        var s = _store.Get<Shipment>(shipmentId);
        if (s.Type is ShipmentType.RailLoading or ShipmentType.RailReceipt || s.Status is ShipmentStatus.Processed or ShipmentStatus.Cancelled) throw TmsException.Conflict("Pregled cisterne se radi dok je nalog za kamion otvoren.");
        var t = _store.Set<ChecklistTemplate>().Where(t => t.Purpose == ChecklistPurpose.Truck && t.Active).ToList().FirstOrDefault(t => templateId is null || t.Id == templateId) ?? throw TmsException.Conflict("Nema uključene kontrolne liste za cisterne.");
        return _store.Add(new TruckCheck { ShipmentId = s.Id, Name = t.Name, CreatedUtc = _journal.Now, Items = t.Questions.Select((q, i) => new ChecklistItem { No = i + 1, Text = q.Text, RepeatHours = q.RepeatHours }).ToList() });
    }
    public TruckCheck Answer(int shipmentId, int no, CheckAnswerInput input)
    {
        var c = Check(shipmentId) ?? throw TmsException.NotFound("Pregled cisterne"); var item = c.Items.FirstOrDefault(i => i.No == no) ?? throw TmsException.NotFound("Pitanje");
        if (input.Answer == CheckAnswer.No && string.IsNullOrWhiteSpace(input.Note)) throw new TmsException("Uz odgovor 'ne' napišite šta nije u redu.");
        item.Answer = input.Answer; item.Note = input.Note?.Trim(); item.By = _journal.Operator; item.AtUtc = _journal.Now;
        _journal.Write(LogCategory.Operator, $"Pregled cisterne, pitanje {no}: {item.Text}", shipmentId);
        return c;
    }
    /// <summary>Pred pretakanje: kada terminal traži pregled, sva pitanja moraju imati odgovor 'da' ili 'ne odnosi se'.</summary>
    public void EnsureChecked(Shipment s)
    {
        if (!_terminal.Current().TruckCheckRequired) return;
        var c = Check(s.Id); var open = c?.Items.Count(i => i.Answer is CheckAnswer.Open or CheckAnswer.No) ?? 0;
        if (c is null) throw TmsException.Conflict("Pregled cisterne nije urađen; pretakanje ne može da počne.");
        if (open > 0) throw TmsException.Conflict($"Pregled cisterne nije završen: bez potvrde je pitanja {open}.");
    }
}
