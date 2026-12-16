using System.Globalization;

namespace FiftyCal.BlackBox.Events;

/// <summary>
/// Language-neutral description of an event, built from its EventData fields.
/// The rendered Windows message (<see cref="SystemEvent.Message"/>) is in the user's UI language
/// (Russian, Ukrainian...), so it is only shown as extra context.
/// </summary>
public static class EventText
{
    public static string Describe(SystemEvent e)
    {
        var text = e.Kind switch
        {
            EventKind.AppCrash => Join(
                Field("app", e.Get("AppName"), e.Get("AppVersion")),
                Field("module", e.Get("ModuleName"), e.Get("ModuleVersion")),
                Field("exception", ExceptionCodes.Format(e.Get("ExceptionCode"))),
                Field("offset", e.Get("FaultingOffset")),
                Field("path", e.Get("AppPath"))),
            EventKind.AppHang => Join(Field("app", e.Get("param1"), e.Get("param2")), Field("hang type", e.Get("param4"))),
            EventKind.ManagedCrash => DescribeManaged(e),
            EventKind.KernelPowerUnexpected => Join(
                "rebooted without clean shutdown",
                Field("BugcheckCode", e.Get("BugcheckCode")),
                Field("PowerButtonTimestamp", e.Get("PowerButtonTimestamp")),
                Field("SleepInProgress", e.Get("SleepInProgress"))),
            EventKind.BugCheck => Join("bugcheck", e.Get("param1"), Field("dump", e.Get("param2"))),
            EventKind.UnexpectedShutdown => "previous system shutdown was unexpected",
            EventKind.PowerSourceChange => e.Get("AcOnline") is { } ac
                ? (ac.Equals("true", StringComparison.OrdinalIgnoreCase) ? "power source changed: charger connected (AC)" : "power source changed: on battery")
                : "power source changed",
            EventKind.PlannedShutdown => Join("planned shutdown/restart", Field("process", e.Get("param1")), Field("reason", e.Get("param3")), Field("type", e.Get("param5"))),
            EventKind.GpuTdr => Join("display driver stopped responding and recovered", Field("driver", e.Get("param1"))),
            EventKind.WerReport => Join(Field("event", e.Get("EventName")), Field("P1", e.Get("P1")), Field("P2", e.Get("P2")), Field("P3", e.Get("P3"))),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(text))
            text = string.Join(", ", e.Data.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Take(6)
                .Select(kv => $"{kv.Key}={Flatten(kv.Value, 60)}"));
        return string.IsNullOrWhiteSpace(text) ? Flatten(e.Message, 160) ?? "" : text;
    }

    /// <summary>
    /// Fields of a .NET Runtime 1025/1026 event. Its single data string is written by the runtime in English:
    /// "Application: x.exe / CoreCLR Version / Description: ... / Message: ... / Exception Info: ... / Stack: ...".
    /// </summary>
    public static Dictionary<string, string> ParseManaged(SystemEvent e)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var raw = e.Data.Values.FirstOrDefault(v => v.Contains("Application:", StringComparison.Ordinal)) ?? e.Message ?? "";
        string? current = null;
        var stack = new List<string>();
        foreach (var line in raw.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            var colon = trimmed.IndexOf(':');
            var key = colon > 0 ? trimmed[..colon] : null;
            if (key is "Application" or "CoreCLR Version" or ".NET Version" or "Framework Version" or "Description" or "Message" or "Exception Info")
            {
                current = key;
                result[key] = trimmed[(colon + 1)..].Trim();
            }
            else if (trimmed.StartsWith("Stack", StringComparison.Ordinal) && colon == trimmed.Length - 1)
            {
                current = "Stack";
            }
            else if (trimmed.StartsWith("at ", StringComparison.Ordinal) || current == "Stack")
            {
                if (stack.Count < 8) stack.Add(trimmed);
                current = "Stack";
            }
            else if (current is "Message" or "Exception Info")
            {
                result[current] += " " + trimmed;
            }
        }
        if (stack.Count > 0) result["Stack"] = string.Join(" | ", stack);
        return result;
    }

    public static bool IsFailFast(SystemEvent e) =>
        e.Kind == EventKind.ManagedCrash
            ? (e.EventId == 1025 || (ParseManaged(e).GetValueOrDefault("Description") ?? "").Contains("FailFast", StringComparison.OrdinalIgnoreCase))
            : ExceptionCodes.Parse(e.Get("ExceptionCode")) == ExceptionCodes.FailFast;

    private static string DescribeManaged(SystemEvent e)
    {
        var m = ParseManaged(e);
        return Join(
            Field("app", m.GetValueOrDefault("Application")),
            Flatten(m.GetValueOrDefault("Description"), 120),
            Field("message", Flatten(m.GetValueOrDefault("Message"), 160)),
            Field("exception", Flatten(m.GetValueOrDefault("Exception Info"), 200)),
            Field("stack", Flatten(m.GetValueOrDefault("Stack"), 300)));
    }

    private static string? Field(string name, string? value, string? extra = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return string.IsNullOrWhiteSpace(extra) ? $"{name} {value}" : $"{name} {value} {extra}";
    }

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    internal static string? Flatten(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= max ? s : s[..max] + "…";
    }
}

/// <summary>Windows / .NET exception codes seen in "Application Error" 1000. Event data writes them as bare hex ("c0000005").</summary>
public static class ExceptionCodes
{
    public const uint FailFast = 0x80131623;

    private static readonly Dictionary<uint, string> Known = new()
    {
        [0xC0000005] = "access violation (read/write of invalid memory)",
        [0xC0000409] = "fail-fast / stack buffer overrun check (the program aborted itself)",
        [0xC0000374] = "heap corruption",
        [0xC000001D] = "illegal instruction (CPU instruction not supported, or CPU instability)",
        [0xC00000FD] = "stack overflow",
        [0xC0000096] = "privileged instruction",
        [0xE06D7363] = "unhandled C++ exception",
        [0xE0434352] = "unhandled .NET exception (CLR)",
        [FailFast] = "COR_E_FAILFAST: .NET app terminated itself via Environment.FailFast",
        [0x80000003] = "breakpoint (debug break / assertion)",
        [0xC0000006] = "in-page error (could not read code/data from disk)",
        [0xC0000135] = "DLL not found",
        [0xC0000142] = "DLL initialization failed",
        [0xC0000417] = "invalid parameter passed to a C runtime function",
        [0x40000015] = "abort() called (fatal app exit)",
    };

    /// <summary>Parses "c0000005", "0xC0000005" or "0x80131623" as hex.</summary>
    public static uint? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var span = s.Trim().AsSpan();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) span = span[2..];
        return uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static string? Describe(uint code) => Known.TryGetValue(code, out var d) ? d : null;

    /// <summary>"c0000005" -> "0xC0000005 (access violation ...)".</summary>
    public static string? Format(string? raw)
    {
        if (Parse(raw) is not { } code) return string.IsNullOrWhiteSpace(raw) ? null : raw;
        var d = Describe(code);
        return d is null ? $"0x{code:X8}" : $"0x{code:X8} ({d})";
    }
}
