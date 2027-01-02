using System.Globalization;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Rečenice nadzora rezervoara na jednom mestu, da isti događaj svuda glasi isto.</summary>
internal static class TankWatchText
{
    public static string N(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    public static string Signed(decimal v) => v.ToString("+0;-0;0", CultureInfo.InvariantCulture);

    public static string Kind(TankAlarmKind k) => k switch
    {
        TankAlarmKind.Critical => "kritična količina", TankAlarmKind.HighHigh => "visok visok nivo", TankAlarmKind.High => "visok nivo", TankAlarmKind.Low => "nizak nivo", TankAlarmKind.LowLow => "nizak nizak nivo",
        TankAlarmKind.TempHigh => "previsoka temperatura", TankAlarmKind.TempLow => "preniska temperatura", TankAlarmKind.RiseFast => "prebrzo punjenje", TankAlarmKind.FallFast => "prebrzo pražnjenje",
        TankAlarmKind.UnexpectedMove => "neočekivano kretanje", TankAlarmKind.MeasurementLost => "izgubljeno merenje", _ => "zamrznuto merenje"
    };
    public static string Priority(AlarmPriority p) => p switch { AlarmPriority.Critical => "kritičan", AlarmPriority.High => "visok prioritet", AlarmPriority.Medium => "srednji prioritet", _ => "nizak prioritet" };

    public static string Alarm(string tank, TankAlarm a) => a.Kind switch
    {
        TankAlarmKind.UnexpectedMove when a.Operation is null => $"Rezervoar {tank}: promena {Signed(a.Value)} L bez otvorene operacije (prag {N(a.Limit)} L).",
        TankAlarmKind.UnexpectedMove => $"Rezervoar {tank}: promena {Signed(a.Value)} L suprotna operaciji u toku (prag {N(a.Limit)} L).",
        TankAlarmKind.MeasurementLost => $"Rezervoar {tank}: nema merenja duže od {N(a.Limit)} min.",
        TankAlarmKind.MeasurementFrozen => $"Rezervoar {tank}: merenje se ne menja duže od {N(a.Limit)} min.",
        _ => $"Rezervoar {tank}: {Kind(a.Kind)} ({N(a.Value)} {a.Unit}, granica {N(a.Limit)} {a.Unit})."
    };
    public static string Fit(TankFit f) => f.Tank is null
        ? $"Najavljenih {N(f.AmountL)} L ({f.Operation}) ne staje u rezervoare za tu robu: nedostaje {N(f.OverL)} L prostora."
        : f.Together
            ? $"Rezervoar {f.Tank}: najavljeni prijemi zajedno ne staju do gornje granice, višak je {N(f.OverL)} L."
            : $"Rezervoar {f.Tank}: najavljenih {N(f.AmountL)} L ({f.Operation}) ne staje do gornje granice, višak je {N(f.OverL)} L.";
    public static string Test(OverfillTestStatus t) => t.State switch
    {
        OverfillTestState.Failed => $"Rezervoar {t.Tank}: poslednja proba zaštite od prepunjavanja nije prošla ({t.Last!.DoneOn:yyyy-MM-dd}).",
        OverfillTestState.Overdue => $"Rezervoar {t.Tank}: rok za probu zaštite od prepunjavanja je prošao ({t.Last!.NextDue:yyyy-MM-dd}).",
        _ => $"Rezervoar {t.Tank}: bliži se rok za probu zaštite od prepunjavanja ({t.Last!.NextDue:yyyy-MM-dd})."
    };
}
