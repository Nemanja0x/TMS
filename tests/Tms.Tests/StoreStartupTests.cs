using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Tms.Application;
using Tms.Infrastructure;
using Xunit;

namespace Tms.Tests;

/// <summary>Pokretanje servisa dok se baza još nije javila (npr. posle ponovnog pokretanja mašine).</summary>
public class StoreStartupTests
{
    /// <summary>Priprema skladišta koja prvih nekoliko puta ne uspe.</summary>
    private sealed class FlakyBootstrap : IStoreBootstrap
    {
        private readonly int _failures; private readonly Func<Exception> _error;
        public int Calls { get; private set; }
        public FlakyBootstrap(int failures, Func<Exception> error) { _failures = failures; _error = error; }
        public Task InitializeAsync(CancellationToken ct = default) => ++Calls <= _failures ? Task.FromException(_error()) : Task.CompletedTask;
        public void Flush() { }
    }

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(10);
    private static Exception Refused() => new InvalidOperationException("Failed to connect to 127.0.0.1:5432", new SocketException((int)SocketError.ConnectionRefused));

    [Fact]
    public async Task Baza_koja_se_javi_kasnije_se_saceka()
    {
        var bootstrap = new FlakyBootstrap(3, Refused);
        await StoreStartup.InitializeAsync(bootstrap, TimeSpan.FromSeconds(5), Step, NullLogger.Instance);
        Assert.Equal(4, bootstrap.Calls);
    }

    [Fact]
    public async Task Posle_isteka_cekanja_greska_ide_dalje_i_pokretanje_se_prekida()
    {
        var bootstrap = new FlakyBootstrap(int.MaxValue, Refused);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StoreStartup.InitializeAsync(bootstrap, TimeSpan.FromMilliseconds(80), Step, NullLogger.Instance));
        Assert.IsType<SocketException>(error.InnerException);
        Assert.InRange(bootstrap.Calls, 2, 20);
    }

    [Fact]
    public async Task Greska_koja_nije_nedostupna_baza_se_ne_ponavlja()
    {
        // Npr. pogrešna lozinka ili neispravna migracija: ponavljanje ne bi pomoglo, a sakrilo bi uzrok.
        var bootstrap = new FlakyBootstrap(int.MaxValue, () => new InvalidOperationException("password authentication failed for user \"tms\""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StoreStartup.InitializeAsync(bootstrap, TimeSpan.FromSeconds(5), Step, NullLogger.Instance));
        Assert.Equal(1, bootstrap.Calls);
    }

    [Fact]
    public void Nedostupna_baza_se_prepoznaje_i_kad_je_uzrok_umotan()
    {
        Assert.True(StoreStartup.IsUnavailable(new Exception("spolja", new Exception("sredina", new SocketException((int)SocketError.ConnectionRefused)))));
        Assert.True(StoreStartup.IsUnavailable(new TimeoutException()));
        Assert.False(StoreStartup.IsUnavailable(new InvalidOperationException("relation \"x\" does not exist")));
    }
}
