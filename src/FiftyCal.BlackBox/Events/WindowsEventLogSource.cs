using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;

namespace FiftyCal.BlackBox.Events;

/// <summary>Reads events from the Windows Event Log using the catalog's queries.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogSource : IEventSource
{
    private readonly IReadOnlyList<EventCatalog.Query> _queries;

    public WindowsEventLogSource(IReadOnlyList<EventCatalog.Query>? queries = null) =>
        _queries = queries ?? EventCatalog.Queries;

    /// <summary>Errors from individual queries (e.g. a provider that does not exist on this machine). For diagnostics only.</summary>
    public List<string> Warnings { get; } = new();

    public IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<SystemEvent>();
        foreach (var q in _queries)
        {
            var xpath = BuildXPath(q, from, to);
            try
            {
                using var reader = new EventLogReader(new EventLogQuery(q.Log, PathType.LogName, xpath));
                for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
                {
                    using (record)
                    {
                        var ev = Convert(record, q.Log);
                        if (ev is not null) result.Add(ev);
                    }
                }
            }
            catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
            {
                Warnings.Add($"{q.Log}/{q.Provider}: {e.Message}");
            }
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    internal static string BuildXPath(EventCatalog.Query q, DateTimeOffset from, DateTimeOffset to)
    {
        var f = from.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var t = to.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var ids = q.EventIds.Length == 0
            ? ""
            : " and (" + string.Join(" or ", q.EventIds.Select(i => $"EventID={i}")) + ")";
        return $"*[System[Provider[@Name='{q.Provider}']{ids} and TimeCreated[@SystemTime>='{f}' and @SystemTime<='{t}']]]";
    }

    internal static SystemEvent? Convert(EventRecord record, string log)
    {
        if (record.TimeCreated is not { } created) return null;
        string? message = null;
        try { message = record.FormatDescription(); } catch (EventLogException) { }

        var data = EventXmlParser.ParseData(record.ToXml(), record.ProviderName, record.Id);
        return new SystemEvent(
            new DateTimeOffset(created),
            log,
            record.ProviderName ?? "",
            record.Id,
            LevelName(record.Level),
            message?.Trim(),
            data);
    }

    internal static string LevelName(byte? level) => level switch
    {
        1 => "Critical",
        2 => "Error",
        3 => "Warning",
        4 or 0 => "Information",
        5 => "Verbose",
        _ => "Unknown",
    };
}
