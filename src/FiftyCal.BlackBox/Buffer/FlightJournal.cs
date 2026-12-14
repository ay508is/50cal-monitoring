using System.Globalization;
using FiftyCal.Core.Logging;
using FiftyCal.Core.Models;

namespace FiftyCal.BlackBox.Buffer;

/// <summary>
/// On-disk ring of recent samples, so the last minutes survive a BSOD or power cut
/// (the in-memory ring does not). Append-only JSONL segments; when a segment is full a new
/// one is started and everything older than the previous segment is deleted.
///
/// Line format: the shared compact format (<see cref="CompactMetricEncoder"/>), times in UTC.
/// Each segment starts with sensor declarations and a keyframe, so it is self-contained.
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
    private readonly CompactMetricEncoder _encoder;
    private readonly MemoryStream _buffer = new();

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
        // Keyframe every ~quarter segment: a damaged line costs little, deltas keep disk writes small.
        _encoder = new CompactMetricEncoder(keyframeInterval: Math.Max(1, segmentSamples / 4));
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

            _buffer.SetLength(0);
            _encoder.Encode(sample, _buffer);
            _stream!.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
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

    private void Rotate()
    {
        CloseSegment();
        _segmentNumber++;
        var path = Path.Combine(_directory, $"{Prefix}{_segmentNumber:D8}{Extension}");
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096);
        _samplesInSegment = 0;
        _encoder.Reset();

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
            try { result.AddRange(CompactMetricDecoder.ReadFile(file)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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
