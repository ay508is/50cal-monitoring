namespace FiftyCal.BlackBox.Events;

public enum DumpKind { KernelMinidump, KernelFullDump, LiveKernelReport, AppCrashDump }

/// <param name="Analysis">What was read from a kernel dump (stop code, faulting driver); null for app dumps or unreadable files.</param>
public sealed record CrashDump(string Path, DumpKind Kind, DateTimeOffset Created, long SizeBytes, KernelDumpInfo? Analysis = null)
{
    public bool IsKernelDump => Kind is DumpKind.KernelMinidump or DumpKind.KernelFullDump or DumpKind.LiveKernelReport;
}

public interface IDumpLocator
{
    IReadOnlyList<CrashDump> Find(DateTimeOffset from, DateTimeOffset to);
}

/// <summary>
/// Looks for crash dumps in the standard Windows locations.
/// Reading C:\Windows\Minidump usually requires administrator rights (the service runs elevated).
/// </summary>
public sealed class DumpLocator : IDumpLocator
{
    private readonly IReadOnlyList<(string Dir, string Pattern, DumpKind Kind, bool Recursive)> _locations;

    public DumpLocator(IReadOnlyList<(string Dir, string Pattern, DumpKind Kind, bool Recursive)>? locations = null)
    {
        _locations = locations ?? DefaultLocations();
    }

    public static IReadOnlyList<(string, string, DumpKind, bool)> DefaultLocations()
    {
        var windir = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new (string, string, DumpKind, bool)[]
        {
            (Path.Combine(windir, "Minidump"), "*.dmp", DumpKind.KernelMinidump, false),
            (windir, "MEMORY.DMP", DumpKind.KernelFullDump, false),
            // GPU TDRs and other live kernel events (e.g. WATCHDOG-*.dmp)
            (Path.Combine(windir, "LiveKernelReports"), "*.dmp", DumpKind.LiveKernelReport, true),
            // User-mode crash dumps, only if WER LocalDumps is enabled. GUESS: of the running user; the service account's own folder differs.
            (Path.Combine(local, "CrashDumps"), "*.dmp", DumpKind.AppCrashDump, false),
        };
    }

    public IReadOnlyList<CrashDump> Find(DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<CrashDump>();
        foreach (var (dir, pattern, kind, recursive) in _locations)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                foreach (var file in Directory.EnumerateFiles(dir, pattern, option))
                {
                    var info = new FileInfo(file);
                    // Dumps are written at reboot, so use the last write time.
                    var time = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                    if (time >= from && time <= to)
                        result.Add(new CrashDump(file, kind, time, info.Length));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        result.Sort((a, b) => a.Created.CompareTo(b.Created));
        return result;
    }
}
