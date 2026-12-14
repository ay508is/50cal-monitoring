using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.BlackBox.Events;

/// <summary>A kernel module (driver) loaded at the moment of the crash, as listed in a minidump.</summary>
public sealed record DumpModule(string Name, ulong Base, uint Size)
{
    public bool Contains(ulong address) => address >= Base && address - Base < Size;
}

/// <summary>
/// Where an address from the dump points to. <see cref="Source"/> says which address it was
/// ("bugcheck parameter 2 (address of the faulting instruction)", "crashing thread's stack").
/// </summary>
public sealed record DumpCulprit(
    string Module,
    string? Description,
    bool IsWindowsComponent,
    [property: JsonConverter(typeof(HexUInt64Converter))] ulong Address,
    [property: JsonConverter(typeof(HexUInt64Converter))] ulong Offset,
    string Source,
    string? InstalledFile = null,
    string? InstalledVersion = null,
    string? InstalledCompany = null);

/// <summary>
/// What could be read from a Windows kernel crash dump (C:\Windows\Minidump\*.dmp, MEMORY.DMP, LiveKernelReports\*.dmp)
/// without a debugger and without symbols. Everything here is read from the file itself.
/// </summary>
public sealed record KernelDumpInfo(
    string DumpType,
    uint BugCheckCode,
    string BugCheckName,
    [property: JsonConverter(typeof(HexUInt64ListConverter))] IReadOnlyList<ulong> Parameters,
    DateTimeOffset? CrashTime,
    uint OsBuild,
    uint Processors,
    int LoadedModules,
    /// <summary>The module that contains the faulting address named by the stop code itself (bugcheck parameter). Null if the code names no address or the address is outside every module.</summary>
    DumpCulprit? FaultingModule,
    /// <summary>Non-Windows drivers whose code addresses were found on the crashing thread's stack, most frequent first. Raw scan: may include stale values.</summary>
    IReadOnlyList<DumpCulprit> StackDrivers,
    /// <summary>Why some part could not be read (dump type without a driver list, truncated file...).</summary>
    IReadOnlyList<string> Limitations)
{
    public string BugCheckCodeText => BugCheckCatalog.Format(BugCheckCode);
}

/// <summary>
/// Minimal parser of 64-bit Windows kernel dumps (header "PAGEDU64").
///  - Header (0x2000 bytes, all dump types): stop code, 4 parameters, crash time, dump type.
///  - Small memory dump / triage dump (type 4, the files in C:\Windows\Minidump): also the loaded driver list
///    and the raw stack of the crashing thread, which give the faulting driver.
/// Layout follows the public DUMP_HEADER64 definition and the TRIAGE_DUMP64 layout used by open-source dump tools
/// (nforest/dumplib DMPTemplate.bt, 0vercl0k/kdmp-parser). The driver entry size changes between Windows versions,
/// so it is detected by validating the entries instead of being hard-coded.
/// </summary>
public static class KernelDumpReader
{
    private const uint SignaturePage = 0x45474150; // "PAGE"
    private const uint ValidDump64 = 0x34365544;   // "DU64"
    private const uint ValidDump32 = 0x504D5544;   // "DUMP"
    private const int HeaderSize = 0x2000;
    private const int TriageHeaderSize = 0x80;
    private const int MaxDriverCount = 4096;
    private const int MaxStackBytes = 64 * 1024;

    /// <summary>
    /// Stop codes whose parameter is the address of the code that failed (1-based index), per Microsoft's bug check reference.
    /// GUESS-free: only codes where the docs name the parameter as the faulting/referencing instruction address
    /// or a pointer into the responsible driver (0x116/0x117).
    /// </summary>
    private static readonly Dictionary<uint, (int Index, string Meaning)> AddressParameter = new()
    {
        [0x0A] = (4, "address of the instruction that referenced the memory"),
        [0xD1] = (4, "address of the instruction that referenced the memory"),
        [0x1E] = (2, "address where the exception occurred"),
        [0x7E] = (2, "address where the exception occurred"),
        [0x1000007E] = (2, "address where the exception occurred"),
        [0x8E] = (2, "address where the exception occurred"),
        [0x1000008E] = (2, "address where the exception occurred"),
        [0x3B] = (2, "address of the instruction that caused the exception"),
        [0x50] = (3, "address of the instruction that referenced the memory"),
        [0xC5] = (4, "address of the instruction that referenced the memory"),
        [0xD5] = (3, "address of the instruction that referenced the memory"),
        [0xD6] = (3, "address of the instruction that referenced the memory"),
        [0x116] = (2, "pointer into the responsible display driver"),
        [0x117] = (2, "pointer into the responsible display driver"),
    };

    /// <summary>Reads a dump. Returns null if the file is not a 64-bit kernel dump or cannot be opened.</summary>
    public static KernelDumpInfo? TryRead(string path, Func<string, DriverFileInfo?>? installedDriverInfo = null)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Read(fs, installedDriverInfo);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static KernelDumpInfo? Read(Stream stream, Func<string, DriverFileInfo?>? installedDriverInfo = null)
    {
        var lookup = installedDriverInfo ?? DriverFileInfo.ForInstalledDriver;
        var cache = new Dictionary<string, DriverFileInfo?>(StringComparer.OrdinalIgnoreCase);
        installedDriverInfo = name => cache.TryGetValue(name, out var v) ? v : cache[name] = lookup(name);
        var header = ReadAt(stream, 0, HeaderSize);
        if (header.Length < 0x1000) return null;
        var sig = U32(header, 0);
        var valid = U32(header, 4);
        if (sig != SignaturePage) return null;
        if (valid == ValidDump32) return null; // 32-bit Windows: not supported (gaming PCs are 64-bit)
        if (valid != ValidDump64) return null;

        var limitations = new List<string>();
        var code = U32(header, 0x38);
        var parameters = new[] { U64(header, 0x40), U64(header, 0x48), U64(header, 0x50), U64(header, 0x58) };
        var dumpType = header.Length >= 0xF9C ? U32(header, 0xF98) : 0;
        DateTimeOffset? crashTime = null;
        if (header.Length >= 0xFB0)
        {
            var ft = (long)U64(header, 0xFA8);
            if (ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc())
                crashTime = new DateTimeOffset(DateTime.FromFileTimeUtc(ft), TimeSpan.Zero);
        }

        var modules = new List<DumpModule>();
        var stackHits = new List<(DumpModule Module, ulong Address)>();
        if (dumpType == 4)
            ReadTriage(stream, modules, stackHits, limitations);
        else
            limitations.Add($"Dump type {DumpTypeName(dumpType)} has no driver list in its header; only the stop code and parameters were read. Use WinDbg `!analyze -v` for the faulting driver.");

        DumpCulprit? faulting = null;
        if (AddressParameter.TryGetValue(code, out var ap))
        {
            var addr = parameters[ap.Index - 1];
            var module = modules.FirstOrDefault(m => m.Contains(addr));
            if (module is not null)
                faulting = Culprit(module, addr, $"bugcheck parameter {ap.Index} ({ap.Meaning})", installedDriverInfo);
            else if (modules.Count > 0 && addr != 0)
                limitations.Add($"Bugcheck parameter {ap.Index} (0x{addr:X}) does not point into any loaded driver (it may be in an unloaded driver or in dynamically allocated code).");
        }

        var stackDrivers = stackHits
            .Where(h => !DriverCatalog.IsWindowsComponent(h.Module.Name))
            .GroupBy(h => h.Module)
            .OrderByDescending(g => g.Count())
            .Take(5)
            .Select(g => Culprit(g.Key, g.First().Address, $"crashing thread's stack ({g.Count()} address(es))", installedDriverInfo))
            .ToList();

        return new KernelDumpInfo(
            DumpTypeName(dumpType),
            code,
            BugCheckCatalog.Describe(code).Name,
            parameters,
            crashTime,
            U32(header, 0x0C),
            U32(header, 0x34),
            modules.Count,
            faulting,
            stackDrivers,
            limitations);
    }

    private static DumpCulprit Culprit(DumpModule m, ulong address, string source, Func<string, DriverFileInfo?> installed)
    {
        DriverFileInfo? file = null;
        try { file = installed(m.Name); } catch (Exception) { }
        return new DumpCulprit(m.Name, DriverCatalog.Describe(m.Name), DriverCatalog.IsWindowsComponent(m.Name), address, address - m.Base, source,
            file?.Path, file?.Version, file?.Company);
    }

    private static void ReadTriage(Stream stream, List<DumpModule> modules, List<(DumpModule, ulong)> stackHits, List<string> limitations)
    {
        var t = ReadAt(stream, HeaderSize, TriageHeaderSize);
        if (t.Length < 0x50) { limitations.Add("The minidump is truncated: no triage header."); return; }

        var driverListOffset = U32(t, 0x30);
        var driverCount = U32(t, 0x34);
        var stringPoolOffset = U32(t, 0x38);
        var stringPoolSize = U32(t, 0x3C);
        var callStackOffset = U32(t, 0x28);
        var callStackSize = U32(t, 0x2C);

        if (driverCount == 0 || driverCount > MaxDriverCount || driverListOffset < HeaderSize || driverListOffset >= stream.Length)
        {
            limitations.Add("The minidump has no readable driver list.");
            return;
        }

        var found = ReadDriverList(stream, driverListOffset, (int)driverCount, stringPoolOffset, stringPoolSize);
        if (found is null)
        {
            limitations.Add("The driver list in the minidump has an unknown layout (new Windows version?); the faulting driver could not be named. Use WinDbg `!analyze -v`.");
            return;
        }
        modules.AddRange(found);

        if (callStackOffset >= HeaderSize && callStackSize > 0 && callStackOffset < stream.Length)
        {
            var stack = ReadAt(stream, callStackOffset, (int)Math.Min(callStackSize, MaxStackBytes));
            for (var i = 0; i + 8 <= stack.Length; i += 8)
            {
                var v = U64(stack, i);
                if (v < 0xFFFF800000000000UL) continue; // only kernel-space addresses
                var m = modules.FirstOrDefault(x => x.Contains(v));
                if (m is not null) stackHits.Add((m, v));
            }
        }
        else
        {
            limitations.Add("The minidump has no stack of the crashing thread.");
        }
    }

    /// <summary>
    /// DUMP_DRIVER_ENTRY64 = { ULONG DriverNameOffset; KLDR_DATA_TABLE_ENTRY64 LdrEntry (at +8) }.
    /// In KLDR_DATA_TABLE_ENTRY64 DllBase is at +0x30 and SizeOfImage at +0x40 since XP; the total size grew over time.
    /// Try plausible entry sizes and keep the first one where every entry is consistent.
    /// </summary>
    internal static List<DumpModule>? ReadDriverList(Stream stream, uint listOffset, int count, uint poolOffset, uint poolSize)
    {
        const int maxStride = 0x200;
        var raw = ReadAt(stream, listOffset, count * maxStride);
        for (var stride = 0x90; stride <= maxStride; stride += 8)
        {
            if ((long)stride * count > raw.Length) break;
            // Tolerate a few odd entries (GUESS: up to 10%), but a wrong stride turns almost every entry into garbage.
            var list = new List<DumpModule>(count);
            var bad = 0;
            for (var i = 0; i < count && bad <= count / 10; i++)
            {
                var e = i * stride;
                var nameOffset = U32(raw, e);
                var dllBase = U64(raw, e + 0x38);
                var size = U32(raw, e + 0x48);
                var name = dllBase < 0xFFFF800000000000UL || size == 0 || size > 0x40000000
                    || (poolSize > 0 && (nameOffset < poolOffset || nameOffset >= (ulong)poolOffset + poolSize))
                    ? null
                    : ReadDumpString(stream, nameOffset);
                if (name is null || !LooksLikeModuleName(name)) { bad++; continue; }
                list.Add(new DumpModule(Path.GetFileName(name), dllBase, size));
            }
            if (bad <= count / 10 && list.Count > 0) return list;
        }
        return null;
    }

    /// <summary>DUMP_STRING = { ULONG Length (in characters); WCHAR Buffer[Length + 1] }.</summary>
    private static string? ReadDumpString(Stream stream, uint offset)
    {
        var lenBytes = ReadAt(stream, offset, 4);
        if (lenBytes.Length < 4) return null;
        var len = U32(lenBytes, 0);
        if (len == 0 || len > 260) return null;
        var buf = ReadAt(stream, offset + 4, (int)len * 2);
        if (buf.Length < len * 2) return null;
        return Encoding.Unicode.GetString(buf);
    }

    private static bool LooksLikeModuleName(string s) =>
        s.Length >= 3 && s.All(c => c >= 0x20 && c < 0x7F || char.IsLetterOrDigit(c)) && s.Contains('.');

    public static string DumpTypeName(uint t) => t switch
    {
        1 => "Full",
        2 => "Kernel",
        4 => "Small (minidump)",
        5 => "Bitmap full",
        6 => "Bitmap kernel",
        8 => "Kernel memory",
        9 => "Kernel and user memory",
        0xA => "Complete memory",
        _ => $"unknown ({t})",
    };

    private static byte[] ReadAt(Stream s, long offset, int count)
    {
        if (offset < 0 || offset >= s.Length || count <= 0) return Array.Empty<byte>();
        count = (int)Math.Min(count, s.Length - offset);
        var buf = new byte[count];
        s.Seek(offset, SeekOrigin.Begin);
        var read = 0;
        while (read < count)
        {
            var n = s.Read(buf, read, count - read);
            if (n == 0) break;
            read += n;
        }
        return read == count ? buf : buf[..read];
    }

    private static uint U32(byte[] b, int o) => o + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)) : 0;
    private static ulong U64(byte[] b, int o) => o + 8 <= b.Length ? BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o)) : 0;
}

/// <summary>Version info of a driver file installed on this PC now (it may have changed since the crash).</summary>
public sealed record DriverFileInfo(string Path, string? Version, string? Company)
{
    public static DriverFileInfo? ForInstalledDriver(string moduleName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var windir = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        foreach (var dir in new[] { System.IO.Path.Combine(windir, "System32", "drivers"), System.IO.Path.Combine(windir, "System32") })
        {
            var p = System.IO.Path.Combine(dir, moduleName);
            if (!File.Exists(p)) continue;
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(p);
                return new DriverFileInfo(p, Blank(v.FileVersion), Blank(v.CompanyName));
            }
            catch (Exception) { return new DriverFileInfo(p, null, null); }
        }
        // Modern GPU/Wi-Fi drivers (nvlddmkm.sys, amdkmdag.sys...) run straight from the driver store.
        try
        {
            var store = System.IO.Path.Combine(windir, "System32", "DriverStore", "FileRepository");
            var newest = Directory.Exists(store)
                ? Directory.EnumerateFiles(store, moduleName, SearchOption.AllDirectories).Select(f => new FileInfo(f)).MaxBy(f => f.LastWriteTimeUtc)
                : null;
            if (newest is not null)
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(newest.FullName);
                return new DriverFileInfo(newest.FullName, Blank(v.FileVersion), Blank(v.CompanyName));
            }
        }
        catch (Exception) { }
        return null;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>Kernel addresses in JSON as "0xFFFFF80312345678": exact (JSON numbers lose precision above 2^53) and readable.</summary>
public sealed class HexUInt64Converter : JsonConverter<ulong>
{
    public override ulong Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number ? reader.GetUInt64() : Parse(reader.GetString());

    public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options) => writer.WriteStringValue($"0x{value:X}");

    internal static ulong Parse(string? s)
    {
        s = s?.Trim() ?? "";
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : ulong.Parse(s, CultureInfo.InvariantCulture);
    }
}

public sealed class HexUInt64ListConverter : JsonConverter<IReadOnlyList<ulong>>
{
    public override IReadOnlyList<ulong> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var list = new List<ulong>();
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("array expected");
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            list.Add(reader.TokenType == JsonTokenType.Number ? reader.GetUInt64() : HexUInt64Converter.Parse(reader.GetString()));
        return list;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<ulong> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var v in value) writer.WriteStringValue($"0x{v:X}");
        writer.WriteEndArray();
    }
}
