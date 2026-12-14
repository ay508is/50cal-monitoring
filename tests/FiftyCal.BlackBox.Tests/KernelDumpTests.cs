using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using FiftyCal.BlackBox.Reporting;

namespace FiftyCal.BlackBox.Tests;

/// <summary>
/// Builds synthetic 64-bit kernel dumps with the same layout Windows uses (DUMP_HEADER64 + TRIAGE_DUMP64),
/// so the reader and the report can be tested without a real BSOD.
/// </summary>
internal static class FakeDump
{
    public const ulong NtBase = 0xFFFFF80450000000;
    public const ulong NvBase = 0xFFFFF80470000000;
    public const ulong WifiBase = 0xFFFFF80490000000;

    public static readonly (string Name, ulong Base, uint Size)[] DefaultModules =
    {
        ("ntoskrnl.exe", NtBase, 0x01046000),
        ("hal.dll", NtBase + 0x02000000, 0x6000),
        ("nvlddmkm.sys", NvBase, 0x05A00000),
        ("rtwlane.sys", WifiBase, 0x00800000),
    };

    public static byte[] Build(uint code, ulong[] parameters, uint dumpType = 4, int stride = 0xA8,
        (string Name, ulong Base, uint Size)[]? modules = null, ulong[]? stack = null, DateTimeOffset? crashTime = null)
    {
        modules ??= DefaultModules;
        stack ??= Array.Empty<ulong>();
        var b = new byte[0x8000];
        void U32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o), v);
        void U64(int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o), v);

        U32(0, 0x45474150); // PAGE
        U32(4, 0x34365544); // DU64
        U32(8, 0xF);
        U32(0xC, 26100);
        U32(0x34, 32);
        U32(0x38, code);
        for (var i = 0; i < 4; i++) U64(0x40 + i * 8, parameters[i]);
        U32(0xF98, dumpType);
        U64(0xFA8, (ulong)(crashTime ?? TestData.T0).UtcDateTime.ToFileTimeUtc());
        if (dumpType != 4) return b[..0x2000];

        const int listOffset = 0x3000;
        var poolOffset = listOffset + modules.Length * stride;
        var pool = poolOffset;
        for (var i = 0; i < modules.Length; i++)
        {
            var e = listOffset + i * stride;
            U32(e, (uint)pool);
            U64(e + 0x38, modules[i].Base);
            U32(e + 0x48, modules[i].Size);
            var name = Encoding.Unicode.GetBytes(modules[i].Name);
            U32(pool, (uint)modules[i].Name.Length);
            name.CopyTo(b, pool + 4);
            pool += 4 + name.Length + 2;
            pool = (pool + 7) & ~7;
        }
        var stackOffset = pool + 0x40;
        for (var i = 0; i < stack.Length; i++) U64(stackOffset + i * 8, stack[i]);

        // TRIAGE_DUMP64 at 0x2000
        U32(0x2000 + 0x28, (uint)stackOffset);
        U32(0x2000 + 0x2C, (uint)(stack.Length * 8));
        U32(0x2000 + 0x30, listOffset);
        U32(0x2000 + 0x34, (uint)modules.Length);
        U32(0x2000 + 0x38, (uint)poolOffset);
        U32(0x2000 + 0x3C, (uint)(pool - poolOffset));
        return b;
    }

    public static KernelDumpInfo Read(byte[] bytes) =>
        KernelDumpReader.Read(new MemoryStream(bytes), _ => null) ?? throw new InvalidOperationException("not parsed");

    public static string Write(string dir, string name, byte[] bytes)
    {
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }
}

public sealed class KernelDumpTests
{
    [Theory]
    [InlineData(0x98)]
    [InlineData(0xA8)]
    [InlineData(0xC8)]
    public void ReadsStopCodeAndNamesDriverFromFaultingAddress(int stride)
    {
        // 0xD1 DRIVER_IRQL_NOT_LESS_OR_EQUAL: parameter 4 is the address of the faulting instruction.
        var dump = FakeDump.Read(FakeDump.Build(0xD1, new ulong[] { 0x10UL, 2, 0, FakeDump.WifiBase + 0x1A2B3 }, stride: stride));

        Assert.Equal(0xD1u, dump.BugCheckCode);
        Assert.Equal("DRIVER_IRQL_NOT_LESS_OR_EQUAL", dump.BugCheckName);
        Assert.Equal(4, dump.LoadedModules);
        Assert.Equal(26100u, dump.OsBuild);
        Assert.Equal(TestData.T0, dump.CrashTime);
        Assert.NotNull(dump.FaultingModule);
        Assert.Equal("rtwlane.sys", dump.FaultingModule!.Module);
        Assert.Equal(0x1A2B3UL, dump.FaultingModule.Offset);
        Assert.False(dump.FaultingModule.IsWindowsComponent);
        Assert.Equal("Realtek Wi-Fi driver", dump.FaultingModule.Description);
        Assert.Contains("parameter 4", dump.FaultingModule.Source);
    }

    [Fact]
    public void TdrBsodPointsIntoGpuDriver()
    {
        var dump = FakeDump.Read(FakeDump.Build(0x116, new ulong[] { 0xFFFFA10000001000UL, FakeDump.NvBase + 0x10_0000, 0xFFFFFFFFC000009A, 4 }));
        Assert.Equal("nvlddmkm.sys", dump.FaultingModule?.Module);
        Assert.Equal("NVIDIA graphics driver", dump.FaultingModule?.Description);
    }

    [Fact]
    public void StopCodeWithoutAddressFallsBackToStackDrivers()
    {
        // 0x133 DPC_WATCHDOG_VIOLATION names no address: the stack shows which drivers were running.
        var stack = new[]
        {
            FakeDump.NtBase + 0x400000, 0x0UL, FakeDump.NvBase + 0x1000, 0x1234UL, FakeDump.NvBase + 0x2000,
            FakeDump.WifiBase + 0x10, FakeDump.NtBase + 0x500000, 0xFFFFC00000000000UL,
        };
        var dump = FakeDump.Read(FakeDump.Build(0x133, new ulong[] { 1UL, 0x1E00, 0xFFFFF80451AFB320, 0 }, stack: stack));

        Assert.Null(dump.FaultingModule);
        Assert.Equal(new[] { "nvlddmkm.sys", "rtwlane.sys" }, dump.StackDrivers.Select(d => d.Module));
        Assert.DoesNotContain(dump.StackDrivers, d => d.Module == "ntoskrnl.exe");
    }

    [Fact]
    public void AddressInsideWindowsIsReportedAsWindowsComponent()
    {
        var dump = FakeDump.Read(FakeDump.Build(0x3B, new ulong[] { 0xC0000005UL, FakeDump.NtBase + 0x2F0000, 0xFFFF9A0000000000, 0 },
            stack: new[] { FakeDump.WifiBase + 0x50 }));
        Assert.True(dump.FaultingModule!.IsWindowsComponent);
        Assert.Equal("rtwlane.sys", Assert.Single(dump.StackDrivers).Module);
    }

    [Fact]
    public void FullDumpGivesHeaderOnlyWithLimitation()
    {
        var dump = FakeDump.Read(FakeDump.Build(0x124, new ulong[] { 0UL, 0xFFFFB00000000000, 0xBE000000, 0x800400 }, dumpType: 5));
        Assert.Equal("WHEA_UNCORRECTABLE_ERROR", dump.BugCheckName);
        Assert.Equal("Bitmap full", dump.DumpType);
        Assert.Equal(0, dump.LoadedModules);
        Assert.Contains(dump.Limitations, l => l.Contains("no driver list", StringComparison.Ordinal));
    }

    [Fact]
    public void GarbageIsNotADump()
    {
        Assert.Null(KernelDumpReader.Read(new MemoryStream(Encoding.ASCII.GetBytes("MDMP this is a user-mode dump"))));
        Assert.Null(KernelDumpReader.Read(new MemoryStream(new byte[0x3000])));
        Assert.Null(KernelDumpReader.TryRead(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid() + ".dmp")));
    }

    [Fact]
    public void CorruptDriverListDoesNotThrow()
    {
        var bytes = FakeDump.Build(0xD1, new ulong[] { 0x10UL, 2, 0, FakeDump.WifiBase + 0x10 });
        for (var i = 0x3000; i < 0x3200; i++) bytes[i] = 0xEE;
        var dump = FakeDump.Read(bytes);
        Assert.Equal(0xD1u, dump.BugCheckCode);
        Assert.Null(dump.FaultingModule);
        Assert.Contains(dump.Limitations, l => l.Contains("unknown layout", StringComparison.Ordinal));
    }

    [Fact]
    public void BsodReportNamesTheDriverAsTopCause()
    {
        var info = FakeDump.Read(FakeDump.Build(0xD1, new ulong[] { 0x10UL, 2, 0, FakeDump.WifiBase + 0x1A2B3 }));
        var dump = new CrashDump(@"C:\Windows\Minidump\121426-12345-01.dmp", DumpKind.KernelMinidump, TestData.T0.AddMinutes(3), 2_000_000, info);
        // Only Kernel-Power 41 with code 0 so far (Windows sometimes logs no BugCheck event): the dump alone must make it a BSOD.
        var kp41 = TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", TestData.T0.AddMinutes(2), null, ("BugcheckCode", "0"));
        var ctx = TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, new[] { kp41 }, new[] { TestData.Sample(0), TestData.Sample(1) })
            with { Dumps = new[] { dump } };

        var report = CrashCorrelator.Analyze(ctx, "PC", "Windows", TestData.T0.AddMinutes(5));

        Assert.Equal(IncidentType.Bsod, report.Type);
        var top = report.Hypotheses[0];
        Assert.Equal("dump-driver:rtwlane.sys", top.Id);
        Assert.Contains("rtwlane.sys", top.Title);
        Assert.Contains(report.Facts, f => f.Contains("rtwlane.sys+0x1A2B3", StringComparison.Ordinal) && f.Contains("parameter 4", StringComparison.Ordinal));
        Assert.Contains("rtwlane.sys", report.Summary);
        // The driver is already named, so the report does not send the reader to WinDbg as the main step.
        Assert.DoesNotContain(report.Hypotheses.SelectMany(h => h.NextSteps), s => s.StartsWith("Open the minidump in WinDbg", StringComparison.Ordinal));

        var md = ReportWriter.ToMarkdown(report);
        Assert.Contains("**rtwlane.sys+0x1A2B3**", md);
        Assert.Contains("0xD1 DRIVER_IRQL_NOT_LESS_OR_EQUAL", md.Replace("0x000000D1", "0xD1"));

        var json = ReportWriter.ToJson(ReportDocumentBuilder.Build(report));
        using var doc = JsonDocument.Parse(json);
        var dumpJson = doc.RootElement.GetProperty("dumps")[0];
        Assert.Equal("kernel_minidump", dumpJson.GetProperty("kind").GetString());
        var analysis = dumpJson.GetProperty("analysis");
        Assert.Equal("0xFFFFF8049001A2B3", analysis.GetProperty("parameters")[3].GetString());
        Assert.Equal("rtwlane.sys", analysis.GetProperty("faulting_module").GetProperty("module").GetString());
        Assert.Equal("2.0", doc.RootElement.GetProperty("schema_version").GetString());
    }

    [Fact]
    public void LiveKernelReportIsNotCalledABsod()
    {
        var info = FakeDump.Read(FakeDump.Build(0x141, new ulong[] { 0xFFFFA00000000000UL, FakeDump.NvBase + 0x500, 0, 0 }));
        var dump = new CrashDump(@"C:\Windows\LiveKernelReports\WATCHDOG\WATCHDOG-20261213-2001.dmp", DumpKind.LiveKernelReport, TestData.T0, 500_000, info);
        var ctx = TestData.Context(IncidentTrigger.LiveEvent, Array.Empty<SystemEvent>(), new[] { TestData.Sample(0) }, rebooted: null) with { Dumps = new[] { dump } };

        var report = CrashCorrelator.Analyze(ctx, "PC", "Windows", TestData.T0.AddMinutes(1));

        Assert.NotEqual(IncidentType.Bsod, report.Type);
        Assert.Contains(report.Facts, f => f.StartsWith("Live kernel report", StringComparison.Ordinal));
    }
}

public sealed class LateDumpTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class LateDumps(Func<IReadOnlyList<CrashDump>> current) : IDumpLocator
    {
        public IReadOnlyList<CrashDump> Find(DateTimeOffset from, DateTimeOffset to) => current();
    }

    [Fact]
    public async Task MinidumpWrittenAfterStartUpdatesTheReport()
    {
        var time = new ManualTime(TestData.T0);
        var minidumps = Path.Combine(_dir, "Minidump");
        IReadOnlyList<CrashDump> dumps = Array.Empty<CrashDump>();
        BlackBoxRecorder New() => new(
            new BlackBoxOptions
            {
                DataDirectory = Path.Combine(_dir, "bb"), FallbackDataDirectory = Path.Combine(_dir, "bb2"), JournalFlushInterval = TimeSpan.Zero,
                LateDumpWait = TimeSpan.FromHours(1), LateDumpPollInterval = TimeSpan.FromMilliseconds(20),
            },
            new FakeEventSource(), watcher: null, new LateDumps(() => dumps), time: time, bootTime: () => TestData.T0.AddMinutes(4));

        var crashed = New();
        crashed.Start();
        for (var i = 0; i < 10; i++) crashed.Record(TestData.Sample(i));
        // No Stop(): BSOD.

        time.Now = TestData.T0.AddMinutes(5);
        using var after = New();
        var first = after.Start();
        Assert.NotNull(first);
        Assert.NotEqual(IncidentType.Bsod, first!.Report.Type);

        // Windows extracts the minidump a little later.
        var path = FakeDump.Write(minidumps, "121326-9000-01.dmp", FakeDump.Build(0x116, new ulong[] { 0x1UL, FakeDump.NvBase + 0x100, 0, 0 }));
        dumps = new[] { new CrashDump(path, DumpKind.KernelMinidump, TestData.T0.AddMinutes(5), new FileInfo(path).Length) };
        await after.LateDumpTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var json = await File.ReadAllTextAsync(first.JsonPath);
        Assert.Contains("\"type\": \"bsod\"", json);
        Assert.Contains("nvlddmkm.sys", json);
        Assert.Contains("nvlddmkm.sys", await File.ReadAllTextAsync(first.MarkdownPath));
    }
}

public sealed class DumpCommandTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void SummarizesExistingDumpsInAFolder()
    {
        FakeDump.Write(_dir, "a.dmp", FakeDump.Build(0xD1, new ulong[] { 0x10, 2, 0, FakeDump.WifiBase + 0x99 }));
        FakeDump.Write(_dir, "b.dmp", FakeDump.Build(0x116, new ulong[] { 1, FakeDump.NvBase + 0x99, 0, 0 }));
        File.WriteAllText(Path.Combine(_dir, "junk.dmp"), "not a dump");

        var md = Reporting.DumpCommand.Run(_dir);

        Assert.Contains("**rtwlane.sys+0x99**", md);
        Assert.Contains("**nvlddmkm.sys+0x99**", md);
        Assert.Contains("DDU", md);
        Assert.Contains("Could not be read", md);
        Assert.Contains("different stop codes", md);
    }

    [Fact]
    public void EmptyFolderSaysSo() => Assert.Contains("No .dmp files", Reporting.DumpCommand.Run(_dir));
}
