using FiftyCal.Core.Network;

namespace FiftyCal.Sessions;

/// <summary>Network during the session: pings to the router, the provider and the game server; who used the connection.</summary>
public sealed record NetworkSummary
{
    /// <summary>"ethernet", "wifi", "other".</summary>
    public string? Connection { get; init; }
    public string? GameServer { get; init; }
    public List<PingSummary> Pings { get; init; } = [];
    public double? GameDownKbps { get; init; }
    public double? GameUpKbps { get; init; }
    /// <summary>Other programs that used the network during the game, most traffic first.</summary>
    public List<NetworkTalker> Others { get; init; } = [];
    public int Seconds { get; init; }

    public PingSummary? Ping(string kind) => Pings.FirstOrDefault(p => p.Kind == kind);
}

public sealed record NetworkTalker
{
    public string Name { get; init; } = "";
    /// <summary>Average over the whole session, Mbit/s.</summary>
    public double AvgDownMbps { get; init; }
    public double AvgUpMbps { get; init; }
    public double MaxDownMbps { get; init; }
    public double MaxUpMbps { get; init; }
    /// <summary>Seconds with more than 1 Mbit/s.</summary>
    public int BusySeconds { get; init; }
}

/// <summary>Collects network ticks for one session (skips repeated ticks by sequence number). Not thread-safe.</summary>
public sealed class NetworkAccumulator(string game)
{
    private readonly Dictionary<string, PingAccumulator> _pings = [];
    private readonly Dictionary<string, (double Down, double Up, double MaxDown, double MaxUp, int Busy)> _others = new(StringComparer.OrdinalIgnoreCase);
    private long _lastSeq = -1;
    private int _ticks;
    private double _gameDown, _gameUp;
    private string? _connection, _server;

    public void Add(NetworkTick? t)
    {
        if (t is null || t.Seq == _lastSeq) return;
        _lastSeq = t.Seq;
        _ticks++;
        _connection = t.Connection ?? _connection;
        _server = t.GameServer ?? _server;
        foreach (var p in t.Pings)
        {
            if (!_pings.TryGetValue(p.Kind, out var a)) _pings[p.Kind] = a = new PingAccumulator(p.Kind, p.Address);
            a.Add(p.RttMs, p.Address);
        }
        foreach (var x in t.Traffic)
        {
            double down = x.DownKBps * 8 / 1000, up = x.UpKBps * 8 / 1000; // KB/s → Mbit/s
            if (string.Equals(x.Name, game, StringComparison.OrdinalIgnoreCase)) { _gameDown += x.DownKBps * 8; _gameUp += x.UpKBps * 8; continue; }
            var v = _others.GetValueOrDefault(x.Name);
            _others[x.Name] = (v.Down + down, v.Up + up, Math.Max(v.MaxDown, down), Math.Max(v.MaxUp, up), v.Busy + (down + up > 1 ? 1 : 0));
        }
    }

    public NetworkSummary? Build()
    {
        if (_ticks == 0) return null;
        var pings = _pings.Values.Select(p => p.Build())
            // A server that never answers pings (many block ICMP) says nothing about the connection.
            .Where(p => p.Kind != PingTargets.GameServer || p.Sent - p.Lost > 0)
            .OrderBy(p => p.Kind switch { PingTargets.Gateway => 0, PingTargets.Isp => 1, _ => 2 }).ToList();
        return new NetworkSummary
        {
            Connection = _connection, GameServer = _server, Pings = pings, Seconds = _ticks,
            GameDownKbps = Math.Round(_gameDown / _ticks, 1), GameUpKbps = Math.Round(_gameUp / _ticks, 1),
            Others = _others
                .Select(kv => new NetworkTalker
                {
                    Name = kv.Key, AvgDownMbps = Math.Round(kv.Value.Down / _ticks, 2), AvgUpMbps = Math.Round(kv.Value.Up / _ticks, 2),
                    MaxDownMbps = Math.Round(kv.Value.MaxDown, 1), MaxUpMbps = Math.Round(kv.Value.MaxUp, 1), BusySeconds = kv.Value.Busy,
                })
                .Where(x => x.AvgDownMbps + x.AvgUpMbps >= 0.05 || x.BusySeconds > 0)
                .OrderByDescending(x => x.AvgDownMbps + x.AvgUpMbps).Take(8).ToList(),
        };
    }
}
