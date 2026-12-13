namespace FiftyCal.BlackBox.Tests;

public sealed class EventTests
{
    [Theory]
    [InlineData("Microsoft-Windows-Kernel-Power", 41, "Critical", EventKind.KernelPowerUnexpected)]
    [InlineData("Microsoft-Windows-WER-SystemErrorReporting", 1001, "Error", EventKind.BugCheck)]
    [InlineData("Microsoft-Windows-WHEA-Logger", 18, "Error", EventKind.WheaFatal)]
    [InlineData("Microsoft-Windows-WHEA-Logger", 19, "Warning", EventKind.WheaCorrected)]
    [InlineData("Display", 4101, "Warning", EventKind.GpuTdr)]
    [InlineData("Application Error", 1000, "Error", EventKind.AppCrash)]
    [InlineData("Windows Error Reporting", 1001, "Information", EventKind.WerReport)]
    [InlineData("nvlddmkm", 13, "Information", EventKind.Other)]
    [InlineData("nvlddmkm", 153, "Error", EventKind.GpuDriverError)]
    public void ClassifiesEvents(string provider, int id, string level, EventKind expected) =>
        Assert.Equal(expected, EventCatalog.Classify(provider, id, level, new Dictionary<string, string>()));

    [Fact]
    public void ParsesBugCheckCodeFromParam1()
    {
        var e = TestData.Event("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, "Error", TestData.T0, null,
            ("param1", "0x00000116 (0xffffb20c1a0e9460, 0xfffff8067e0b8f10, 0xffffffffc000009a, 0x0000000000000004)"));
        Assert.Equal(0x116u, CrashCorrelator.ParseBugCheckCode(e));
    }

    [Fact]
    public void ParsesUnnamedAppErrorData()
    {
        const string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Provider Name="Application Error" /><EventID>1000</EventID></System>
              <EventData><Data>Game.exe</Data><Data>1.0.0.0</Data><Data>65a1b2c3</Data><Data>nvwgf2umx.dll</Data><Data>31.0.15.5222</Data><Data>65a1b2c4</Data><Data>c0000005</Data></EventData>
            </Event>
            """;
        var data = EventXmlParser.ParseData(xml, "Application Error", 1000);
        Assert.Equal("Game.exe", data["AppName"]);
        Assert.Equal("nvwgf2umx.dll", data["ModuleName"]);
        Assert.Equal("c0000005", data["ExceptionCode"]);
    }

    [Fact]
    public void ParsesNamedKernelPowerData()
    {
        const string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Provider Name="Microsoft-Windows-Kernel-Power" /><EventID>41</EventID></System>
              <EventData><Data Name="BugcheckCode">0</Data><Data Name="PowerButtonTimestamp">133789</Data></EventData>
            </Event>
            """;
        var data = EventXmlParser.ParseData(xml, "Microsoft-Windows-Kernel-Power", 41);
        Assert.Equal("0", data["BugcheckCode"]);
        Assert.Equal("133789", data["PowerButtonTimestamp"]);
    }
}
