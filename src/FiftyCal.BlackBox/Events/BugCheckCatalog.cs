namespace FiftyCal.BlackBox.Events;

public enum CauseCategory { Unknown, Gpu, Driver, Memory, Storage, CpuOrPlatform, Power, Thermal, Software }

public sealed record BugCheckInfo(uint Code, string Name, CauseCategory Category, string Hint);

/// <summary>Common BSOD stop codes for gaming PCs, with the usual suspects.</summary>
public static class BugCheckCatalog
{
    private static readonly Dictionary<uint, BugCheckInfo> Known = new BugCheckInfo[]
    {
        new(0x0A, "IRQL_NOT_LESS_OR_EQUAL", CauseCategory.Driver, "A driver touched memory at the wrong IRQL. Often a faulty driver, sometimes unstable RAM/overclock."),
        new(0x1A, "MEMORY_MANAGEMENT", CauseCategory.Memory, "Memory manager found corruption. Test RAM (MemTest86), disable XMP/EXPO, check overclock."),
        new(0x1E, "KMODE_EXCEPTION_NOT_HANDLED", CauseCategory.Driver, "Kernel-mode exception. Look at the faulting driver in the minidump."),
        new(0x19, "BAD_POOL_HEADER", CauseCategory.Driver, "Pool corruption, usually a driver; sometimes RAM."),
        new(0x3B, "SYSTEM_SERVICE_EXCEPTION", CauseCategory.Driver, "Exception in a system call. Frequent culprits: GPU driver, anti-cheat, antivirus."),
        new(0x50, "PAGE_FAULT_IN_NONPAGED_AREA", CauseCategory.Memory, "Invalid memory reference. Faulty RAM or driver."),
        new(0x7A, "KERNEL_DATA_INPAGE_ERROR", CauseCategory.Storage, "Could not read kernel data from the page file. Check disk health (SMART), cables, storage driver."),
        new(0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", CauseCategory.Driver, "A system thread crashed. Minidump names the driver."),
        new(0x7F, "UNEXPECTED_KERNEL_MODE_TRAP", CauseCategory.CpuOrPlatform, "CPU trap in kernel. Often hardware or overclock instability."),
        new(0x9F, "DRIVER_POWER_STATE_FAILURE", CauseCategory.Driver, "A driver hung during sleep/wake or power transition."),
        new(0xC2, "BAD_POOL_CALLER", CauseCategory.Driver, "A driver made a bad pool request."),
        new(0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", CauseCategory.Driver, "A driver accessed paged memory at high IRQL. Minidump names the driver (network/GPU/audio are frequent)."),
        new(0xEF, "CRITICAL_PROCESS_DIED", CauseCategory.Software, "A critical Windows process died. Check disk/system files (sfc /scannow, DISM)."),
        new(0xF4, "CRITICAL_OBJECT_TERMINATION", CauseCategory.Storage, "Critical process terminated, often because the system disk stopped responding."),
        new(0x101, "CLOCK_WATCHDOG_TIMEOUT", CauseCategory.CpuOrPlatform, "A CPU core stopped responding. Typical for CPU overclock/undervolt or unstable CPU."),
        new(0x109, "CRITICAL_STRUCTURE_CORRUPTION", CauseCategory.Memory, "Kernel structure modified. Bad driver or bad RAM."),
        new(0x116, "VIDEO_TDR_FAILURE", CauseCategory.Gpu, "GPU did not recover from a timeout. GPU driver, GPU overclock, GPU temperature or power."),
        new(0x117, "VIDEO_TDR_TIMEOUT_DETECTED", CauseCategory.Gpu, "GPU timeout. Same suspects as 0x116."),
        new(0x119, "VIDEO_SCHEDULER_INTERNAL_ERROR", CauseCategory.Gpu, "GPU scheduler error. GPU driver or GPU hardware."),
        new(0x124, "WHEA_UNCORRECTABLE_ERROR", CauseCategory.CpuOrPlatform, "Hardware reported a fatal error (CPU, RAM, PCIe). Undo overclock/undervolt, check temperatures and power."),
        new(0x133, "DPC_WATCHDOG_VIOLATION", CauseCategory.Driver, "A driver ran too long. Often storage (SATA AHCI/NVMe) driver or firmware."),
        new(0x139, "KERNEL_SECURITY_CHECK_FAILURE", CauseCategory.Driver, "Kernel detected corrupted data. Driver bug or bad RAM."),
        new(0x13A, "KERNEL_MODE_HEAP_CORRUPTION", CauseCategory.Driver, "Kernel heap corrupted, usually by a driver."),
        new(0x154, "UNEXPECTED_STORE_EXCEPTION", CauseCategory.Storage, "Memory store component error. Often the disk or its driver."),
        new(0x1000007E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED_M", CauseCategory.Driver, "Same as 0x7E."),
        new(0x1000008E, "KERNEL_MODE_EXCEPTION_NOT_HANDLED_M", CauseCategory.Driver, "Kernel-mode exception. Often RAM or a driver."),
    }.ToDictionary(b => b.Code);

    public static BugCheckInfo Describe(uint code) =>
        Known.TryGetValue(code, out var info)
            ? info
            : new BugCheckInfo(code, $"0x{code:X}", CauseCategory.Unknown, "Unknown stop code; analyze the minidump (WinDbg: !analyze -v).");

    public static string Format(uint code) => $"0x{code:X8}";
}
