using System.Globalization;
using System.Text.Json;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

/// <param name="Writes">Signal upisuje servis.</param>
/// <param name="Required">Bez njega uređaj ne može da se koristi.</param>
public record DeviceSignal(string Signal, bool Writes, bool Required, string Type, string Description);
public record DeviceValue(string Signal, string? Value, decimal? Number, string? Problem, string? Raw);
public record DeviceSnapshot(bool Online, string? Error, DateTime AtUtc, List<DeviceValue> Values);
public record DeviceState(int EquipmentId, bool Online, string? Error, DateTime? SinceUtc, DateTime? LastUtc);

/// <summary>Veza sa uređajima. Očitavanje na zahtev radi i dok priključci rade u simulaciji, da se uređaj proveri pre puštanja u rad.</summary>
public interface IDeviceGateway
{
    IReadOnlyList<DeviceSignal> Signals(EquipmentTarget target, DeviceProtocol protocol);
    /// <param name="density15">Gustina robe iz šifarnika, za merače koji je ne mere.</param>
    Task<DeviceSnapshot> ReadAsync(Equipment e, decimal? density15, CancellationToken ct = default);
    /// <summary>Stanje uređaja koji se stalno prate; prazno dok njihov priključak radi u simulaciji.</summary>
    IReadOnlyList<DeviceState> States();
    /// <summary>Opis uređaja se menja: do ponovnog učitavanja ne sme da se koristi.</summary>
    void Changed(int equipmentId);
}

/// <param name="Live">Priključak kome uređaj pripada radi sa stvarnom opremom, a ne u simulaciji.</param>
public record EquipmentView(Equipment Equipment, string? TargetName, DeviceState? State, List<string> Missing, bool Live);
/// <param name="Fix">Ispravljena tačka, kada se zna.</param>
public record DeviceHint(string Signal, string Text, EquipmentPoint? Fix);
public record EquipmentReading(DeviceSnapshot Snapshot, List<DeviceHint> Hints, List<string> Compare);
public record SeenValue(string Signal, decimal Value);
public record VerifyInput(List<SeenValue> Seen, string? Note);
public record PointsPayload(int EquipmentId, List<EquipmentPoint> Points);
public record ReadPoint(string Signal, string Area, int Address, string Addressing, string Type, string WordOrder, decimal Scale, string Unit, int Length);
public record ReadRegisters(List<ReadPoint> Points, string Unclear);

/// <summary>Uređaji koji se povezuju neposredno: opis veze, provera očitavanja i potvrda čoveka pre upotrebe.</summary>
public class EquipmentService
{
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly Directory _dir; private readonly IDeviceGateway _gateway; private readonly IPortModes _modes;
    public EquipmentService(ITmsStore store, Journal journal, Audit audit, Directory dir, IDeviceGateway gateway, IPortModes modes) { _store = store; _journal = journal; _audit = audit; _dir = dir; _gateway = gateway; _modes = modes; }
    private static string F(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    public static string PortOf(EquipmentTarget t) => t switch { EquipmentTarget.Tank => "TankGauging", EquipmentTarget.Scale => "RailScale", EquipmentTarget.Arm => "PresetController", _ => "FieldDevices" };
    public static string? TargetName(ITmsStore store, Equipment e) => e.Target switch
    {
        EquipmentTarget.Tank => store.Find<Tank>(e.TargetId)?.Name, EquipmentTarget.Arm => store.Find<Arm>(e.TargetId)?.Name, EquipmentTarget.Bay => store.Find<Bay>(e.TargetId)?.Name,
        EquipmentTarget.Gate => e.TargetId is { } g && Enum.IsDefined((CardReader)g) ? ((CardReader)g).ToString() : null, _ => ""
    };
    public EquipmentView View(Equipment e, IReadOnlyList<DeviceState> states) => new(e, TargetName(_store, e), states.FirstOrDefault(s => s.EquipmentId == e.Id), Missing(e), _modes.Live(PortOf(e.Target)));
    public List<EquipmentView> Overview() { var states = _gateway.States(); return _store.Set<Equipment>().OrderBy(e => e.Id).ToList().Select(e => View(e, states)).ToList(); }
    private List<string> Missing(Equipment e) => e.Protocol != DeviceProtocol.ModbusTcp ? new() : _gateway.Signals(e.Target, e.Protocol).Where(s => s.Required && e.Points.All(p => p.Signal != s.Signal)).Select(s => s.Signal).ToList();

    public Equipment Save(Equipment e)
    {
        Guard.Required(e.Name, "Naziv"); Guard.Required(e.Host, "Adresa"); e.Name = e.Name.Trim(); e.Host = e.Host.Trim();
        if (Uri.CheckHostName(e.Host) == UriHostNameType.Unknown) throw new TmsException("Adresa je IP adresa ili ime uređaja u mreži, bez porta i bez http://.");
        if (e.Port is < 1 or > 65535) throw new TmsException("Port mora biti između 1 i 65535.");
        if (e.UnitId < 0 || e.UnitId > (e.Protocol == DeviceProtocol.VeederRoot ? 99 : 255)) throw new TmsException("Adresa jedinice nije u dozvoljenom opsegu.");
        if (e.PollMs is < 250 or > 600_000) throw new TmsException("Očitavanje može biti na 250 ms do 10 minuta."); if (e.TimeoutMs is < 100 or > 10_000) throw new TmsException("Čekanje na odgovor može biti od 100 ms do 10 s.");
        if (e.Target switch { EquipmentTarget.Tank => e.Protocol is not (DeviceProtocol.VeederRoot or DeviceProtocol.ModbusTcp), EquipmentTarget.Scale => e.Protocol is not (DeviceProtocol.MtSics or DeviceProtocol.ToledoContinuous or DeviceProtocol.ModbusTcp), EquipmentTarget.Arm => e.Protocol is not (DeviceProtocol.AccuLoad or DeviceProtocol.ModbusTcp), _ => e.Protocol != DeviceProtocol.ModbusTcp })
            throw new TmsException("Izabrani protokol ne postoji za tu vrstu opreme.");
        if (e.Target == EquipmentTarget.Scale) e.TargetId = null; else if (string.IsNullOrEmpty(TargetName(_store, e)) || e.Target == EquipmentTarget.Gate && e.TargetId == (int)CardReader.Island) throw new TmsException("Izaberite šta uređaj meri ili pokreće.");
        if (e.Active && _store.Set<Equipment>().Where(x => x.Active && x.Target == e.Target && x.TargetId == e.TargetId && x.Id != e.Id).FirstOrDefault() is { } other) throw TmsException.Conflict($"Za to mesto već postoji uređaj {other.Name}. Prvo ga isključite.");
        Check(e);
        if (e.Id == 0) { e.VerifiedUtc = null; e.VerifiedBy = e.VerifiedNote = null; _store.Add(e); _audit.Created(e); return e; }
        var old = _store.Get<Equipment>(e.Id); Concurrency.Check(old, e.Version); var keep = Wiring(old) == Wiring(e);
        // Potvrda važi samo za vezu i opis signala koji su provereni; naziv i napomena je ne menjaju.
        (e.VerifiedUtc, e.VerifiedBy, e.VerifiedNote) = keep ? (old.VerifiedUtc, old.VerifiedBy, old.VerifiedNote) : (null, null, null);
        var changes = Audit.Diff(old, e); var was = old.VerifiedUtc is not null; _store.Update(e); var saved = _store.Get<Equipment>(e.Id); _audit.Updated(saved, changes); _gateway.Changed(e.Id);
        if (was && !keep) _journal.Write(LogCategory.Operator, $"Uređaj {saved.Name} je izmenjen i ne koristi se dok se očitavanje ponovo ne potvrdi.");
        return saved;
    }
    private static string Wiring(Equipment e) => JsonSerializer.Serialize(new { e.Protocol, e.Target, e.TargetId, e.Host, e.Port, e.UnitId, e.Units, e.Points });
    public void Delete(int id) { var e = _store.Get<Equipment>(id); _audit.Deleted(e); _store.Remove(e); _gateway.Changed(id); }

    private void Check(Equipment e)
    {
        if (e.Protocol != DeviceProtocol.ModbusTcp) { e.Points = new(); return; }
        var known = _gateway.Signals(e.Target, e.Protocol).ToDictionary(s => s.Signal); if (e.Points.Count > 100) throw new TmsException("Uređaj može imati najviše 100 signala.");
        foreach (var p in e.Points)
        {
            if (!known.TryGetValue(p.Signal, out var s)) throw new TmsException($"Signal {p.Signal} ne postoji za ovu vrstu opreme.");
            if (p.Address is < 0 or > 65535 || p.Address + RegisterCodec.Words(p) > 65536) throw new TmsException($"Adresa signala {p.Signal} mora biti između 0 i 65535.");
            if (p.Scale == 0) throw new TmsException($"Faktor signala {p.Signal} ne može biti nula."); if (p.Bit is < 0 or > 15) throw new TmsException($"Bit signala {p.Signal} mora biti između 0 i 15.");
            if ((s.Type == "String") != (p.Type == PointType.Text)) throw new TmsException($"Vrsta podatka za signal {p.Signal} ne odgovara signalu.");
            if (p.Type == PointType.Text && p.Length is (< 1 or > 60)) throw new TmsException($"Dužina teksta za signal {p.Signal} mora biti od 1 do 60 registara.");
            if (p.Area is RegisterArea.Coil or RegisterArea.Discrete && p.Type is not (PointType.Bool or PointType.Pulse)) throw new TmsException($"Signal {p.Signal}: izlaz i ulaz imaju samo stanje uključeno ili isključeno.");
            if (s.Writes && (p.Area is RegisterArea.Input or RegisterArea.Discrete || p.Bit is not null)) throw new TmsException($"U signal {p.Signal} servis upisuje, a izabrano mesto može samo da se čita.");
            if (p.Type == PointType.Pulse && p.Signal != "OpenSeq") throw new TmsException("Impuls se koristi samo za otvaranje rampe.");
        }
        if (e.Points.GroupBy(p => p.Signal).FirstOrDefault(g => g.Count() > 1 && (!known[g.Key].Writes || g.Any(p => p.Match is null) || g.Select(p => p.Match).Distinct().Count() < g.Count())) is { } twice) throw new TmsException($"Signal {twice.Key} je naveden više puta.");
    }

    /// <summary>Veličine koje čovek čita sa pokazivača i upoređuje pre potvrde.</summary>
    private static List<string> ToCompare(EquipmentTarget t) => t switch { EquipmentTarget.Tank => new() { "Level", "Temperature", "Volume" }, EquipmentTarget.Scale => new() { "Weight" }, _ => new() };
    private static decimal Tolerance(string signal, decimal value) => signal switch { "Level" => 5m, "Temperature" => 1m, "Weight" => Math.Max(50m, Math.Abs(value) * 0.002m), _ => Math.Max(50m, Math.Abs(value) * 0.005m) };
    private decimal? Density(Equipment e) => e.Target == EquipmentTarget.Tank ? _store.Find<Material>(_store.Find<Tank>(e.TargetId)?.MaterialId)?.Density15 : null;
    private DeviceDoctor.Limits Limits(Equipment e) => new(e.Target == EquipmentTarget.Tank ? _store.Find<Tank>(e.TargetId)?.CapacityL ?? 0 : 0);

    public async Task<EquipmentReading> ReadAsync(int id, CancellationToken ct = default)
    {
        var e = _store.Get<Equipment>(id); var snapshot = await _gateway.ReadAsync(e, Density(e), ct); return new(snapshot, await HintsAsync(e, snapshot, ct), ToCompare(e.Target));
    }

    /// <summary>Šta verovatno nije u redu sa opisom signala. Čita se samo ono što je već opisano i, za adresu koja ne postoji, prva ispred nje.</summary>
    private async Task<List<DeviceHint>> HintsAsync(Equipment e, DeviceSnapshot s, CancellationToken ct)
    {
        var hints = new List<DeviceHint>(); if (!s.Online) return hints; var limits = Limits(e);
        foreach (var p in e.Points.Where(p => DeviceDoctor.Checked(p.Signal)))
        {
            if (s.Values.FirstOrDefault(v => v.Signal == p.Signal) is not { } value) continue;
            var words = value.Raw is { Length: > 0 } hex ? RegisterCodec.FromHex(hex) : null;
            if (value.Number is { } n && DeviceDoctor.Plausible(p.Signal, n, limits)) continue;
            var before = hints.Count; RegisterReading? near = null;
            if (p.Address > 0)
            {
                // Najčešća greška: uputstvo broji registre od jedan, a adresa na mreži ide od nule.
                var fix = DeviceDoctor.With(p, x => x.Address--); var probe = new Equipment { Protocol = e.Protocol, Target = e.Target, TargetId = e.TargetId, Host = e.Host, Port = e.Port, UnitId = e.UnitId, TimeoutMs = e.TimeoutMs, Points = new() { fix } };
                var read = await _gateway.ReadAsync(probe, null, ct); if (read.Online && read.Values.FirstOrDefault(v => v.Signal == p.Signal) is { Raw.Length: > 0 } found) near = new(fix, found.Number, RegisterCodec.FromHex(found.Raw));
                if (near?.Number is { } m && DeviceDoctor.Plausible(p.Signal, m, limits)) hints.Add(new(p.Signal, $"Na adresi za jedan manjoj stoji {F(m)}; uputstvo verovatno broji registre od jedan.", fix));
            }
            // Kada su moguća oba objašnjenja, navode se oba: koje je tačno vidi se na pokazivaču uređaja.
            if (words is not null && DeviceDoctor.Alternative(p, words, limits) is { } a) hints.Add(new(p.Signal, $"Vrednost nije moguća. Drugačije pročitana iznosi {F(a.Value)}; {Words(p, a.Fix)}.", a.Fix));
            if (hints.Count == before && near is not null && DeviceDoctor.Alternative(near.Fix, near.Words, limits) is { } b) hints.Add(new(p.Signal, $"Na adresi za jedan manjoj, drugačije pročitano, stoji {F(b.Value)}; {Words(p, b.Fix)}.", b.Fix));
            if (hints.Count > before) continue;
            hints.Add(new(p.Signal, value.Problem is null ? "Vrednost nije moguća. Proverite adresu i vrstu podatka u uputstvu uređaja." : "Signal se ne čita. Proverite adresu u uputstvu uređaja.", null));
        }
        return hints;
    }
    private sealed record RegisterReading(EquipmentPoint Fix, decimal? Number, ushort[] Words);
    private static string Words(EquipmentPoint was, EquipmentPoint now)
    {
        var parts = new List<string>(); if (was.Type != now.Type) parts.Add($"vrsta podatka {now.Type}"); if (was.Order != now.Order) parts.Add($"redosled bajtova {now.Order}"); if (was.Scale != now.Scale) parts.Add($"faktor {F(now.Scale)}"); return string.Join(", ", parts);
    }

    /// <summary>
    /// Čovek upisuje šta piše na pokazivaču uređaja; servis odmah čita uređaj i prihvata potvrdu samo kada se slaže. Za ruke, ostrva i rampe
    /// nema broja za poređenje, pa onaj ko potvrđuje opisuje šta je proverio.
    /// </summary>
    public async Task<Equipment> VerifyAsync(int id, VerifyInput input, CancellationToken ct = default)
    {
        var e = _store.Get<Equipment>(id); if (Missing(e) is { Count: > 0 } missing) throw TmsException.Conflict($"Nisu opisani svi signali: {string.Join(", ", missing)}.");
        var s = await _gateway.ReadAsync(e, Density(e), ct); if (!s.Online) throw new TmsException(s.Error ?? "Uređaj se ne javlja.", 503);
        var notes = new List<string>();
        foreach (var signal in ToCompare(e.Target))
        {
            var seen = input.Seen.FirstOrDefault(x => x.Signal == signal)?.Value ?? throw new TmsException("Upišite sve vrednosti sa pokazivača uređaja."); var v = s.Values.FirstOrDefault(x => x.Signal == signal);
            if (v?.Number is not { } read) throw TmsException.Conflict($"Signal {signal} se ne čita: {v?.Problem ?? "nema vrednosti"}");
            if (Math.Abs(read - seen) > Tolerance(signal, seen)) throw TmsException.Conflict($"Ne slaže se {signal}: servis čita {F(read)}, a na pokazivaču je {F(seen)}. Uređaj nije potvrđen.");
            notes.Add($"{signal}: {F(read)} / {F(seen)}");
        }
        if (notes.Count == 0 || !string.IsNullOrWhiteSpace(input.Note)) { Guard.Required(input.Note, "Šta je provereno"); notes.Add(input.Note!.Trim()); }
        if (s.Values.FirstOrDefault(v => v.Problem is not null) is { } bad) throw TmsException.Conflict($"Signal {bad.Signal} se ne čita: {bad.Problem}");
        var before = Audit.Copy(e); e.VerifiedUtc = _journal.Now; e.VerifiedBy = _journal.Operator; e.VerifiedNote = string.Join("; ", notes); if (e.VerifiedNote.Length > 1000) e.VerifiedNote = e.VerifiedNote[..1000]; _audit.Updated(before, e); _gateway.Changed(id);
        _journal.Write(LogCategory.Operator, $"Uređaj {e.Name} je proveren i pušten u rad."); return e;
    }
    public Equipment Suspend(int id) { var e = _store.Get<Equipment>(id); if (e.VerifiedUtc is null) return e; var before = Audit.Copy(e); e.VerifiedUtc = null; e.VerifiedBy = e.VerifiedNote = null; _audit.Updated(before, e); _gateway.Changed(id); _journal.Write(LogCategory.Operator, $"Uređaj {e.Name} je povučen iz rada."); return e; }

    /// <summary>Upisuje opis signala iz prihvaćenog predloga: navedeni signali se zamenjuju, ostali ostaju.</summary>
    public int ApplyPoints(PointsPayload input)
    {
        var old = _store.Get<Equipment>(input.EquipmentId); if (input.Points is not { Count: > 0 }) throw new TmsException("Predlog nema nijedan signal.");
        if (old.Protocol != DeviceProtocol.ModbusTcp) throw new TmsException("Signali se opisuju samo za Modbus uređaje; ostali ih imaju ugrađene."); var names = input.Points.Select(p => p.Signal).ToHashSet();
        var e = Audit.Copy(old); e.Points = old.Points.Where(p => !names.Contains(p.Signal)).Concat(input.Points).ToList(); return Save(e).Id;
    }

    /// <summary>Od pročitane tabele pravi predlog opisa signala; sve što nije sigurno piše uz njega.</summary>
    public Draft Draft(int equipmentId, ReadRegisters read)
    {
        var e = _store.Get<Equipment>(equipmentId); var known = _gateway.Signals(e.Target, e.Protocol).ToDictionary(s => s.Signal, StringComparer.OrdinalIgnoreCase); var points = new List<EquipmentPoint>(); var findings = new List<string>();
        foreach (var r in read.Points)
        {
            if (!known.TryGetValue(r.Signal.Trim(), out var s)) { findings.Add($"Signal {r.Signal} ne postoji za ovu vrstu opreme i preskočen je."); continue; }
            if (points.Any(p => p.Signal == s.Signal)) { findings.Add($"Signal {s.Signal} je naveden više puta; uzet je prvi."); continue; }
            var area = r.Area.Trim().ToLowerInvariant() switch { "input" => RegisterArea.Input, "coil" => RegisterArea.Coil, "discrete" => RegisterArea.Discrete, _ => RegisterArea.Holding }; var (place, address) = RegisterTable.Resolve(r.Address, area, r.Addressing == "one");
            var p = new EquipmentPoint { Signal = s.Signal, Area = place, Address = address, Length = r.Length, Scale = r.Scale == 0 ? 1 : r.Scale };
            if (Enum.TryParse<PointType>(r.Type.Trim(), true, out var type) && Enum.IsDefined(type)) p.Type = type; else { p.Type = s.Type == "String" ? PointType.Text : s.Type == "Bool" ? PointType.Bool : place is RegisterArea.Coil or RegisterArea.Discrete ? PointType.Bool : PointType.Float32; findings.Add($"{s.Signal}: vrsta podatka ne piše; uzeto je {p.Type}."); }
            if (Enum.TryParse<WordOrder>(r.WordOrder.Trim(), true, out var order) && Enum.IsDefined(order)) p.Order = order; else if (RegisterCodec.Words(p) is 2 or 4 && p.Type != PointType.Text) findings.Add($"{s.Signal}: redosled bajtova ne piše; uzet je ABCD, a očitavanje će pokazati da li je tačan.");
            if (RegisterTable.Unit(s.Signal, r.Unit) is { } u) { p.Scale *= u.Scale; p.Offset = u.Offset; } else findings.Add($"{s.Signal}: jedinica {r.Unit} nije poznata; upišite faktor.");
            points.Add(p);
        }
        foreach (var s in known.Values.Where(s => s.Required && points.All(p => p.Signal != s.Signal) && e.Points.All(p => p.Signal != s.Signal))) findings.Add($"{s.Signal}: nije nađeno, a potrebno je.");
        if (!string.IsNullOrWhiteSpace(read.Unclear)) findings.Add(read.Unclear.Trim());
        return new Draft(AiProposalKind.DevicePoints, $"Opis signala: {e.Name}", $"Pročitano signala: {points.Count}", new PointsPayload(e.Id, points), findings);
    }
    /// <summary>Isto bez modela: iz nalepljene tabele uzima redove u kojima piše i poznat signal i adresa.</summary>
    public Draft? ReadTable(int equipmentId, string text)
    {
        var e = _store.Get<Equipment>(equipmentId); var rows = RegisterTable.Read(text, _gateway.Signals(e.Target, e.Protocol).Select(s => s.Signal).ToList());
        return rows.Count == 0 ? null : Draft(equipmentId, new ReadRegisters(rows.Select(r => new ReadPoint(r.Signal, r.Area, r.Address, r.Addressing, r.Type, r.WordOrder, r.Scale, r.Unit, r.Length)).ToList(), ""));
    }
    /// <summary>Opis uređaja i signala koji se traže, kao činjenice uz uputstvo koje model čita.</summary>
    public string Describe(int equipmentId)
    {
        var e = _store.Get<Equipment>(equipmentId); if (e.Protocol != DeviceProtocol.ModbusTcp) throw new TmsException("Signali se opisuju samo za Modbus uređaje; ostali ih imaju ugrađene.");
        return $"Uređaj: {e.Name}\nTraženi signali (naziv, vrsta, značenje):\n" + string.Join('\n', _gateway.Signals(e.Target, e.Protocol).Select(s => $"- {s.Signal} ({s.Type}{(s.Required ? ", obavezan" : "")}): {s.Description}"));
    }
}

/// <summary>Da li priključak radi sa stvarnom opremom.</summary>
public interface IPortModes { bool Live(string port); }
