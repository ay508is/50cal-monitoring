using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;

namespace FiftyCal.Stress;

/// <summary>События Windows за время теста: аппаратные ошибки WHEA и сбросы видеодрайвера.</summary>
public interface IStressEventSource
{
    IReadOnlyList<StressEvent> Read(DateTimeOffset from, DateTimeOffset to, out string? unavailable);
}

/// <summary>
/// Читает журнал «Система». Журнал System открыт на чтение обычному пользователю, админ не нужен.
/// WHEA-Logger 17/18/19/47 = исправленные/неисправимые аппаратные ошибки (CPU, память, PCIe);
/// Display 4101 и nvlddmkm/amdkmdag = видеодрайвер перестал отвечать и был восстановлен (TDR).
/// </summary>
public sealed class WindowsStressEventSource : IStressEventSource
{
    private static readonly string[] Providers =
        ["Microsoft-Windows-WHEA-Logger", "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "Microsoft-Windows-Kernel-Processor-Power"];

    public IReadOnlyList<StressEvent> Read(DateTimeOffset from, DateTimeOffset to, out string? unavailable)
    {
        unavailable = null;
        if (!OperatingSystem.IsWindows())
        {
            unavailable = "not Windows";
            return [];
        }
        try
        {
            return ReadWindows(from, to);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            unavailable = ex.Message;
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<StressEvent> ReadWindows(DateTimeOffset from, DateTimeOffset to)
    {
        var providers = string.Join(" or ", Providers.Select(p => $"@Name='{p}'"));
        var f = from.UtcDateTime.AddSeconds(-5).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var t = to.UtcDateTime.AddSeconds(30).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var xpath = $"*[System[Provider[{providers}] and TimeCreated[@SystemTime>='{f}' and @SystemTime<='{t}']]]";
        var list = new List<StressEvent>();
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
        for (var e = reader.ReadEvent(); e is not null && list.Count < 200; e = reader.ReadEvent())
            using (e)
            {
                // Kernel-Processor-Power пишет много штатных событий; нужно только 37 (частота CPU ограничена прошивкой).
                if (e.ProviderName == "Microsoft-Windows-Kernel-Processor-Power" && e.Id != 37) continue;
                string message, level;
                try { message = e.FormatDescription() ?? ""; }
                catch (EventLogException) { message = ""; }
                try { level = e.LevelDisplayName ?? ""; }
                catch (EventLogException) { level = e.Level?.ToString(CultureInfo.InvariantCulture) ?? ""; }
                message = message.ReplaceLineEndings(" ").Trim();
                if (message.Length > 400) message = message[..400] + "…";
                list.Add(new StressEvent(e.TimeCreated is { } tc ? new DateTimeOffset(tc.ToUniversalTime(), TimeSpan.Zero) : from,
                    "System", e.ProviderName ?? "", e.Id, level, message));
            }
        return list;
    }
}
