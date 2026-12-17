using FiftyCal.Core.Network;
using FiftyCal.Sessions;

namespace FiftyCal.Sessions.Tests;

public sealed class NetworkTests
{
    private static NetworkTick Tick(long seq, double? gw, double? isp, double? srv, params ProcessTraffic[] traffic) => new()
    {
        Seq = seq, Time = DateTimeOffset.UnixEpoch.AddSeconds(seq), Connection = "wifi", GameServer = "185.25.182.77",
        Pings = [new(PingTargets.Gateway, "192.168.1.1", gw), new(PingTargets.Isp, "93.184.x.x", isp), new(PingTargets.GameServer, "185.25.182.77", srv)],
        Traffic = [.. traffic],
    };

    private static GameSession Session(NetworkSummary? n) => new()
    {
        Id = "x", Game = "Game.exe", Start = DateTimeOffset.UnixEpoch, DurationSeconds = 600, EndReason = EndReasons.GameClosed, Network = n,
    };

    private static List<string> Codes(NetworkSummary n) => SessionAnalyzer.Analyze(Session(n), [], new SessionOptions()).Findings.Select(f => f.Code).ToList();

    [Fact]
    public void Bad_wifi_points_at_home_network()
    {
        var acc = new NetworkAccumulator("Game.exe");
        for (var i = 0; i < 120; i++)
        {
            // Wi-Fi drops 3 pings in a row twice a minute; everything behind it drops too.
            var lost = i % 30 is 10 or 11 or 12;
            double? gw = lost ? null : 3 + i % 4 * 6;
            acc.Add(Tick(i, gw, lost ? null : gw + 8, lost ? null : gw + 30, new ProcessTraffic("Game.exe", 30, 10), new ProcessTraffic("steam.exe", i < 60 ? 2000 : 0, 5)));
            acc.Add(Tick(i, gw, gw, gw)); // repeated tick (same seq) is ignored
        }
        var n = acc.Build()!;
        Assert.Equal(120, n.Seconds);
        Assert.Equal(10, n.Ping(PingTargets.Gateway)!.LossPercent);
        Assert.Equal(4, n.Ping(PingTargets.Gateway)!.LossBursts);
        Assert.Equal(240, n.GameDownKbps); // 30 KB/s × 8
        var steam = Assert.Single(n.Others);
        Assert.Equal(8, steam.AvgDownMbps);
        Assert.Equal(60, steam.BusySeconds);

        var codes = Codes(n);
        Assert.Contains("network-local", codes);
        Assert.DoesNotContain("network-isp", codes);
        Assert.Contains("network-busy", codes);
        var f = SessionAnalyzer.Analyze(Session(n), [], new SessionOptions()).Findings.Single(x => x.Code == "network-local");
        Assert.Contains("по Wi-Fi", f.TextRu);

        var md = SessionMarkdown.Render(SessionAnalyzer.Analyze(Session(n), [], new SessionOptions()));
        Assert.Contains("## Network", md);
        Assert.Contains("| gateway | 192.168.1.1 |", md);
        Assert.Contains("| steam.exe |", md);
    }

    [Fact]
    public void Provider_loss_with_clean_router_blames_the_provider_and_silent_server_is_dropped()
    {
        var acc = new NetworkAccumulator("Game.exe");
        for (var i = 0; i < 100; i++)
            acc.Add(Tick(i, 2, i % 25 == 0 ? null : 12 + i % 2 * 30, null));
        var n = acc.Build()!;
        Assert.Null(n.Ping(PingTargets.GameServer)); // never answered: ICMP blocked, not a loss
        var codes = Codes(n);
        Assert.Contains("network-isp", codes);
        Assert.DoesNotContain("network-local", codes);
        Assert.DoesNotContain("network-busy", codes);
    }
}
