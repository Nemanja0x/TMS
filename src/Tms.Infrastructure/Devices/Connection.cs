using System.Collections.Concurrent;
using System.Net.Sockets;

namespace Tms.Infrastructure.Devices;

/// <summary>Uređaj se ne javlja ili je odgovorio nečim što se ne sme upotrebiti. Poruka je za čoveka.</summary>
public class DeviceException : Exception
{
    public DeviceException(string message, Exception? inner = null) : base(message, inner) { }
    /// <summary>Uređaj je odgovorio, ali odbio; veza je ispravna i ostaje otvorena.</summary>
    public virtual bool Answered => false;
}

/// <summary>
/// Jedna TCP veza sa uređajem ili pretvaračem. Više uređaja iza iste adrese deli vezu i govori jedan po jedan, jer većina
/// konzola i pretvarača prima samo jednu vezu. Posle svake greške veza se zatvara, da ostatak starog odgovora ne postane početak novog.
/// </summary>
public sealed class DeviceConnection : IDisposable
{
    private readonly string _host; private readonly int _port; private readonly SemaphoreSlim _one = new(1, 1); private TcpClient? _client;
    public DeviceConnection(string host, int port) { _host = host; _port = port; }

    /// <param name="repeat">Radnja sme da se ponovi: čitanje sme, komanda ne sme, jer se ne zna da li je prva stigla.</param>
    public async Task<T> TalkAsync<T>(int timeoutMs, bool repeat, Func<NetworkStream, CancellationToken, Task<T>> talk, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var reused = _client is not null;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeoutMs);
                try
                {
                    if (_client is null) { var client = new TcpClient { NoDelay = true }; try { await client.ConnectAsync(_host, _port, limit.Token); _client = client; } catch { client.Dispose(); throw; } }
                    return await talk(_client.GetStream(), limit.Token);
                }
                catch (DeviceException ex) when (ex.Answered) { throw; }
                catch (Exception ex)
                {
                    Drop(); if (ct.IsCancellationRequested) throw;
                    // Uređaj često sam zatvori vezu koja miruje; to se vidi tek pri sledećem čitanju i nije kvar.
                    if (reused && repeat && attempt == 0 && ex is IOException or SocketException or EndOfStreamException) continue;
                    throw ex switch
                    {
                        DeviceException => ex,
                        OperationCanceledException => new DeviceException($"Uređaj na adresi {_host}:{_port} ne odgovara za {timeoutMs} ms.", ex),
                        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new DeviceException($"Uređaj na adresi {_host}:{_port} odbija vezu. Proverite port i da li je mrežni priključak na uređaju uključen.", ex),
                        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => new DeviceException($"Adresa {_host} nije nađena u mreži.", ex),
                        IOException or SocketException or EndOfStreamException => new DeviceException($"Uređaj na adresi {_host}:{_port} je prekinuo vezu.", ex),
                        _ => new DeviceException($"Razgovor sa uređajem {_host}:{_port} nije uspeo.", ex)
                    };
                }
            }
        }
        finally { _one.Release(); }
    }
    private void Drop() { _client?.Dispose(); _client = null; }
    public void Dispose() => Drop();
}

/// <summary>Veze po adresi, da dva uređaja iza istog pretvarača ne otvaraju dve veze.</summary>
public sealed class DeviceConnections : IDisposable
{
    private readonly ConcurrentDictionary<(string Host, int Port), DeviceConnection> _all = new();
    public DeviceConnection Get(string host, int port) => _all.GetOrAdd((host.Trim().ToLowerInvariant(), port), k => new DeviceConnection(k.Host, k.Port));
    /// <summary>Zatvara veze koje više niko ne koristi.</summary>
    public void Keep(IEnumerable<(string Host, int Port)> used)
    {
        var keep = used.Select(u => (u.Host.Trim().ToLowerInvariant(), u.Port)).ToHashSet();
        foreach (var key in _all.Keys) if (!keep.Contains(key) && _all.TryRemove(key, out var c)) c.Dispose();
    }
    public void Dispose() => Keep(Array.Empty<(string, int)>());
}

/// <summary>Jedna vrednost sa uređaja. Kada postoji <paramref name="Problem"/>, vrednost se ne sme koristiti u radu.</summary>
public readonly record struct DeviceSample(object? Value, string? Problem = null, string? Raw = null);

/// <summary>Ono što servis zna, a uređaj ne: gustina robe iz šifarnika i odobrenje koje je otvoreno na ruci.</summary>
public record DeviceContext(string TargetName, decimal? Density15 = null, string? OpenReference = null, DateTime? OpenSinceUtc = null);

public interface IDeviceDriver
{
    /// <summary>Čita sa uređaja, ne iz pamćenja. Bez spiska čita sve što se prati.</summary>
    /// <param name="operate">Uređaj je potvrđen, pa drajver sme i da završi započetu transakciju. Bez toga samo čita.</param>
    Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct);
    Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, DeviceContext context, CancellationToken ct);
}
