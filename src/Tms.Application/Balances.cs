using Microsoft.Extensions.Options;
using Tms.Domain;
using Tms.Domain.Rules;

namespace Tms.Application;

public class BalanceClock { public DateTime? NextCheckUtc { get; set; } }
public record MaterialBalance(int MaterialId, string Material, decimal Opening, decimal In, decimal Out, decimal Closing, decimal Difference, decimal Allowed, bool Exceeded, int Unmeasured);
public record BalanceDay(DateOnly Day, bool Closed, List<DailyBalance> Tanks, List<MaterialBalance> Materials);
public enum PatternKind { Meter, Receipts, Time, Temperature }
/// <param name="Slope">Merilo i prijem: % količine. Vreme: litara dnevno. Temperatura: 1 znači da zapremina uopšte nije svedena na 15 °C.</param>
public record BalancePattern(PatternKind Kind, int? MeterId, string? Meter, decimal Slope, decimal Explained);
public record BalanceTrend(int TankId, string Tank, List<DailyBalance> Days, decimal Total, int Streak, List<BalancePattern> Patterns, decimal? LitersPerDegree);

/// <summary>
/// Dnevni bilans: za svaki rezervoar poredi ono što je izmereno sa onim što je kroz njega prošlo i kaže zbog čega se razlikuju.
/// Računa se iz merenja rezervoara, transakcija i prepumpavanja koji se ionako vode; ništa se ne unosi dvaput.
/// </summary>
public class BalanceService
{
    /// <summary>Koliko posle ponoći se dan zaključuje, da stignu listići točenja koja su preko ponoći bila u toku.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(30);
    /// <summary>Koliko staro merenje sme da važi kao stanje na početku dana.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(2);
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly Audit _audit; private readonly TerminalService _terminal; private readonly OwnershipService _ownership; private readonly Directory _dir; private readonly BalanceClock _clock; private readonly TmsOptions _options;
    private readonly OutboundService _outbound;
    public BalanceService(ITmsStore store, Journal journal, Audit audit, TerminalService terminal, OwnershipService ownership, Directory dir, BalanceClock clock, IOptions<TmsOptions> options, OutboundService outbound)
    { _outbound = outbound; _store = store; _journal = journal; _audit = audit; _terminal = terminal; _ownership = ownership; _dir = dir; _clock = clock; _options = options.Value; }

    private DateTime Start(DateOnly day) => _terminal.ToUtc(day.ToDateTime(TimeOnly.MinValue));
    private DateOnly Today => DateOnly.FromDateTime(_terminal.ToLocal(_journal.Now));
    private static bool Physical(StockMovementKind k) => k is StockMovementKind.Receipt or StockMovementKind.Return or StockMovementKind.Dispatch or StockMovementKind.TransferIn or StockMovementKind.TransferOut;

    // ---------- Pravila ----------
    public List<BalanceRule> Rules() => _store.Set<BalanceRule>().OrderBy(r => r.Id).ToList();
    public BalanceRule RuleFor(Tank tank)
    {
        var rules = Rules();
        return rules.FirstOrDefault(r => r.TankId == tank.Id) ?? rules.FirstOrDefault(r => r.TankId is null && r.MaterialId == tank.MaterialId) ?? rules.FirstOrDefault(r => r.TankId is null && r.MaterialId is null) ?? new BalanceRule();
    }
    public BalanceRule Save(BalanceRule r)
    {
        if (r.TankId is not null) { _store.Get<Tank>(r.TankId.Value); r.MaterialId = null; } else if (r.MaterialId is not null) _store.Get<Material>(r.MaterialId.Value);
        if (r.AllowanceL < 0 || r.AllowancePercent < 0 || r.StandingLossPermille < 0 || r.FillingLossPermille < 0) throw new TmsException("Dozvoljena razlika ne može biti negativna.");
        if (_store.Set<BalanceRule>().Any(x => x.Id != r.Id && x.TankId == r.TankId && x.MaterialId == r.MaterialId)) throw TmsException.Conflict("Za isti rezervoar ili materijal već postoji pravilo.");
        if (r.Id == 0) { _store.Add(r); _audit.Created(r); return r; }
        var old = _store.Get<BalanceRule>(r.Id); Concurrency.Check(old, r.Version);
        var changes = Audit.Diff(old, r); _store.Update(r); var saved = _store.Get<BalanceRule>(r.Id); _audit.Updated(saved, changes);
        return saved;
    }
    public void DeleteRule(int id) { var r = _store.Get<BalanceRule>(id); _audit.Deleted(r); _store.Remove(r); }

    // ---------- Računanje ----------
    /// <summary>Roba koja je stvarno prošla kroz rezervoar. <paramref name="MeterRatio"/>: stvarno prema pokazanom na merilu.</summary>
    private sealed record Flow(int TankId, DateTime Start, DateTime End, decimal Quantity, string Reference, int? MeterId, string? Meter, decimal MeterRatio)
    {
        /// <summary>Deo koji pripada periodu; točenje koje je u trenutku merenja bilo u toku deli se srazmerno vremenu.</summary>
        public decimal Within(DateTime from, DateTime to)
        {
            if (End <= Start) return End > from && End <= to ? Quantity : 0;
            var overlap = (decimal)(Min(End, to) - Max(Start, from)).Ticks;
            return overlap <= 0 ? 0 : Math.Round(Quantity * overlap / (End - Start).Ticks, 1);
        }
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    }

    /// <summary>Sve što je potrebno za jedan dan, pročitano jednom za sve rezervoare.</summary>
    private sealed class Window
    {
        public required DateOnly Day; public required DateTime From; public required DateTime To;
        public required List<Flow> Flows; public required List<StockMovement> Booked;
        public required List<(int TankId, StockMovementKind Kind, DateTime At, decimal Quantity)> Pending;
        public required List<BulkMovement> Bulk; public required List<Shipment> Receipts; public required List<TankTransfer> Transfers;
    }

    private Window Read(DateOnly day)
    {
        DateTime from = Start(day), to = Start(day.AddDays(1)), early = from.AddHours(-24), late = to.AddHours(24);
        var tx = _store.Set<Transaction>().Where(t => t.EndedUtc >= early && t.StartedUtc < late).ToList();
        var ids = tx.Select(t => t.ShipmentId).ToHashSet(); var shipments = _store.Set<Shipment>().Where(s => ids.Contains(s.Id)).ToList().ToDictionary(s => s.Id);
        var products = _store.Set<Product>().ToDictionary(p => p.Id); var arms = _store.Set<Arm>().ToDictionary(a => a.Id);
        var meters = _store.Set<Meter>().Where(m => m.ArmId != null && m.Active).ToList().GroupBy(m => m.ArmId!.Value).ToDictionary(g => g.Key, g => g.First());
        var calibrations = _store.Set<MeterCalibration>().ToList().ToLookup(c => c.MeterId);
        // Sledeće baždarenje kaže kako je merilo stvarno radilo; dok ga nema, važi ono što je na prethodnom ostalo neispravljeno.
        decimal Ratio(Meter m, DateTime at) => calibrations[m.Id].Where(c => c.AtUtc > at).MinBy(c => c.AtUtc)?.Ratio
            ?? (calibrations[m.Id].Where(c => c.AtUtc <= at).MaxBy(c => c.AtUtc) is { FactorAfter: > 0 } c ? c.FactorBefore * c.Ratio / c.FactorAfter : 1m);
        var flows = new List<Flow>();
        void Add(Transaction t, int tankId, decimal quantity)
        {
            if (quantity == 0) return;
            var m = t.Manual || t.ArmId is not { } arm ? null : meters.GetValueOrDefault(arm);
            flows.Add(new Flow(tankId, t.StartedUtc, t.EndedUtc, quantity, shipments.GetValueOrDefault(t.ShipmentId)?.Number ?? t.Reference, m?.Id, m?.Name, m is null ? 1m : Ratio(m, t.EndedUtc)));
        }
        foreach (var t in tx.Where(t => t.Direction == TransactionDirection.Dispatch))
        {
            if (t.Draws.Count + t.Unassigned.Count > 0)
            { foreach (var g in t.Draws.Concat(t.Unassigned).Where(d => d.TankId != 0).GroupBy(d => d.TankId)) Add(t, g.Key, -g.Sum(d => d.Quantity)); continue; }
            // Vagoni: merilo je robu propustilo, a zaliha se skida tek po vagi.
            if (t.Reversed || t.ProductId is not { } pid || t.ArmId is not { } armId || !products.TryGetValue(pid, out var product) || !arms.TryGetValue(armId, out var a)) continue;
            foreach (var c in product.Components.Where(c => !c.IsAdditive)) if (a.Tanks.FirstOrDefault(x => x.MaterialId == c.MaterialId)?.TankId is { } tank) Add(t, tank, -Math.Round(t.NetVolumeL15 * c.Percent / 100m, 1));
        }
        var receiptIds = tx.Where(t => t.Direction == TransactionDirection.Receipt && !t.Reversed).Select(t => t.ShipmentId).ToHashSet();
        var lots = _store.Set<Sublot>().Where(s => s.CreatedUtc >= early && s.CreatedUtc < late && (s.Kind == SublotKind.Receipt || s.Kind == SublotKind.Return) || s.ShipmentId != null && receiptIds.Contains(s.ShipmentId.Value)).ToList();
        foreach (var g in tx.Where(t => t.Direction == TransactionDirection.Receipt && !t.Reversed && t.TankId is not null).GroupBy(t => (t.ShipmentId, t.TankId, Own: t.ShipmentId == 0 ? t.Id : 0)))
        {
            // Kod vagona je merodavna vaga: čim je prijem proknjižen, merilo služi samo da se zna kada je roba ušla.
            decimal metered = g.Sum(t => t.NetVolumeL15), posted = g.Key.Own != 0 ? 0 : lots.Where(l => l.ShipmentId == g.Key.ShipmentId && l.TankId == g.Key.TankId).Sum(l => l.ReceivedQuantity);
            foreach (var t in g) Add(t, g.Key.TankId!.Value, posted > 0 && metered > 0 ? Math.Round(t.NetVolumeL15 * posted / metered, 1) : t.NetVolumeL15);
        }
        // Prijem bez mernog listića (aditivi): roba je ušla kada je i proknjižena.
        var bulkIds = tx.Where(t => t.ShipmentId == 0).Select(t => t.Id).ToHashSet();
        foreach (var l in lots.Where(l => (l.ShipmentId is null || !receiptIds.Contains(l.ShipmentId.Value)) && !(l.SourceTransactionId is { } source && bulkIds.Contains(source)))) flows.Add(new Flow(l.TankId, l.CreatedUtc, l.CreatedUtc, l.ReceivedQuantity, l.Number, null, null, 1m));
        var transfers = _store.Set<TankTransfer>().Where(t => t.Status == TransferStatus.Completed && t.EndedUtc >= early && t.StartedUtc < late).ToList();
        foreach (var t in transfers)
        {
            var start = t.StartedUtc ?? t.EndedUtc!.Value; var q = t.TransferredQuantity ?? 0;
            flows.Add(new Flow(t.SourceTankId, start, t.EndedUtc!.Value, -q, t.Number, null, null, 1m)); flows.Add(new Flow(t.DestinationTankId, start, t.EndedUtc!.Value, q, t.Number, null, null, 1m));
        }
        // Prijem iz prepumpavanja je u prometu pod brojem sublot-a; ovde se vodi pod brojem transfera, kao i izdavanje.
        var created = transfers.Where(t => t.CreatedSublotId is not null).Select(t => (_store.Find<Sublot>(t.CreatedSublotId)?.Number, t.Number)).Where(x => x.Item1 is not null).ToDictionary(x => x.Item1!, x => x.Item2);
        var booked = _ownership.Movements(early, late).Where(m => Physical(m.Kind)).Select(m => m.Kind == StockMovementKind.TransferIn && created.TryGetValue(m.Reference, out var number) ? m with { Reference = number } : m).ToList();
        return new Window
        {
            Day = day, From = from, To = to, Flows = flows, Booked = booked, Transfers = transfers, Bulk = _store.Set<BulkMovement>().Where(m => m.StartedUtc < late && (m.EndedUtc == null || m.EndedUtc >= early)).ToList(),
            Pending = tx.Where(t => t.Direction == TransactionDirection.Dispatch).SelectMany(t => t.Unassigned.Where(u => u.TankId != 0).Select(u => (u.TankId, StockMovementKind.Dispatch, t.EndedUtc, -u.Quantity))).ToList(),
            Receipts = shipments.Values.Where(s => s.Type is ShipmentType.TruckReceipt or ShipmentType.RailReceipt or ShipmentType.Return && s.StartMeasurement is not null && s.EndMeasurement is not null).ToList()
        };
    }

    private decimal Normal(Tank tank, decimal volume, decimal temperature) => TankVolume.At15(_options, _store.Find<Material>(tank.MaterialId), volume, temperature);

    private DailyBalance Compute(Tank tank, Window w)
    {
        var b = new DailyBalance { TankId = tank.Id, MaterialId = tank.MaterialId, Day = w.Day, Status = BalanceStatus.NoMeasurement };
        var oldest = w.From - MaxAge;
        var opening = _store.Set<TankSnapshot>().Where(s => s.TankId == tank.Id && s.AtUtc <= w.From && s.AtUtc >= oldest).OrderByDescending(s => s.AtUtc).ThenByDescending(s => s.Id).FirstOrDefault()
            ?? _store.Set<TankSnapshot>().Where(s => s.TankId == tank.Id && s.AtUtc > w.From && s.AtUtc < w.To).OrderBy(s => s.AtUtc).ThenBy(s => s.Id).FirstOrDefault();
        var closing = opening is null ? null : _store.Set<TankSnapshot>().Where(s => s.TankId == tank.Id && s.AtUtc > opening.AtUtc && s.AtUtc <= w.To).OrderByDescending(s => s.AtUtc).ThenByDescending(s => s.Id).FirstOrDefault();
        // Bez merenja bilansa nema, ali se promet i tada vidi.
        DateTime from = opening?.AtUtc ?? w.From, to = closing?.AtUtc ?? w.To;
        var booked = w.Booked.Where(m => m.TankId == tank.Id).Select(m => (m.Kind, At: m.AtUtc, m.Quantity)).Concat(w.Pending.Where(p => p.TankId == tank.Id).Select(p => (p.Kind, p.At, p.Quantity))).Where(m => m.At > from && m.At <= to).ToList();
        decimal Sum(StockMovementKind k) => booked.Where(m => m.Kind == k).Sum(m => m.Quantity);
        b.Receipts = Sum(StockMovementKind.Receipt); b.Returns = Sum(StockMovementKind.Return); b.TransferIn = Sum(StockMovementKind.TransferIn); b.Dispatches = -Sum(StockMovementKind.Dispatch); b.TransferOut = -Sum(StockMovementKind.TransferOut);
        var rule = RuleFor(tank); var throughput = b.Receipts + b.Returns + b.TransferIn + b.Dispatches + b.TransferOut;
        b.Allowed = Math.Round(Math.Max(rule.AllowanceL, 0) + throughput * rule.AllowancePercent / 100m, 0);
        if (opening is null || closing is null) return b;
        decimal v0 = Normal(tank, opening.VolumeL, opening.TemperatureC), v1 = Normal(tank, closing.VolumeL, closing.TemperatureC);
        b.OpeningUtc = from; b.ClosingUtc = to; b.OpeningL = v0; b.ClosingL = v1; b.OpeningTemperatureC = opening.TemperatureC; b.ClosingTemperatureC = closing.TemperatureC;
        b.BookedL = closing.BookedL - closing.UnassignedL; b.BookDifference = v1 - b.BookedL;
        var net = booked.Sum(m => m.Quantity); b.Difference = Math.Round(v1 - v0 - net, 1);

        // ---------- Zbog čega ----------
        var flows = w.Flows.Where(f => f.TankId == tank.Id).ToList();
        void Part(LossCause cause, decimal quantity, string? reference) { quantity = Math.Round(quantity, 1); if (quantity != 0) b.Parts.Add(new LossPart { Cause = cause, Quantity = quantity, Reference = reference }); }
        decimal MeterError(DateTime a, DateTime z) => flows.Sum(f => f.Within(a, z) * (f.MeterRatio - 1));
        foreach (var g in flows.Where(f => f.MeterRatio != 1m).GroupBy(f => f.Meter)) Part(LossCause.Meter, g.Sum(f => f.Within(from, to) * (f.MeterRatio - 1)), g.Key);
        // Zapisi koji se poklapaju daju nulu; ostaje ono što je prošlo a nije proknjiženo, ili je bilo u toku baš u trenutku merenja.
        var byReference = flows.GroupBy(f => f.Reference).ToDictionary(g => g.Key, g => g.Sum(f => f.Within(from, to)));
        foreach (var g in w.Booked.Where(m => m.TankId == tank.Id && m.AtUtc > from && m.AtUtc <= to).GroupBy(m => m.Reference)) byReference[g.Key] = byReference.GetValueOrDefault(g.Key) - g.Sum(m => m.Quantity);
        foreach (var t in _store.Set<Transaction>().Where(t => t.EndedUtc > from && t.EndedUtc <= to && t.PendingAssignment).ToList())
            if (t.Unassigned.Where(u => u.TankId == tank.Id).Sum(u => u.Quantity) is > 0 and var q && _store.Find<Shipment>(t.ShipmentId)?.Number is { } number) byReference[number] = byReference.GetValueOrDefault(number) + q;
        foreach (var (reference, quantity) in byReference) if (Math.Abs(quantity) >= 1) Part(LossCause.Unposted, quantity, reference);
        // Prijem i prepumpavanje imaju svoje mere na početku i kraju, pa se vidi da li je razlika nastala baš tada.
        var operations = w.Receipts.Where(s => (s.MeasuredTankId ?? s.Segments.FirstOrDefault()?.TankId) == tank.Id).Select(s => (Cause: LossCause.Receipt, s.Number, Start: s.StartMeasurement!, End: s.EndMeasurement!))
            .Concat(w.Transfers.Where(t => t.SourceTankId == tank.Id && t.SourceStart is not null && t.SourceEnd is not null).Select(t => (Cause: LossCause.Transfer, t.Number, Start: t.SourceStart!, End: t.SourceEnd!)))
            .Concat(w.Transfers.Where(t => t.DestinationTankId == tank.Id && t.DestinationStart is not null && t.DestinationEnd is not null).Select(t => (Cause: LossCause.Transfer, t.Number, Start: t.DestinationStart!, End: t.DestinationEnd!)))
            .Concat(w.Bulk.Where(m => m.TankId == tank.Id && m.Status == BulkStatus.Completed && m.Direction == TransactionDirection.Receipt && m.Start is not null && m.End is not null).Select(m => (Cause: LossCause.Receipt, m.Number, Start: m.Start!, End: m.End!)))
            .Where(o => o.Start.AtUtc >= from && o.End.AtUtc <= to && o.End.AtUtc > o.Start.AtUtc).OrderBy(o => o.Start.AtUtc);
        var until = DateTime.MinValue;
        foreach (var o in operations)
        {
            if (o.Start.AtUtc < until) continue;      // preklapaju se: razlika se ne sme brojati dvaput
            until = o.End.AtUtc;
            var gap = Normal(tank, o.End.VolumeL, o.End.TemperatureC) - Normal(tank, o.Start.VolumeL, o.Start.TemperatureC) - flows.Sum(f => f.Within(o.Start.AtUtc, until));
            Part(o.Cause, gap - MeterError(o.Start.AtUtc, until), o.Number);
        }
        Part(LossCause.Evaporation, -((v0 + v1) / 2 * rule.StandingLossPermille / 1000m / 30m * (decimal)(to - from).TotalDays + b.Receipts * rule.FillingLossPermille / 1000m), null);
        // Brod ili cevovod još traje: količina se knjiži tek na kraju, pa je ostatak za sada roba u dolasku ili odlasku, a ne gubitak.
        if (w.Bulk.FirstOrDefault(m => m.TankId == tank.Id && m.Status == BulkStatus.InProgress && m.StartedUtc < to) is { } running) Part(LossCause.Unposted, b.Difference.Value - b.Parts.Sum(p => p.Quantity), running.Number);
        Part(LossCause.Unexplained, b.Difference.Value - b.Parts.Sum(p => p.Quantity), null);
        // Knjiženje u drugom trenutku nije gubitak, pa ne sme ni da prekorači granicu.
        b.Status = Math.Abs(b.Difference.Value - b.Parts.Where(p => p.Cause == LossCause.Unposted).Sum(p => p.Quantity)) > b.Allowed ? BalanceStatus.Exceeded : BalanceStatus.Ok;
        return b;
    }

    // ---------- Zaključivanje ----------
    /// <summary>Dan po rezervoarima i materijalima. Dan koji još nije zaključen računa se do poslednjeg merenja i ne čuva se.</summary>
    public BalanceDay Get(DateOnly day)
    {
        if (day > Today) throw new TmsException("Dan još nije počeo.");
        var stored = _store.Set<DailyBalance>().Where(b => b.Day == day).ToList(); var closed = stored.Count > 0;
        if (!closed) { var w = Read(day); stored = Tanks().Select(t => Compute(t, w)).ToList(); }
        stored = stored.OrderBy(b => b.TankId).ToList();
        return new BalanceDay(day, closed, stored, stored.GroupBy(b => b.MaterialId).Select(g =>
        {
            var measured = g.Where(b => b.Difference is not null).ToList(); decimal difference = measured.Sum(b => b.Difference!.Value), allowed = measured.Sum(b => b.Allowed), timing = measured.SelectMany(b => b.Parts).Where(p => p.Cause == LossCause.Unposted).Sum(p => p.Quantity);
            return new MaterialBalance(g.Key, _dir.Name<Material>(g.Key), measured.Sum(b => b.OpeningL!.Value), measured.Sum(b => b.Receipts + b.Returns), measured.Sum(b => b.Dispatches), measured.Sum(b => b.ClosingL!.Value), difference, allowed, Math.Abs(difference - timing) > allowed, g.Count() - measured.Count);
        }).ToList());
    }
    private List<Tank> Tanks() => _store.Set<Tank>().Where(t => t.InService).OrderBy(t => t.Id).ToList();

    /// <summary>Zaključuje dan: pregledani rezervoari ostaju kakvi jesu, ostali se računaju ponovo.</summary>
    public BalanceDay Close(DateOnly day)
    {
        if (day >= Today) throw TmsException.Conflict("Dan se zaključuje kada prođe.");
        var w = Read(day); var old = _store.Set<DailyBalance>().Where(b => b.Day == day).ToList().ToDictionary(b => b.TankId);
        foreach (var tank in Tanks())
        {
            var known = old.GetValueOrDefault(tank.Id);
            if (known?.Status == BalanceStatus.Reviewed) continue;
            var b = Compute(tank, w);
            if (known is null) _store.Add(b); else { b.Id = known.Id; b.Version = known.Version; _store.Update(b); }
            if (b.Status == BalanceStatus.Exceeded && known?.Status != BalanceStatus.Exceeded)
            {
                var text = $"Dnevni bilans {day:yyyy-MM-dd}, rezervoar {tank.Name}: razlika {b.Difference:0} L prelazi dozvoljenih {b.Allowed:0} L.";
                _journal.Write(LogCategory.Stock, text);
                // Javlja se samo poslednji dan: pri nadoknadi posle zastoja stari dani bi stigli svi odjednom.
                if (day == Today.AddDays(-1)) _outbound.Internal(NotificationKind.BalanceExceeded, $"Bilans {tank.Name}: razlika {b.Difference:0} L", new[] { text }, new { day, tank = tank.Name, differenceL = b.Difference, allowedL = b.Allowed }, $"balance-{tank.Id}-{day:yyyyMMdd}");
            }
        }
        return Get(day);
    }

    /// <summary>Merilo je baždareno: dani od prethodnog baždarenja računaju se ponovo, jer se sada zna koliko je merilo grešilo.</summary>
    public int Recalculate(DateTime fromUtc)
    {
        var oldest = Today.AddDays(-60); var from = fromUtc < _journal.Now.AddDays(-60) ? oldest : DateOnly.FromDateTime(_terminal.ToLocal(fromUtc));
        var days = _store.Set<DailyBalance>().Where(b => b.Day >= from && b.Status != BalanceStatus.Reviewed).Select(b => b.Day).Distinct().ToList();
        foreach (var d in days) Close(d);
        return days.Count;
    }

    /// <summary>Iz takta servisa: posle ponoći zaključuje prethodni dan, a posle zastoja i dane koji su ostali otvoreni, po jedan u jednom taktu.</summary>
    public void Tick()
    {
        var now = _journal.Now;
        if (now < _clock.NextCheckUtc) return;
        _clock.NextCheckUtc = now.AddMinutes(5);
        if (_store.Set<Tank>().Any() is false) return;
        var last = DateOnly.FromDateTime(_terminal.ToLocal(now - Grace)).AddDays(-1);
        var closed = _store.Set<DailyBalance>().OrderByDescending(b => b.Day).Select(b => (DateOnly?)b.Day).FirstOrDefault();
        if (closed >= last) return;
        if (_store.Set<TankSnapshot>().OrderBy(s => s.AtUtc).Select(s => (DateTime?)s.AtUtc).FirstOrDefault() is not { } first) return;
        var next = closed?.AddDays(1) ?? DateOnly.FromDateTime(_terminal.ToLocal(first)); if (next < last.AddDays(-31)) next = last.AddDays(-31);
        if (next > last) return;
        Close(next);
        if (next < last) _clock.NextCheckUtc = now;
    }

    public DailyBalance Review(int id, LossCause cause, string? note)
    {
        var b = _store.Get<DailyBalance>(id);
        if (b.Status == BalanceStatus.NoMeasurement) throw TmsException.Conflict("Dan nema merenja, pa nema ni razlike za pregled.");
        if (cause == LossCause.Unexplained && string.IsNullOrWhiteSpace(note)) throw new TmsException("Kada uzrok nije poznat, napišite šta je provereno.");
        var before = Audit.Copy(b);
        b.Status = BalanceStatus.Reviewed; b.ReviewCause = cause; b.ReviewNote = note?.Trim(); b.ReviewedBy = _journal.Operator; b.ReviewedUtc = _journal.Now;
        _audit.Updated(before, b);
        return b;
    }

    public List<DailyBalance> Open(int take = 100) => _store.Set<DailyBalance>().Where(b => b.Status == BalanceStatus.Exceeded).OrderByDescending(b => b.Day).ThenBy(b => b.TankId).Take(take).ToList();

    /// <summary>Razlika kroz dane i šta ona prati: promet nekog merila, prijem, prosto vreme (curenje, isparenje) ili temperaturu.</summary>
    public BalanceTrend Trend(int tankId, int days = 30)
    {
        var tank = _store.Get<Tank>(tankId); days = Math.Clamp(days, LossAnalysis.MinDays, 366); var from = Today.AddDays(-days);
        var list = _store.Set<DailyBalance>().Where(b => b.TankId == tankId && b.Day >= from).OrderBy(b => b.Day).ToList(); var measured = list.Where(b => b.Difference is not null).ToList();
        var material = _store.Find<Material>(tank.MaterialId); var alpha = material is null ? 0 : Expansion.Alpha(material.Group, material.Density15);
        var meters = _store.Set<Meter>().Where(m => m.ArmId != null).ToList(); var byArm = meters.GroupBy(m => m.ArmId!.Value).ToDictionary(g => g.Key, g => g.First());
        List<BalancePattern> patterns = new();
        if (measured.Count >= LossAnalysis.MinDays)
        {
            DateTime a = Start(measured[0].Day), z = Start(measured[^1].Day.AddDays(1));
            var tx = _store.Set<Transaction>().Where(t => !t.Manual && t.EndedUtc >= a && t.EndedUtc < z).ToList().SelectMany(t => t.Direction == TransactionDirection.Receipt ? (t.TankId == tankId && !t.Reversed ? new[] { (t.EndedUtc, t.ArmId, Quantity: t.NetVolumeL15) } : Array.Empty<(DateTime, int?, decimal)>())
                : new[] { (t.EndedUtc, t.ArmId, Quantity: t.Draws.Concat(t.Unassigned).Where(d => d.TankId == tankId).Sum(d => d.Quantity)) }).Where(x => x.Item3 != 0).ToList();
            var input = measured.Select(b =>
            {
                var drivers = new Dictionary<string, decimal> { ["time"] = 1, ["receipts"] = b.Receipts };
                foreach (var g in tx.Where(x => x.Item1 > b.OpeningUtc && x.Item1 <= b.ClosingUtc && x.Item2 is { } arm && byArm.ContainsKey(arm)).GroupBy(x => byArm[x.Item2!.Value].Id)) drivers[$"meter:{g.Key}"] = g.Sum(x => x.Item3);
                // Koliko bi se zapremina promenila samo zbog temperature, ako je merač ne svodi na 15 °C.
                if (b.OpeningTemperatureC is { } t0 && b.ClosingTemperatureC is { } t1) drivers["temperature"] = Math.Round(b.OpeningL!.Value * alpha * (t1 - t0), 1);
                return new LossDay(b.Difference!.Value - b.Parts.Where(p => p.Cause != LossCause.Unexplained).Sum(p => p.Quantity), drivers);
            }).ToList();
            patterns = LossAnalysis.Patterns(input).Take(3).Select(p => p.Driver switch
            {
                "time" => new BalancePattern(PatternKind.Time, null, null, Math.Round(p.Slope, 1), p.Explained), "receipts" => new BalancePattern(PatternKind.Receipts, null, null, Math.Round(p.Slope * 100m, 3), p.Explained),
                "temperature" => new BalancePattern(PatternKind.Temperature, null, null, Math.Round(p.Slope, 2), p.Explained),
                var m => new BalancePattern(PatternKind.Meter, int.Parse(m[6..]), meters.First(x => x.Id == int.Parse(m[6..])).Name, Math.Round(p.Slope * 100m, 3), p.Explained)
            }).ToList();
        }
        return new BalanceTrend(tankId, tank.Name, list, measured.Sum(b => b.Difference!.Value), LossAnalysis.Streak(measured.Select(b => b.Difference!.Value)), patterns, measured.Count == 0 ? null : Math.Round(measured[^1].ClosingL!.Value * alpha, 0));
    }
}
