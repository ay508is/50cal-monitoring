using System.Globalization;
using System.Text;
using System.Text.Json;
using FiftyCal.Core.Models;

namespace FiftyCal.Core.Logging;

/// <summary>
/// Compact JSON Lines format for metric samples, shared by the metrics log and the black box journal.
///
///   {"k":"h","format":"fiftycal-metrics","v":2,"time":"utc"}                                 file header (optional)
///   {"k":"s","i":0,"id":"/gpu-nvidia/0/temperature/0","hw":"GpuNvidia","hn":"RTX 5070","st":"Temperature","sn":"GPU Core","u":"°C"}
///   {"k":"m","t":"2026-12-13T20:23:11.000Z","f":1,"v":[[0,61.5],[1,97]]}                       keyframe: all values
///   {"k":"m","t":"2026-12-13T20:23:12.000Z","v":[[0,62],[5,null]]}                             delta: only changed values
///
/// Sensors are declared once ("s") and referenced by index. Times are always UTC.
/// Values are rounded (3 decimals for volts/amps, 1 for the rest), so tiny noise does not count as a change.
/// A keyframe is written at the start and every <see cref="KeyframeInterval"/> samples, so a damaged line
/// spoils at most the samples until the next keyframe.
/// </summary>
public sealed class CompactMetricEncoder
{
    public const string FormatName = "fiftycal-metrics";
    public const int FormatVersion = 2;

    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<float?> _last = new();
    private readonly bool _changesOnly;
    private int _sinceKeyframe = int.MaxValue;

    public CompactMetricEncoder(bool changesOnly = true, int keyframeInterval = 60)
    {
        _changesOnly = changesOnly;
        KeyframeInterval = Math.Max(1, keyframeInterval);
    }

    public int KeyframeInterval { get; }

    /// <summary>Forget all state: the next sample redeclares sensors and is a keyframe (call at the start of every file).</summary>
    public void Reset()
    {
        _index.Clear();
        _last.Clear();
        _sinceKeyframe = int.MaxValue;
    }

    public static string HeaderLine() =>
        $"{{\"k\":\"h\",\"format\":\"{FormatName}\",\"v\":{FormatVersion},\"time\":\"utc\"}}";

    /// <summary>Encodes one sample as one or more lines (each ending with '\n').</summary>
    public void Encode(MetricSample sample, Stream output)
    {
        var readings = SensorIds.MakeUnique(sample.Readings);
        var keyframe = !_changesOnly || _sinceKeyframe >= KeyframeInterval;

        using var json = new Utf8JsonWriter(output);
        foreach (var r in readings)
        {
            if (_index.ContainsKey(r.Identifier)) continue;
            var idx = _index.Count;
            _index[r.Identifier] = idx;
            _last.Add(null);
            WriteDeclaration(json, idx, r);
            json.Flush();
            output.WriteByte((byte)'\n');
            json.Reset();
        }

        var current = new float?[_last.Count];
        foreach (var r in readings)
            current[_index[r.Identifier]] = Round(r);

        json.WriteStartObject();
        json.WriteString("k", "m");
        json.WriteString("t", FormatTime(sample.Timestamp));
        if (keyframe) json.WriteNumber("f", 1);
        json.WriteStartArray("v");
        for (var i = 0; i < current.Length; i++)
        {
            var value = current[i];
            if (keyframe ? value is null : value == _last[i]) continue;
            json.WriteStartArray();
            json.WriteNumberValue(i);
            if (value is { } v) json.WriteNumberValue(v); else json.WriteNullValue();
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteEndObject();
        json.Flush();
        output.WriteByte((byte)'\n');

        for (var i = 0; i < current.Length; i++) _last[i] = current[i];
        _sinceKeyframe = keyframe ? 1 : _sinceKeyframe + 1;
    }

    public static string FormatTime(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static float? Round(SensorReading r)
    {
        if (r.Value is not { } v || float.IsNaN(v) || float.IsInfinity(v)) return null;
        var digits = r.SensorType is "Voltage" or "Current" ? 3 : 1;
        return MathF.Round(v, digits);
    }

    private static void WriteDeclaration(Utf8JsonWriter json, int idx, SensorReading r)
    {
        json.WriteStartObject();
        json.WriteString("k", "s");
        json.WriteNumber("i", idx);
        json.WriteString("id", r.Identifier);
        json.WriteString("hw", r.HardwareType);
        json.WriteString("hn", r.HardwareName);
        json.WriteString("st", r.SensorType);
        json.WriteString("sn", r.SensorName);
        json.WriteString("u", r.Unit);
        json.WriteEndObject();
    }
}

/// <summary>Reads the compact format back into full samples. Feed lines of one file in order; damaged lines are skipped.</summary>
public sealed class CompactMetricDecoder
{
    private readonly Dictionary<int, SensorReading> _sensors = new();
    private readonly SortedDictionary<int, float> _values = new();
    private bool _haveKeyframe;

    /// <summary>Returns a sample for "m" lines; null for headers, declarations, damaged lines and deltas before the first keyframe.</summary>
    public MetricSample? Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            switch (root.GetProperty("k").GetString())
            {
                case "s":
                    _sensors[root.GetProperty("i").GetInt32()] = new SensorReading(
                        Str(root, "hw"), Str(root, "hn"), Str(root, "st"), Str(root, "sn"), Str(root, "id"), null, Str(root, "u"));
                    return null;

                case "m":
                    var keyframe = root.TryGetProperty("f", out var f) && f.ValueKind == JsonValueKind.Number && f.GetInt32() == 1;
                    if (keyframe) { _values.Clear(); _haveKeyframe = true; }
                    var time = DateTimeOffset.Parse(root.GetProperty("t").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                    foreach (var pair in root.GetProperty("v").EnumerateArray())
                    {
                        var idx = pair[0].GetInt32();
                        if (pair[1].ValueKind == JsonValueKind.Null) _values.Remove(idx);
                        else _values[idx] = pair[1].GetSingle();
                    }
                    if (!_haveKeyframe) return null;
                    var readings = new List<SensorReading>(_values.Count);
                    foreach (var (idx, value) in _values)
                        if (_sensors.TryGetValue(idx, out var s)) readings.Add(s with { Value = value });
                    return new MetricSample(time, readings);

                default:
                    return null;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null; // torn line after power loss, or garbage
        }
    }

    /// <summary>Reads a whole file (opened with sharing, so it works while the file is being written).</summary>
    public static List<MetricSample> ReadFile(string path)
    {
        var decoder = new CompactMetricDecoder();
        var result = new List<MetricSample>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (decoder.Feed(line) is { } sample) result.Add(sample);
        return result;
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var p) ? p.GetString() ?? "" : "";
}
