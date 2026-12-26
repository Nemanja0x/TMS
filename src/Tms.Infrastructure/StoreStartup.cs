using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Tms.Application;

namespace Tms.Infrastructure;

/// <summary>Priprema skladišta pri pokretanju servisa, sa čekanjem baze koja se još nije javila.</summary>
public static class StoreStartup
{
    /// <summary>
    /// Poziva pripremu skladišta (migracije). Dok baza nije dostupna pokušaj se ponavlja na <paramref name="retryDelay"/>, najviše
    /// <paramref name="wait"/> ukupno; posle toga, i kod svake druge greške odmah, greška ide dalje i pokretanje se prekida.
    /// </summary>
    public static async Task InitializeAsync(IStoreBootstrap bootstrap, TimeSpan wait, TimeSpan retryDelay, ILogger log, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await bootstrap.InitializeAsync(ct);
                if (attempt > 1) log.LogInformation("Baza je dostupna posle {Seconds} s čekanja.", (int)clock.Elapsed.TotalSeconds);
                return;
            }
            catch (Exception ex) when (IsUnavailable(ex) && clock.Elapsed + retryDelay < wait && !ct.IsCancellationRequested)
            {
                log.LogWarning("Baza nije dostupna ({Reason}). Pokušaj {Attempt}; sledeći za {Delay} s, čeka se još najviše {Left} s.",
                    Root(ex).Message, attempt, (int)retryDelay.TotalSeconds, (int)(wait - clock.Elapsed).TotalSeconds);
                await Task.Delay(retryDelay, ct);
            }
        }
    }

    /// <summary>Greška koja znači „baza se (još) ne javlja": odbijena ili prekinuta veza, istek vremena, ili greška koju sama baza označi kao prolaznu (npr. dok se pokreće).</summary>
    public static bool IsUnavailable(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is SocketException or TimeoutException or DbException { IsTransient: true }) return true;
        return false;
    }

    private static Exception Root(Exception ex) { while (ex.InnerException is not null) ex = ex.InnerException; return ex; }
}
