using System.Globalization;

namespace FiftyCal.BlackBox.Analysis;

/// <summary>
/// Reports must look the same on every PC: "102.3", not "102,3" on a Russian Windows.
/// Switches the current thread to the invariant culture for the duration of a using block.
/// </summary>
internal static class InvariantCulture
{
    public static IDisposable Scope()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        return new Restore(previous);
    }

    private sealed class Restore(CultureInfo previous) : IDisposable
    {
        public void Dispose() => CultureInfo.CurrentCulture = previous;
    }
}
