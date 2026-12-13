using System.Collections.Concurrent;

namespace FiftyCal.Core.Diagnostics;

/// <summary>
/// Gaps reported at run time by optional components (e.g. "FPS: PresentMon not found"), so that crash reports can say
/// "unknown" instead of silently treating missing data as fine. Included in <see cref="SystemCapabilities.Gaps"/>.
/// </summary>
public static class DataGaps
{
    private static readonly ConcurrentDictionary<string, string> Current = new(StringComparer.Ordinal);

    /// <summary>Sets or replaces the gap for <paramref name="key"/> (one per component).</summary>
    public static void Set(string key, string message) => Current[key] = message;

    public static void Clear(string key) => Current.TryRemove(key, out _);

    public static IReadOnlyList<string> Snapshot() => Current.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
}
