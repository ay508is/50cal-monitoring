using FiftyCal.Core.Latency;

namespace FiftyCal.Core.Tests;

public sealed class DriverLatencyTests
{
    [Fact]
    public void Calls_are_attributed_to_the_driver_that_contains_the_routine()
    {
        var a = new DriverLatencyAggregator();
        a.AddImage(0xFFFFF80000100000, 0x200000, @"\SystemRoot\System32\drivers\ndis.sys");
        a.AddImage(0xFFFFF80001000000, 0x4000000, @"\SystemRoot\System32\DriverStore\FileRepository\nv_dispi.inf_amd64\nvlddmkm.sys");
        a.Add(0xFFFFF80000100010, 0.1, isr: false);
        a.Add(0xFFFFF80000180000, 3.2, isr: false);
        a.Add(0xFFFFF80001000100, 0.3, isr: true);
        a.Add(0x1234, 0.05, isr: false);

        var rows = a.Rows();
        Assert.Equal(["ndis.sys", "nvlddmkm.sys", "unknown"], rows.Select(r => r.Driver));
        Assert.Equal(2, rows[0].Dpcs);
        Assert.Equal(3.3, rows[0].TotalMs);
        Assert.Equal(1, rows[0].Over2Ms);
        Assert.Equal(1, rows[1].Isrs);
        var report = new DriverLatencyReport { Drivers = rows };
        Assert.Equal("high", report.Verdict);
        Assert.Equal("ok", new DriverLatencyReport().Verdict);
    }
}
