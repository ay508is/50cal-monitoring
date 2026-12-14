using System.Text;
using FiftyCal.BlackBox.Analysis;
using FiftyCal.BlackBox.Events;

namespace FiftyCal.BlackBox.Reporting;

/// <summary>
/// `FiftyCal.Agent.exe --analyze-dumps [file or folder]`: reads BSOD dumps that already exist on the PC
/// (by default C:\Windows\Minidump, MEMORY.DMP and LiveKernelReports, all dates) and prints a markdown summary.
/// Lets the user check old crashes without waiting for a new one. Reading C:\Windows\Minidump needs administrator rights.
/// </summary>
public static class DumpCommand
{
    public const string Switch = "--analyze-dumps";

    public static string Run(string? path, int max = 20)
    {
        using var _ = InvariantCulture.Scope();
        var dumps = Locate(path).OrderByDescending(d => d.Created).Take(max).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# 50cal: crash dumps on this PC");
        sb.AppendLine();
        sb.AppendLine("> Read by the 50cal-monitoring black box without a debugger. Give this text to an AI assistant and ask what to fix first.");
        sb.AppendLine();
        if (dumps.Count == 0)
        {
            sb.AppendLine(path is null
                ? "No kernel crash dumps found. Either there were no BSODs, dumps are disabled (System Properties → Startup and Recovery → Write debugging information), or this window was not run as administrator."
                : $"No .dmp files found at {path}.");
            return sb.ToString();
        }

        foreach (var d in dumps)
        {
            var analyzed = d with { Analysis = KernelDumpReader.TryRead(d.Path) };
            ReportWriter.AppendDump(sb, analyzed);
            if (analyzed.Analysis is { } a)
            {
                var culprit = a.FaultingModule is { IsWindowsComponent: false } f ? f : a.StackDrivers.FirstOrDefault();
                var advice = culprit is not null ? DriverCatalog.Advice(culprit.Module) : new[] { BugCheckCatalog.Describe(a.BugCheckCode).Hint };
                foreach (var line in advice) sb.AppendLine($"  - Check: {line}");
            }
            sb.AppendLine();
        }
        var codes = dumps.Select(d => KernelDumpReader.TryRead(d.Path)).Where(a => a is not null).GroupBy(a => a!.BugCheckCodeText).ToList();
        if (codes.Count > 1)
            sb.AppendLine("Note: different stop codes across crashes usually point to hardware instability (RAM, CPU undervolt/overclock, power) rather than one driver.");
        return sb.ToString();
    }

    private static IEnumerable<CrashDump> Locate(string? path)
    {
        if (path is null)
            return new DumpLocator().Find(DateTimeOffset.MinValue, DateTimeOffset.MaxValue).Where(d => d.IsKernelDump);
        if (File.Exists(path))
        {
            var fi = new FileInfo(path);
            return new[] { new CrashDump(fi.FullName, DumpKind.KernelMinidump, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero), fi.Length) };
        }
        if (Directory.Exists(path))
            return new DumpLocator(new[] { (path, "*.dmp", DumpKind.KernelMinidump, true) }).Find(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        return Array.Empty<CrashDump>();
    }
}
