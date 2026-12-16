using System.Runtime.InteropServices;

namespace FiftyCal.Sensors;

/// <summary>
/// Запасной источник частоты CPU: счётчики Windows "\Processor Information(_Total)\% Processor Performance" ×
/// "Processor Frequency" (базовая частота), то же, что показывает диспетчер задач («Скорость»).
/// Работает на любом процессоре (Intel с P/E-ядрами, AMD, ARM) и без драйвера PawnIO, когда LHM частоты не видит.
/// Ошибки не бросает: если счётчиков нет, <see cref="Read"/> возвращает null.
/// </summary>
internal sealed class WindowsCpuClock : IDisposable
{
    private const string PerfCounter = @"\Processor Information(_Total)\% Processor Performance";
    private const string FreqCounter = @"\Processor Information(_Total)\Processor Frequency";
    private const uint PdhFmtDouble = 0x00000200;

    private IntPtr _query;
    private IntPtr _perf;
    private IntPtr _freq;
    private bool _primed;
    private bool _failed;

    /// <summary>Эффективная частота, МГц, или null (не Windows, нет счётчиков, первый замер).</summary>
    public float? Read()
    {
        if (_failed || !OperatingSystem.IsWindows()) return null;
        try
        {
            if (_query == IntPtr.Zero && !Open()) return null;
            if (PdhCollectQueryData(_query) != 0) return null;
            // "% Processor Performance" — счётчик-отношение: первое значение появляется только после второго сбора.
            if (!_primed) { _primed = true; return null; }
            if (!TryGet(_perf, out var perf) || !TryGet(_freq, out var baseMhz) || baseMhz <= 0 || perf <= 0) return null;
            var mhz = baseMhz * perf / 100.0;
            return mhz is > 100 and < 10000 ? (float)Math.Round(mhz) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _failed = true;
            return null;
        }
    }

    private bool Open()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0
            || PdhAddEnglishCounterW(_query, PerfCounter, IntPtr.Zero, out _perf) != 0
            || PdhAddEnglishCounterW(_query, FreqCounter, IntPtr.Zero, out _freq) != 0)
        {
            Close();
            _failed = true; // на этой системе счётчиков нет, больше не пробуем
            return false;
        }
        return true;
    }

    private static bool TryGet(IntPtr counter, out double value)
    {
        value = 0;
        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, IntPtr.Zero, out var v) != 0 || v.CStatus != 0) return false;
        value = v.DoubleValue;
        return double.IsFinite(value);
    }

    private void Close()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    public void Dispose()
    {
        try { Close(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
