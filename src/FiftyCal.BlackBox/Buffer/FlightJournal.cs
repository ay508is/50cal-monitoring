using System.Globalization;
using System.Text;
using System.Text.Json;
using FiftyCal.Core.Models;

namespace FiftyCal.BlackBox.Buffer;

/// <summary>
/// On-disk ring of recent samples, so the last minutes survive a BSOD or power cut
/// (the in-memory ring does not). Append-only JSONL segments; when a segment is full a new
/// one is started and everything older than the previous segment is deleted.
///
/// Line format (kept compact, one object per line):
///   {"k":"s","i":0,"id":"/gpu-nvidia/0/temperature/0","hw":"GpuNvidia","hn":"RTX 4070","st":"Temperature","sn":"GPU Core","u":"°C"}
///   {"k":"m","t":"2026-12-13T20:23:11.000+00:00","v":[[0,64.5],[1,97]]}
/// Sensor declarations ("s") are repeated at the start of every segment, so each segment is self-contained.
/// A torn last line (power lost mid-write) is ignored by the reader.
/// </summary>
public sealed class FlightJournal : IDisposable
{
    private const string Prefix = "seg-";
    private const string Extension = ".jsonl";

    private readonly string _directory;
    private readonly int _segmentSamples;
    private readonly TimeSpan _flushInterval;
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _sensorIndex = new(StringComparer.Ordinal);

    private FileStream? _stream;
    private long _segmentNumber;
    private int _samplesInSegment;
    private DateTime _lastHardFlushUtc = DateTime.MinValue;
    private bool _disposed;

    public FlightJournal(string directory, int segmentSamples, TimeSpan flushInterval)
    {
        if (segmentSamples <= 0) throw new ArgumentOutOfRangeException(nameof(segmentSamples));
        _directory = directory;
        _segmentSamples = segmentSamples;
        _flushInterval = flushInterval;
        Directory.CreateDirectory(directory);
    }

    /// <summary>Starts a fresh journal. Call after the previous session's journal was read.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            CloseSegment();
            foreach (var file in ListSegments(_directory)) TryDelete(file);
            _segmentNumber = 0;
        }
    }

    public void Append(MetricSample sample)
    {
        lock (_lock)
        {
            if (_disposed) return; // samples arriving during shutdown are dropped silently
            if (_stream is null || _samplesInSegment >= _segmentSamples) Rotate();

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                foreach (var r in sample.Readings)
                {
                    if (_sensorIndex.ContainsKey(r.Identifier)) continue;
                    var idx = _sensorIndex.Count;
                    _sensorIndex[r.Identifier] = idx;
                    WriteDeclaration(json, idx, r);
                    json.Flush();
                    buffer.WriteByte((byte)'\n');
                    json.Reset();
                }

                json.WriteStartObject();
                json.WriteString("k", "m");
                json.WriteString("t", sample.Timestamp.ToString("o", CultureInfo.InvariantCulture));
                json.WriteStartArray("v");
                foreach (var r in sample.Readings)
                {
                    if (r.Value is not { } v || float.IsNaN(v) || float.IsInfinity(v)) continue;
                    json.WriteStartArray();
                    json.WriteNumberValue(_sensorIndex[r.Identifier]);
                    json.WriteNumberValue(MathF.Round(v, 3));
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            buffer.WriteByte((byte)'\n');

            _stream!.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
            _samplesInSegment++;

            // Flush() hands data to the OS (survives our process crashing);
            // Flush(true) forces it to the disk (survives BSOD / power loss), so do that periodically.
            var now = DateTime.UtcNow;
            if (now - _lastHardFlushUtc >= _flushInterval)
            {
                _stream.Flush(flushToDisk: true);
                _lastHardFlushUtc = now;
            }
            else
            {
                _stream.Flush();
            }
        }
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

    private void Rotate()
    {
        CloseSegment();
        _segmentNumber++;
        var path = Path.Combine(_directory, $"{Prefix}{_segmentNumber:D8}{Extension}");
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096);
        _samplesInSegment = 0;
        _sensorIndex.Clear();

        // Keep only the previous segment and the new one.
        foreach (var file in ListSegments(_directory))
        {
            var n = SegmentNumber(file);
            if (n >= 0 && n < _segmentNumber - 1) TryDelete(file);
        }
    }

    private void CloseSegment()
    {
        if (_stream is null) return;
        try { _stream.Flush(flushToDisk: true); } catch (IOException) { }
        _stream.Dispose();
        _stream = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            CloseSegment();
            _disposed = true;
        }
    }

    /// <summary>Reads every sample left in a journal directory, oldest first. Tolerates a torn last line.</summary>
    public static List<MetricSample> ReadAll(string directory)
    {
        var result = new List<MetricSample>();
        if (!Directory.Exists(directory)) return result;

        foreach (var file in ListSegments(directory).OrderBy(SegmentNumber))
        {
            var sensors = new Dictionary<int, SensorReading>();
            string[] lines;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                lines = reader.ReadToEnd().Split('\n');
            }
            catch (IOException) { continue; }

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line) || line[0] == '\0') continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var kind = root.GetProperty("k").GetString();
                    if (kind == "s")
                    {
                        sensors[root.GetProperty("i").GetInt32()] = new SensorReading(
                            root.GetProperty("hw").GetString() ?? "",
                            root.GetProperty("hn").GetString() ?? "",
                            root.GetProperty("st").GetString() ?? "",
                            root.GetProperty("sn").GetString() ?? "",
                            root.GetProperty("id").GetString() ?? "",
                            null,
                            root.GetProperty("u").GetString() ?? "");
                    }
                    else if (kind == "m")
                    {
                        var t = DateTimeOffset.Parse(root.GetProperty("t").GetString()!, CultureInfo.InvariantCulture);
                        var readings = new List<SensorReading>();
                        foreach (var pair in root.GetProperty("v").EnumerateArray())
                        {
                            var idx = pair[0].GetInt32();
                            if (sensors.TryGetValue(idx, out var s))
                                readings.Add(s with { Value = pair[1].GetSingle() });
                        }
                        result.Add(new MetricSample(t, readings));
                    }
                }
                catch (JsonException) { /* torn or garbage line after power loss: skip */ }
                catch (KeyNotFoundException) { }
                catch (FormatException) { }
                catch (InvalidOperationException) { }
            }
        }
        return result;
    }

    private static IEnumerable<string> ListSegments(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, Prefix + "*" + Extension)
            : Enumerable.Empty<string>();

    private static long SegmentNumber(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return long.TryParse(name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
