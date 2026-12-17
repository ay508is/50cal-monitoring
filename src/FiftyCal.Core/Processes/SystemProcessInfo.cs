using System.Buffers.Binary;
using System.Text;

namespace FiftyCal.Core.Processes;

/// <summary>Counters of one process as Windows keeps them (totals since the process started).</summary>
public readonly record struct RawProcess(
    int Pid,
    string Name,
    long CreateTime,
    long CpuTime100ns,
    long ReadBytes,
    long WriteBytes,
    long OtherBytes,
    uint HardFaults,
    long PrivateBytes,
    long WorkingSetBytes);

/// <summary>
/// Parses the result of NtQuerySystemInformation(SystemProcessInformation): every process with CPU time, memory,
/// I/O and hard page faults in one call, without opening any process (works for protected processes and anti-cheats too).
/// Layout of SYSTEM_PROCESS_INFORMATION on 64-bit Windows (sizeof = 0x100, phnt / Process Hacker):
/// 0x00 NextEntryOffset, 0x10 HardFaultCount, 0x20 CreateTime, 0x28 UserTime, 0x30 KernelTime,
/// 0x38 ImageName (USHORT Length, USHORT MaximumLength, 4 bytes padding, PWSTR Buffer at 0x40), 0x50 UniqueProcessId,
/// 0x90 WorkingSetSize, 0xB8 PagefileUsage (= private bytes), 0xE8 ReadTransferCount, 0xF0 WriteTransferCount,
/// 0xF8 OtherTransferCount.
/// </summary>
public static class SystemProcessInfo
{
    public const int EntrySize = 0x100;

    /// <param name="buffer">The buffer NtQuerySystemInformation filled.</param>
    /// <param name="bufferAddress">Its address: image names are pointers into the same buffer.</param>
    public static List<RawProcess> Parse(ReadOnlySpan<byte> buffer, long bufferAddress)
    {
        var list = new List<RawProcess>(256);
        var offset = 0;
        while (offset >= 0 && offset + EntrySize <= buffer.Length)
        {
            var e = buffer.Slice(offset);
            var next = BinaryPrimitives.ReadUInt32LittleEndian(e);
            var pid = (int)BinaryPrimitives.ReadInt64LittleEndian(e[0x50..]);
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(e[0x38..]);
            var namePtr = BinaryPrimitives.ReadInt64LittleEndian(e[0x40..]);
            var name = "";
            if (nameLen > 0 && namePtr != 0)
            {
                var at = namePtr - bufferAddress;
                if (at >= 0 && at + nameLen <= buffer.Length) name = Encoding.Unicode.GetString(buffer.Slice((int)at, nameLen));
            }
            if (pid == 0) name = "Idle";
            list.Add(new RawProcess(
                pid,
                name,
                BinaryPrimitives.ReadInt64LittleEndian(e[0x20..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0x28..]) + BinaryPrimitives.ReadInt64LittleEndian(e[0x30..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0xE8..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0xF0..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0xF8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(e[0x10..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0xB8..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[0x90..])));
            if (next == 0) break;
            offset += (int)next;
        }
        return list;
    }
}
