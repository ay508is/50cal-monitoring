using System.Buffers.Binary;
using System.Text;
using FiftyCal.Core.Processes;

namespace FiftyCal.Core.Tests;

public class ProcessActivityTests
{
    private const long Base = 0x7FF6_0000_0000;

    /// <summary>Builds what NtQuerySystemInformation(SystemProcessInformation) returns on x64: entries of 0x100 bytes, names after them.</summary>
    internal static byte[] Buffer(params RawProcess[] processes)
    {
        const int threadsAndName = 0x80;
        var size = processes.Length * (SystemProcessInfo.EntrySize + threadsAndName);
        var b = new byte[size];
        for (var i = 0; i < processes.Length; i++)
        {
            var p = processes[i];
            var at = i * (SystemProcessInfo.EntrySize + threadsAndName);
            var e = b.AsSpan(at);
            BinaryPrimitives.WriteUInt32LittleEndian(e, i == processes.Length - 1 ? 0u : (uint)(SystemProcessInfo.EntrySize + threadsAndName));
            BinaryPrimitives.WriteUInt32LittleEndian(e[0x10..], p.HardFaults);
            BinaryPrimitives.WriteInt64LittleEndian(e[0x20..], p.CreateTime);
            BinaryPrimitives.WriteInt64LittleEndian(e[0x28..], p.CpuTime100ns / 2);
            BinaryPrimitives.WriteInt64LittleEndian(e[0x30..], p.CpuTime100ns - p.CpuTime100ns / 2);
            var name = Encoding.Unicode.GetBytes(p.Name);
            var nameAt = at + SystemProcessInfo.EntrySize + 0x10;
            name.CopyTo(b, nameAt);
            BinaryPrimitives.WriteUInt16LittleEndian(e[0x38..], (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(e[0x3A..], (ushort)(name.Length + 2));
            BinaryPrimitives.WriteInt64LittleEndian(e[0x40..], p.Name.Length == 0 ? 0 : Base + nameAt);
            BinaryPrimitives.WriteInt64LittleEndian(e[0x50..], p.Pid);
            BinaryPrimitives.WriteInt64LittleEndian(e[0x90..], p.WorkingSetBytes);
            BinaryPrimitives.WriteInt64LittleEndian(e[0xB8..], p.PrivateBytes);
            BinaryPrimitives.WriteInt64LittleEndian(e[0xE8..], p.ReadBytes);
            BinaryPrimitives.WriteInt64LittleEndian(e[0xF0..], p.WriteBytes);
            BinaryPrimitives.WriteInt64LittleEndian(e[0xF8..], p.OtherBytes);
        }
        return b;
    }

    private static RawProcess P(int pid, string name, long cpuMs, long readMb = 0, uint faults = 0, long privMb = 100) =>
        new(pid, name, 1000 + pid, cpuMs * 10_000, readMb << 20, 0, 0, faults, privMb << 20, (privMb / 2) << 20);

    [Fact]
    public void Parses_the_native_layout()
    {
        var list = SystemProcessInfo.Parse(Buffer(P(0, "", 5000), P(1234, "Game.exe", 2500, readMb: 7, faults: 42, privMb: 3000)), Base);
        Assert.Equal(2, list.Count);
        Assert.Equal("Idle", list[0].Name);
        var g = list[1];
        Assert.Equal(1234, g.Pid);
        Assert.Equal("Game.exe", g.Name);
        Assert.Equal(25_000_000, g.CpuTime100ns);
        Assert.Equal(7L << 20, g.ReadBytes);
        Assert.Equal(42u, g.HardFaults);
        Assert.Equal(3000L << 20, g.PrivateBytes);
        Assert.Equal(1500L << 20, g.WorkingSetBytes);
    }

    [Fact]
    public void Rates_per_program_from_two_samples()
    {
        var t = new ProcessActivityTracker(logicalCpus: 8);
        var t0 = DateTimeOffset.UnixEpoch;
        Assert.Null(t.Update(t0, [P(10, "Game.exe", 1000), P(20, "chrome.exe", 100), P(21, "chrome.exe", 100)], null));
        var s = t.Update(t0.AddSeconds(2),
            [P(10, "Game.exe", 1000 + 4000, readMb: 100, faults: 600), P(20, "chrome.exe", 100 + 800), P(21, "chrome.exe", 100 + 800), P(30, "new.exe", 999)],
            new Dictionary<int, double> { [10] = 92.5 })!;

        var game = s.Find("game.exe")!;
        Assert.Equal(25, game.CpuPercent);          // 4 s of CPU in 2 s on 8 threads
        Assert.Equal(50, game.ReadMBps);
        Assert.Equal(300, game.HardFaultsPerSec);
        Assert.Equal(92.5, game.GpuPercent);
        var chrome = s.Find("chrome.exe")!;
        Assert.Equal(2, chrome.Instances);
        Assert.Equal(10, chrome.CpuPercent);
        Assert.Equal(0, chrome.GpuPercent);         // GPU data known, this program used none
        Assert.Equal(0, s.Find("new.exe")!.CpuPercent); // started in between: no rate yet
        Assert.Equal(300, s.HardFaultsPerSec);
        Assert.Equal("Game.exe", s.Processes[0].Name);
    }

    [Fact]
    public void Reused_pid_is_a_new_process()
    {
        var t = new ProcessActivityTracker(4);
        var t0 = DateTimeOffset.UnixEpoch;
        t.Update(t0, [P(10, "a.exe", 50_000)], null);
        var reused = P(10, "b.exe", 10) with { CreateTime = 99_999 };
        var s = t.Update(t0.AddSeconds(1), [reused], null)!;
        Assert.Equal(0, s.Find("b.exe")!.CpuPercent);
    }

    [Fact]
    public void Gpu_engines_sum_per_type_and_take_the_busiest_type()
    {
        var gpu = GpuEngineUsage.Aggregate([
            ("pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_0_engtype_3D", 60),
            ("pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_1_engtype_3D", 25),
            ("pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_5_engtype_Copy", 30),
            ("pid_99_luid_0x00000000_0x0000D1F2_phys_0_eng_8_engtype_VideoDecode", 12),
            ("garbage", 50),
        ]);
        Assert.Equal(85, gpu[1234]);
        Assert.Equal(12, gpu[99]);
        Assert.Equal(2, gpu.Count);
    }
}
