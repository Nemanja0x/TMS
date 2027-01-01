namespace Tms.Application;

/// <summary>Single: jedini server. Active: radi, drugi čeka. Standby: rezervni. Starting: preuzima posao. Stopping: predaje ga.</summary>
public enum NodeRole { Single, Active, Standby, Starting, Stopping }
public class AvailabilityOptions
{
    /// <summary>Dva servera nad istom bazom: jedan radi, drugi čeka.</summary>
    public bool Standby { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Posle koliko sekundi bez javljanja rezervni server preuzima posao.</summary>
    public int LeaseSeconds { get; set; } = 15;
    /// <summary>Folder u koji se povremeno upisuje spisak naloga za rad bez sistema; treba da bude na drugom računaru.</summary>
    public string OutageFolder { get; set; } = "";
    public int OutageMinutes { get; set; } = 15;
}
/// <summary>Uloga ovog servera. Broj smene (Epoch) se uvećava pri svakom preuzimanju; operacija sa starim brojem se odbija.</summary>
public class NodeState
{
    private readonly object _lock = new();
    public string Name { get; set; } = Environment.MachineName;
    public NodeRole Role { get; private set; } = NodeRole.Single;
    public long Epoch { get; private set; }
    public DateTime SinceUtc { get; private set; } = DateTime.UtcNow;
    public bool Serving => Role is NodeRole.Single or NodeRole.Active;
    public void Set(NodeRole role, long epoch = 0) { lock (_lock) { if (Role != role) SinceUtc = DateTime.UtcNow; Role = role; Epoch = epoch; } }
    public static TmsException Refused() => new("Ovaj server je rezervni i trenutno ne radi. Otvorite adresu servera koji radi.", 503, new[] { "STANDBY" });
}
public record NodePeer(string Name, DateTime SeenUtc, string Version);
/// <param name="GapSeconds">Koliko je prošlo od poslednjeg javljanja prethodnog servera do preuzimanja.</param>
public record NodeSwitch(DateTime AtUtc, string? From, string To, bool Planned, double GapSeconds);
public record NodeInfo(string? Holder, long Epoch, DateTime? RenewedUtc, DateTime NowUtc, List<NodePeer> Peers, List<NodeSwitch> Switches);
public record NodeStatus(string Name, NodeRole Role, DateTime SinceUtc, bool Standby, NodeInfo? Info);

/// <summary>Zakup posla: u jednom trenutku ga ima najviše jedan server. Vreme meri baza, pa satovi servera ne moraju biti usklađeni.</summary>
public interface INodeLease
{
    Task PrepareAsync(CancellationToken ct);
    /// <summary>Preuzima posao ako je slobodan ili je zakup istekao; vraća broj smene, a null ako posao ima drugi.</summary>
    Task<long?> TryAcquireAsync(string me, TimeSpan ttl, CancellationToken ct);
    Task<bool> RenewAsync(long epoch, CancellationToken ct);
    /// <summary>Predaje posao; isti server ga ne uzima nazad narednih minut, da ga rezervni stigne preuzeti.</summary>
    Task YieldAsync(string me, long epoch, CancellationToken ct);
    Task SeenAsync(string me, string version, CancellationToken ct);
    Task<NodeInfo> ReadAsync(CancellationToken ct);
}
