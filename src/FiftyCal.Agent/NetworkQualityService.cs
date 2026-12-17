using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;
using FiftyCal.Core.Network;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Options;

namespace FiftyCal.Agent;

/// <summary>
/// Network quality while a game runs: once a second pings the router, the provider's first node (found by a short
/// traceroute) and the game server (the public address the game exchanges the most packets with), and counts traffic
/// per program from a kernel ETW session (TCP/UDP send/receive). Nothing runs when no game is detected.
/// Adds "/net/ping/{gateway|isp|game-server}" readings (ms) to every sample for the black box.
/// </summary>
public sealed class NetworkQualityService(IFrameStatsSource frames, IOptions<NetworkOptions> options, ILogger<NetworkQualityService> logger)
    : BackgroundService, INetworkQualitySource, IReadingContributor
{
    private const string EtwSessionName = "FiftyCal_Network";
    private readonly NetworkOptions _o = options.Value;
    private readonly NetworkTrafficAggregator _traffic = new();
    private readonly Dictionary<int, string?> _names = [];
    private volatile NetworkTick? _latest;
    private long _seq;
    private TraceEventSession? _etw;
    private bool _etwFailed;

    public NetworkTick? Latest => _latest is { } t && DateTimeOffset.UtcNow - t.Time < TimeSpan.FromSeconds(5) ? t : null;

    public void Contribute(DateTimeOffset now, List<SensorReading> readings)
    {
        if (Latest is not { } t) return;
        foreach (var p in t.Pings)
            readings.Add(new SensorReading("Network", "Network", "Latency", "Ping " + p.Kind, "/net/ping/" + p.Kind, p.RttMs is { } r ? (float)r : null, "ms"));
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_o.Enabled || !OperatingSystem.IsWindows()) return;
        await Task.Yield();
        IPAddress? gateway = null, isp = null;
        string? connection = null;
        string? game = null;
        var last = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var current = frames.Current;
            if (current is null)
            {
                if (game is not null) { StopEtw(); game = null; _latest = null; _names.Clear(); }
                continue;
            }
            if (!string.Equals(game, current.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                game = current.ProcessName;
                (gateway, connection) = DefaultGateway();
                isp = gateway is null ? null : await IspHopAsync(ct).ConfigureAwait(false);
                logger.LogInformation("Сеть во время {Game}: роутер {Gateway}, узел провайдера {Isp}, подключение {Connection}", game, gateway, isp, connection);
                if (_o.TrackTraffic) StartEtw();
            }
            _traffic.GamePid = current.ProcessId;

            var now = DateTimeOffset.UtcNow;
            var (traffic, server) = _traffic.Flush((now - last).TotalSeconds, Name);
            last = now;
            var targets = new List<(string Kind, IPAddress Address)>();
            if (gateway is not null) targets.Add((PingTargets.Gateway, gateway));
            if (isp is not null) targets.Add((PingTargets.Isp, isp));
            if (server is not null) targets.Add((PingTargets.GameServer, server));
            var pings = await Task.WhenAll(targets.Select(async t => new PingSample(t.Kind, t.Kind == PingTargets.Isp ? NetAddress.Mask(t.Address) : t.Address.ToString(), await PingAsync(t.Address).ConfigureAwait(false)))).ConfigureAwait(false);
            _latest = new NetworkTick
            {
                Seq = ++_seq, Time = now, Pings = pings.ToList(), Traffic = traffic, GameServer = server?.ToString(), Connection = connection,
            };
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        StopEtw();
        await base.StopAsync(cancellationToken);
    }

    private async Task<double?> PingAsync(IPAddress a)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(a, _o.PingTimeoutMs).ConfigureAwait(false);
            return r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or InvalidOperationException or SocketException) { return null; }
    }

    /// <summary>Traceroute up to 6 hops (one probe each) to a well-known anycast address; the first hop outside the home network.</summary>
    private async Task<IPAddress?> IspHopAsync(CancellationToken ct)
    {
        var hops = new List<IPAddress?>();
        var probe = IPAddress.Parse("1.1.1.1");
        for (var ttl = 1; ttl <= 6 && !ct.IsCancellationRequested; ttl++)
        {
            try
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(probe, 1000, new byte[32], new PingOptions(ttl, true)).ConfigureAwait(false);
                hops.Add(r.Status is IPStatus.TtlExpired or IPStatus.Success ? r.Address : null);
                if (NetAddress.IspHop(hops) is { } hop) return hop;
                if (r.Status == IPStatus.Success) break;
            }
            catch (Exception e) when (e is PingException or InvalidOperationException or SocketException) { hops.Add(null); }
        }
        return null;
    }

    /// <summary>IPv4 default gateway of the interface that is up and has one (lowest metric first is what Windows uses; the first is good enough).</summary>
    private static (IPAddress? Gateway, string? Connection) DefaultGateway()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                var gw = nic.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw is null) continue;
                var kind = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "wifi",
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "ethernet",
                    _ => "other",
                };
                return (gw, kind);
            }
        }
        catch (NetworkInformationException) { }
        return (null, null);
    }

    private string? Name(int pid)
    {
        if (_names.TryGetValue(pid, out var n)) return n;
        try { using var p = Process.GetProcessById(pid); n = p.ProcessName + ".exe"; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { n = null; }
        if (_names.Count > 2000) _names.Clear();
        return _names[pid] = pid == 4 ? "System" : n;
    }

    private void StartEtw()
    {
        if (_etw is not null || _etwFailed) return;
        try
        {
            var s = new TraceEventSession(EtwSessionName) { StopOnDispose = true, BufferSizeMB = 16 };
            s.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            var k = s.Source.Kernel;
            k.TcpIpRecv += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: true);
            k.TcpIpSend += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: false);
            k.TcpIpRecvIPV6 += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: true);
            k.TcpIpSendIPV6 += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: false);
            k.UdpIpRecv += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: true);
            k.UdpIpSend += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: false);
            k.UdpIpRecvIPV6 += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: true);
            k.UdpIpSendIPV6 += d => _traffic.Add(d.ProcessID, d.daddr, d.size, received: false);
            _etw = s;
            new Thread(() =>
            {
                try { s.Source.Process(); }
                catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
            }) { IsBackground = true, Name = "FiftyCal network ETW" }.Start();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or DllNotFoundException)
        {
            _etwFailed = true;
            logger.LogWarning("Трафик по программам недоступен: {Error}", e.Message);
        }
    }

    private void StopEtw()
    {
        var s = Interlocked.Exchange(ref _etw, null);
        if (s is null) return;
        try { s.Source.StopProcessing(); s.Dispose(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }
}
