using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkciju: nadzor rezervoara i alarmi. Sve granice i rokovi su primer, a ne preporuka.</summary>
internal static class TankWatchDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        string X(string sr, string en) => language == "en" ? en : sr;
        var store = sp.GetRequiredService<ITmsStore>(); var book = sp.GetRequiredService<TankWatchBook>(); var now = sp.GetRequiredService<Journal>().Now; var today = DateOnly.FromDateTime(now);
        int? Tank(string name) => store.Set<Tank>().FirstOrDefault(t => t.Name == name)?.Id;
        void Limits(string name, decimal low, decimal high, decimal highHigh, decimal critical, decimal? tempMax = null)
        {
            if (Tank(name) is not { } id) return;
            book.SaveLimits(id, new TankLimits { LowLowL = low / 2, LowL = low, HighL = high, HighHighL = highHigh, CriticalL = critical, TempMaxC = tempMax, HysteresisL = 5_000, Note = X("Primer granica izmišljenog terminala", "Example limits of an invented terminal") });
        }
        Limits("T1", 400_000, 4_300_000, 4_500_000, 4_700_000); Limits("T2", 300_000, 1_500_000, 4_500_000, 4_700_000, 45); Limits("T6", 250_000, 4_300_000, 4_500_000, 4_700_000, 40); Limits("T10", 350_000, 4_300_000, 4_500_000, 4_700_000);

        void Test(string name, int daysAgo, int dueIn, OverfillTestResult result, string? note = null)
        {
            if (Tank(name) is { } id) book.AddTest(new OverfillTest { TankId = id, DoneOn = today.AddDays(-daysAgo), DoneBy = X("Služba održavanja", "Maintenance team"), NextDue = today.AddDays(dueIn), Result = result, Device = X("Davač visokog nivoa i ventil", "High level sensor and valve"), Note = note });
        }
        Test("T1", 200, 165, OverfillTestResult.Passed); Test("T2", 345, 20, OverfillTestResult.Passed); Test("T6", 372, -7, OverfillTestResult.Passed);

        void Past(string name, TankAlarmKind kind, AlarmPriority priority, double hoursAgo, int minutes, int ack, decimal value, decimal limit, string unit = "L", int repeats = 0)
        {
            if (Tank(name) is { } id) store.Add(new TankAlarm { TankId = id, Kind = kind, Priority = priority, RaisedUtc = now.AddHours(-hoursAgo), ClearedUtc = now.AddHours(-hoursAgo).AddMinutes(minutes), AckUtc = now.AddHours(-hoursAgo).AddMinutes(ack), AckBy = "marko", AckNote = X("Provereno na licu mesta", "Checked on site"), Value = value, Limit = limit, Unit = unit, Repeats = repeats });
        }
        Past("T2", TankAlarmKind.High, AlarmPriority.Medium, 30, 95, 6, 1_502_000, 1_500_000, repeats: 2); Past("T2", TankAlarmKind.High, AlarmPriority.Medium, 78, 40, 11, 1_500_400, 1_500_000);
        Past("T6", TankAlarmKind.TempHigh, AlarmPriority.Medium, 52, 130, 24, 40.5m, 40, "°C"); Past("T10", TankAlarmKind.MeasurementLost, AlarmPriority.Medium, 101, 18, 9, 5, 5, "min");
    }
}
