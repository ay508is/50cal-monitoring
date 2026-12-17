using System.Net;
using FiftyCal.Core.Network;

namespace FiftyCal.Core.Tests;

public sealed class NetworkQualityTests
{
    [Fact]
    public void Ping_stats_loss_jitter_bursts_and_spikes()
    {
        var a = new PingAccumulator(PingTargets.Gateway, "192.168.1.1");
        foreach (var r in new double?[] { 2, 4, 2, 4, null, null, null, 2, 80, 2, null })
            a.Add(r);
        var s = a.Build();
        Assert.Equal(11, s.Sent);
        Assert.Equal(4, s.Lost);
        Assert.Equal(36.36, s.LossPercent);
        Assert.Equal(1, s.LossBursts);
        Assert.Equal(1, s.Spikes);
        Assert.Equal(80, s.MaxMs);
        // |4-2|,|2-4|,|4-2|,|2-4|,|80-2|,|2-80| over 6 pairs
        Assert.Equal(27.3, s.JitterMs);
    }

    [Theory]
    [InlineData("192.168.0.1", true)]
    [InlineData("10.20.30.40", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("172.32.1.1", false)]
    [InlineData("100.70.1.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    public void Private_addresses(string ip, bool isPrivate) => Assert.Equal(isPrivate, NetAddress.IsPrivate(IPAddress.Parse(ip)));

    [Fact]
    public void Isp_hop_is_the_first_hop_outside_home_and_is_masked()
    {
        IPAddress?[] hops = [IPAddress.Parse("192.168.1.1"), IPAddress.Parse("10.0.0.1"), null, IPAddress.Parse("100.64.3.1"), IPAddress.Parse("93.184.216.34")];
        Assert.Equal(IPAddress.Parse("100.64.3.1"), NetAddress.IspHop(hops));
        Assert.Null(NetAddress.IspHop([IPAddress.Parse("192.168.1.1"), null]));
        Assert.Equal("93.184.x.x", NetAddress.Mask(IPAddress.Parse("93.184.216.34")));
        Assert.False(NetAddress.IsPublic(IPAddress.Parse("239.255.255.250")));
    }

    [Fact]
    public void Traffic_per_program_and_sticky_game_server()
    {
        var agg = new NetworkTrafficAggregator { GamePid = 100 };
        var server = IPAddress.Parse("185.25.182.77");
        var other = IPAddress.Parse("151.101.1.1");
        for (var i = 0; i < 60; i++) agg.Add(100, server, 200, received: i % 2 == 0);
        agg.Add(100, other, 1400, received: true);              // one big TCP download from a CDN: fewer packets
        agg.Add(100, IPAddress.Parse("192.168.1.20"), 50, true); // LAN peer is never the server
        agg.Add(200, other, 5 * 1024 * 1024, received: true);
        agg.Add(201, other, 5 * 1024 * 1024, received: true);

        var names = new Dictionary<int, string> { [100] = "Game.exe", [200] = "steam.exe", [201] = "steam.exe" };
        var (traffic, srv) = agg.Flush(2, pid => names.GetValueOrDefault(pid));
        Assert.Equal(server, srv);
        Assert.Equal("steam.exe", traffic[0].Name);
        Assert.Equal(5120, traffic[0].DownKBps);
        Assert.Equal("Game.exe", traffic[1].Name);

        // Next second without game packets: the server stays (decays slowly), traffic resets.
        var (t2, srv2) = agg.Flush(1, pid => names.GetValueOrDefault(pid));
        Assert.Empty(t2);
        Assert.Equal(server, srv2);
    }
}
