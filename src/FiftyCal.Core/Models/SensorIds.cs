namespace FiftyCal.Core.Models;

public static class SensorIds
{
    /// <summary>
    /// Makes sensor identifiers unique within one sample. LibreHardwareMonitor sometimes gives two sensors the same id
    /// (e.g. "GPU Bus" and "GPU Memory" both /gpu-nvidia/0/load/3 on RTX 5070); the second gets "#2", the third "#3".
    /// Order of readings is stable between ticks, so the suffixed ids are stable too.
    /// Returns the same list instance when there are no duplicates.
    /// </summary>
    public static IReadOnlyList<SensorReading> MakeUnique(IReadOnlyList<SensorReading> readings)
    {
        HashSet<string>? seen = null;
        List<SensorReading>? result = null;
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            seen ??= new HashSet<string>(StringComparer.Ordinal);
            if (seen.Add(r.Identifier))
            {
                result?.Add(r);
                continue;
            }

            result ??= new List<SensorReading>(readings.Take(i));
            var n = 2;
            string id;
            do id = $"{r.Identifier}#{n++}"; while (!seen.Add(id));
            result.Add(r with { Identifier = id });
        }
        return result ?? readings;
    }
}
