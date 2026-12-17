using System.Net;
using System.Net.Sockets;

namespace FiftyCal.Core.Network;

/// <summary>What is pinged during a game: the router, the provider's first node, the game server.</summary>
public static class PingTargets
{
    public const string Gateway = "gateway";
    public const string Isp = "isp";
    public const string GameServer = "game-server";
}

/// <summary>One ping result of one second; <see cref="RttMs"/> null = no answer within the timeout.</summary>
public sealed record PingSample(string Kind, string Address, double? RttMs);

/// <summary>Network traffic of one program over the last second.</summary>
public sealed record ProcessTraffic(string Name, double DownKBps, double UpKBps);

/// <summary>
/// One second of network monitoring while a game runs: pings to each target, traffic per program (ETW), the game server
/// address picked from the game's own connections. <see cref="Seq"/> grows by one per tick so readers can skip repeats.
/// </summary>
public sealed record NetworkTick
{
    public long Seq { get; init; }
    public DateTimeOffset Time { get; init; }
    public List<PingSample> Pings { get; init; } = [];
    public List<ProcessTraffic> Traffic { get; init; } = [];
    public string? GameServer { get; init; }
    /// <summary>"ethernet", "wifi", "other" or null.</summary>
    public string? Connection { get; init; }
}

public interface INetworkQualitySource
{
    /// <summary>Latest tick, null when no game runs or the data is older than a few seconds.</summary>
    NetworkTick? Latest { get; }
}

/// <summary>Ping statistics for one target over a session.</summary>
public sealed record PingSummary
{
    public string Kind { get; init; } = "";
    public string Address { get; init; } = "";
    public int Sent { get; init; }
    public int Lost { get; init; }
    public double LossPercent { get; init; }
    public double? AvgMs { get; init; }
    public double? P95Ms { get; init; }
    public double? MaxMs { get; init; }
    /// <summary>Mean absolute difference between consecutive answers, ms (RFC 3550-style jitter without smoothing).</summary>
    public double? JitterMs { get; init; }
    /// <summary>Runs of 3+ lost pings in a row (short drop-outs, typical for bad Wi-Fi).</summary>
    public int LossBursts { get; init; }
    /// <summary>Answers slower than the median + 50 ms (lag spikes).</summary>
    public int Spikes { get; init; }
}

/// <summary>Accumulates one target's pings. Not thread-safe.</summary>
public sealed class PingAccumulator(string kind, string address)
{
    private readonly List<double> _rtts = [];
    private int _sent, _lost, _run, _bursts;
    private double? _prev;
    private double _jitterSum;
    private int _jitterN;

    public string Kind { get; } = kind;
    public string Address { get; private set; } = address;
    public int Sent => _sent;
    public int Answered => _rtts.Count;

    public void Add(double? rttMs, string? address = null)
    {
        if (address is not null) Address = address;
        _sent++;
        if (rttMs is not { } r || !double.IsFinite(r) || r < 0)
        {
            _lost++;
            if (++_run == 3) _bursts++;
            return;
        }
        _run = 0;
        _rtts.Add(r);
        if (_prev is { } p) { _jitterSum += Math.Abs(r - p); _jitterN++; }
        _prev = r;
    }

    public PingSummary Build()
    {
        var sorted = _rtts.Order().ToList();
        double? Pct(double q) => sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];
        var median = Pct(0.5);
        return new PingSummary
        {
            Kind = Kind, Address = Address, Sent = _sent, Lost = _lost,
            LossPercent = _sent == 0 ? 0 : Math.Round(100.0 * _lost / _sent, 2),
            AvgMs = sorted.Count == 0 ? null : Math.Round(sorted.Average(), 1),
            P95Ms = Pct(0.95) is { } p95 ? Math.Round(p95, 1) : null,
            MaxMs = sorted.Count == 0 ? null : Math.Round(sorted[^1], 1),
            JitterMs = _jitterN == 0 ? null : Math.Round(_jitterSum / _jitterN, 1),
            LossBursts = _bursts,
            Spikes = median is { } m ? sorted.Count(x => x > m + 50) : 0,
        };
    }
}

public static class NetAddress
{
    /// <summary>RFC 1918, link-local, loopback, IPv6 unique-local/link-local: the home network.</summary>
    public static bool IsPrivate(IPAddress a)
    {
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (a.IsIPv4MappedToIPv6) return IsPrivate(a.MapToIPv4());
            var b6 = a.GetAddressBytes();
            return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (b6[0] & 0xFE) == 0xFC;
        }
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>100.64.0.0/10: carrier-grade NAT, already the provider's network.</summary>
    public static bool IsCgnat(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is [100, var s, _, _] && s >= 64 && s <= 127;

    public static bool IsMulticastOrBroadcast(IPAddress a) =>
        a.AddressFamily == AddressFamily.InterNetwork ? a.GetAddressBytes()[0] >= 224 : a.IsIPv6Multicast;

    /// <summary>An address on the internet (not home network, multicast or unspecified).</summary>
    public static bool IsPublic(IPAddress a) =>
        !IsPrivate(a) && !IsMulticastOrBroadcast(a) && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any) && !a.Equals(IPAddress.None);

    /// <summary>Provider addresses hint at the user's location: reports keep only the network part ("93.184.x.x").</summary>
    public static string Mask(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork) return string.Join(':', a.ToString().Split(':').Take(3)) + ":…";
        var b = a.GetAddressBytes();
        return $"{b[0]}.{b[1]}.x.x";
    }

    /// <summary>
    /// The provider's first node from a traceroute (hop addresses by TTL from 1, null = no answer): the first hop after the
    /// home network (public or CGNAT). Null when the route never leaves the home network within the hops given.
    /// </summary>
    public static IPAddress? IspHop(IReadOnlyList<IPAddress?> hops)
    {
        foreach (var h in hops)
            if (h is not null && (IsCgnat(h) || IsPublic(h))) return h;
        return null;
    }
}

/// <summary>
/// Sums network bytes per process and the game's bytes per remote address over one interval (from ETW TCP/UDP events).
/// The game server = the public remote address the game exchanged the most packets with. Thread-safe.
/// </summary>
public sealed class NetworkTrafficAggregator
{
    private readonly object _lock = new();
    private Dictionary<int, (long Down, long Up)> _pids = [];
    private Dictionary<IPAddress, long> _remotes = [];
    private int _gamePid = -1;
    private readonly Dictionary<IPAddress, long> _serverScore = [];

    public int GamePid { get { lock (_lock) return _gamePid; } set { lock (_lock) { if (_gamePid != value) _serverScore.Clear(); _gamePid = value; } } }

    public void Add(int pid, IPAddress? remote, int bytes, bool received)
    {
        if (bytes <= 0) return;
        lock (_lock)
        {
            var v = _pids.GetValueOrDefault(pid);
            _pids[pid] = received ? (v.Down + bytes, v.Up) : (v.Down, v.Up + bytes);
            if (pid == _gamePid && remote is not null && NetAddress.IsPublic(remote))
                _remotes[remote] = _remotes.GetValueOrDefault(remote) + 1;
        }
    }

    /// <summary>
    /// Ends the interval: traffic per program (names via <paramref name="name"/>, several processes of one exe summed,
    /// top <paramref name="top"/> by total) and the current game server (sticky: decays slowly so it doesn't flap).
    /// </summary>
    public (List<ProcessTraffic> Traffic, IPAddress? Server) Flush(double seconds, Func<int, string?> name, int top = 8)
    {
        Dictionary<int, (long Down, long Up)> pids;
        Dictionary<IPAddress, long> remotes;
        lock (_lock)
        {
            (pids, _pids) = (_pids, []);
            (remotes, _remotes) = (_remotes, []);
            foreach (var k in _serverScore.Keys.ToList()) _serverScore[k] = _serverScore[k] * 9 / 10;
            foreach (var (a, n) in remotes) _serverScore[a] = _serverScore.GetValueOrDefault(a) + n * 10;
            foreach (var k in _serverScore.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList()) _serverScore.Remove(k);
        }
        seconds = Math.Max(seconds, 0.001);
        var traffic = pids
            .GroupBy(kv => name(kv.Key) ?? $"pid {kv.Key}", StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessTraffic(g.Key, Math.Round(g.Sum(x => x.Value.Down) / 1024.0 / seconds, 1), Math.Round(g.Sum(x => x.Value.Up) / 1024.0 / seconds, 1)))
            .Where(t => t.DownKBps + t.UpKBps >= 1)
            .OrderByDescending(t => t.DownKBps + t.UpKBps)
            .Take(top)
            .ToList();
        IPAddress? server;
        lock (_lock) server = _serverScore.Count == 0 ? null : _serverScore.MaxBy(kv => kv.Value).Key;
        return (traffic, server);
    }
}

/// <summary>Settings section "Network" in the agent's appsettings.json.</summary>
public sealed class NetworkOptions
{
    public const string SectionName = "Network";
    /// <summary>Ping the router / provider / game server every second while a game runs.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Traffic per program and the game server from a kernel ETW session (TCP/UDP events), only while a game runs.</summary>
    public bool TrackTraffic { get; set; } = true;
    public int PingTimeoutMs { get; set; } = 1000;
}
