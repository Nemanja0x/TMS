namespace Tms.Domain.Planning;

// Ulaz u račun plana. Ovo su kopije podataka, a ne živi zapisi: „šta ako“ menja samo njih, pa ništa u skladištu ne može da se promeni.

public sealed record PlanDay(DateOnly Day, DateTime StartUtc, DateTime EndUtc, DateTime WorkFromUtc, DateTime WorkToUtc);
public sealed record PlanTank(int Id, string Name, int MaterialId, int OwnerId, decimal CapacityL, decimal StockL, bool InService, bool Commingled, bool Released);
public sealed record PlanArm(int Id, string Name, int BayId, IReadOnlyList<int> TankIds, IReadOnlyList<int> MaterialIds, bool Working);
/// <param name="Vehicles">Koliko vozila staje na ostrvo u isto vreme.</param>
public sealed record PlanBay(int Id, string Name, int Vehicles, bool Working);
/// <param name="DoneTodayL">Koliko je danas već otpremljeno; ostatak dana se umanjuje za to.</param>
/// <param name="UndatedInL">Naručeno, a bez najavljenog dolaska; ne ulazi u stanje unapred.</param>
public sealed record PlanGoods(int MaterialId, string Name, DemandForecast Forecast, decimal DoneTodayL, decimal SafetyL, int? LeadDays, decimal? LotL, decimal UndatedInL);

public enum PlanClosureKind { Permit, Blend }
/// <summary>
/// Mesto koje je u nekom periodu zatvoreno: radovi po dozvoli, ili rezervoar u kome se meša. Roba u njemu ostaje u zalihi, ali se tada ne toči i ne prima.
/// </summary>
/// <param name="Started">Nije počelo: može da se pomeri, pa se umesto pomeranja termina savetuje drugi početak.</param>
public sealed record PlanClosure(string Key, PlanClosureKind Kind, int SourceId, PlaceKind Place, int PlaceId, DateTime FromUtc, DateTime ToUtc, string Label, string Route, bool Started);

public enum PlanSource { Vessel, Pipeline, Rail, Truck, Transfer, Blend }
/// <param name="Lane">Gde se radi: vez, cevovod, pretakalište.</param>
/// <param name="InDemand">Otprema koju prognoza već sadrži (vagoni): crta se, ali se iz stanja ne skida dvaput.</param>
/// <param name="TankId">Iz kog rezervoara ili u koji; prazno: bira se onaj sa najviše mesta, odnosno robe.</param>
public sealed record PlanMove(string Key, PlanSource Source, int SourceId, string Label, string Lane, TransactionDirection Direction, int MaterialId, int OwnerId, decimal QuantityL, DateTime StartUtc, DateTime EndUtc, string Route)
{
    public int? TankId { get; init; }
    public int? FromTankId { get; init; }
    public int? BerthId { get; init; }
    public bool InDemand { get; init; }
    public int Wagons { get; init; }
    public DateTime? PlannedUtc { get; init; }
}
public sealed record PlanVisit(int AppointmentId, string Number, string Vehicle, DateTime StartUtc, DateTime EndUtc, bool Loading, IReadOnlyList<int> MaterialIds);

public sealed record PlanInput(DateTime NowUtc, IReadOnlyList<PlanDay> Days, IReadOnlyList<PlanGoods> Goods, IReadOnlyList<PlanTank> Tanks, IReadOnlyList<PlanArm> Arms, IReadOnlyList<PlanBay> Bays, IReadOnlyList<PlanMove> Moves, IReadOnlyList<PlanVisit> Visits)
{
    public int ServiceMinutes { get; init; } = 45;
    public IReadOnlyList<PlanClosure> Closures { get; init; } = Array.Empty<PlanClosure>();
    public int CoverDays { get; init; } = 14;
    /// <summary>Broj mesta za vagone; 0: ne proverava se.</summary>
    public int RailPlaces { get; init; }
    /// <summary>Očekivan broj vozila po danima; prazno: istorije nema dovoljno.</summary>
    public IReadOnlyList<decimal> Vehicles { get; init; } = Array.Empty<decimal>();
    /// <summary>Prosečan utovar po vozilu, L; prazno: nije poznat.</summary>
    public decimal? LitersPerVehicle { get; init; }
    /// <summary>Množilac potražnje: 1 = po prognozi.</summary>
    public decimal DemandFactor { get; init; } = 1;
    public Func<DateTime, DateTime> Local { get; init; } = x => x;
}

public enum PlanIssueKind { StockOut, StockLow, ActiveTankEmpty, NoRoom, WrongTank, ShortForDispatch, BerthOverlap, TankBusy, LoadingStopped, BatchLate, SlotOverload, VisitWithoutGoods, NoArm, RailPlaces, DayOverload, ArmOverload, StockHeld, TankClosed }
/// <param name="Key">Isti sudar u dva računa ima istu oznaku, pa se planovi mogu porediti.</param>
/// <param name="Moves">Oznake pretovara koji su u sudaru.</param>
public sealed record PlanIssue(string Key, PlanIssueKind Kind, DateTime AtUtc, DateTime? UntilUtc, string Text, string Advice, string Route, decimal? QuantityL, int? MaterialId, List<string> Moves, List<int> Visits);

public sealed record PlanGoodsDay(DateOnly Day, decimal Expected, decimal Low, decimal High, decimal Known, decimal InL, decimal OutL, decimal CloseL, decimal HighDemandCloseL);
/// <param name="LatestDay">Poslednji dan kada porudžbina još stiže na vreme; prazno: rok isporuke nije upisan.</param>
public sealed record PlanOrder(DateOnly NeedDay, DateOnly? LatestDay, bool Late, decimal QuantityL, List<string> Reasons);
public sealed record PlanArrival(string Label, DateTime AtUtc, decimal QuantityL, decimal MissingRoomL, DateTime? RoomFromUtc);
/// <param name="LowUtc">Kada zaliha pada ispod sigurnosne.</param>
/// <param name="EarliestOutUtc">Kada robe nestaje ako potražnja svakog dana bude na gornjoj granici.</param>
public sealed record PlanGoodsResult(int MaterialId, string Name, decimal StockL, decimal NotReleasedL, decimal CapacityL, decimal SafetyL, decimal UndatedInL, int? LeadDays, DemandBasis Basis, int HistoryDays, decimal DailyL, decimal? TrendPercent, decimal[] Weekdays, int Checks,
    List<PlanGoodsDay> Days, DateTime? LowUtc, DateTime? OutUtc, DateTime? EarliestOutUtc, PlanOrder? Order, PlanArrival? NextArrival, List<string> Explanation);
public sealed record PlanTankUse(int TankId, decimal QuantityL);
public sealed record PlanTankResult(int TankId, string Name, int MaterialId, decimal CapacityL, bool InService, bool Active, List<decimal> CloseL);
public sealed record PlanMoveResult(string Key, PlanSource Source, int SourceId, string Label, string Lane, TransactionDirection Direction, int MaterialId, decimal QuantityL, DateTime StartUtc, DateTime EndUtc, string Route, List<PlanTankUse> Tanks, bool Conflict);
public sealed record PlanSlotResult(DateTime StartUtc, DateTime EndUtc, int Vehicles, decimal Capacity, bool Conflict);
public sealed record PlanLoad(DateOnly Day, decimal Vehicles, decimal Capacity);
public sealed record PlanClosureResult(string Key, PlanClosureKind Kind, string Place, string Label, DateTime FromUtc, DateTime ToUtc, string Route, bool Conflict);
public sealed record PlanResult(DateTime NowUtc, List<DateOnly> Days, List<PlanGoodsResult> Goods, List<PlanTankResult> Tanks, List<PlanMoveResult> Moves, List<PlanSlotResult> Slots, List<PlanLoad> Load, List<PlanIssue> Issues)
{
    public List<PlanClosureResult> Closures { get; init; } = new();
}

public sealed record PlanGoodsChange(int MaterialId, string Name, DateTime? LowBefore, DateTime? LowAfter, DateTime? OutBefore, DateTime? OutAfter, DateOnly? OrderBefore, DateOnly? OrderAfter, decimal LowestBeforeL, decimal LowestAfterL);
/// <summary>Razlika dva plana: šta se pomera, koji su sudari novi, a koji su nestali.</summary>
public sealed record PlanComparison(List<PlanGoodsChange> Goods, List<PlanIssue> Added, List<PlanIssue> Removed, decimal? PeakLoadBefore, decimal? PeakLoadAfter)
{
    public static PlanComparison Of(PlanResult a, PlanResult b)
    {
        static decimal Lowest(PlanGoodsResult g) => g.Days.Select(d => d.CloseL).DefaultIfEmpty(0).Min();
        static decimal? Peak(PlanResult r) => r.Load.Where(l => l.Capacity > 0).Select(l => (decimal?)Math.Round(l.Vehicles / l.Capacity * 100, 0)).Max();
        var goods = a.Goods.Join(b.Goods, x => x.MaterialId, x => x.MaterialId, (x, y) => new PlanGoodsChange(x.MaterialId, x.Name, x.LowUtc, y.LowUtc, x.OutUtc, y.OutUtc, x.Order?.LatestDay, y.Order?.LatestDay, Lowest(x), Lowest(y)))
            .Where(c => c.LowBefore != c.LowAfter || c.OutBefore != c.OutAfter || c.OrderBefore != c.OrderAfter || c.LowestBeforeL != c.LowestAfterL).ToList();
        HashSet<string> before = a.Issues.Select(i => i.Key).ToHashSet(), after = b.Issues.Select(i => i.Key).ToHashSet();
        return new(goods, b.Issues.Where(i => !before.Contains(i.Key)).ToList(), a.Issues.Where(i => !after.Contains(i.Key)).ToList(), Peak(a), Peak(b));
    }
}
