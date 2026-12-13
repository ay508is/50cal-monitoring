using System.Text;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.Core.Logging;

/// <summary>
/// Пишет снимки в компактном JSON Lines (<see cref="CompactMetricEncoder"/>): сенсоры объявляются один раз,
/// дальше пишутся только изменившиеся значения, время в UTC. Это примерно в 20–50 раз меньше, чем полный JSON
/// снимка (было ~33 КБ на тик при ~180 сенсорах). Читать обратно: <see cref="CompactMetricDecoder.ReadFile"/>.
/// Обрыв на середине (сбой питания, BSOD) портит максимум последнюю строку.
/// Каждая строка сбрасывается в ОС сразу, чтобы последние секунды перед сбоем не терялись.
/// Новый файл начинается при смене суток или превышении размера; старые удаляются по RetentionDays.
/// </summary>
public sealed class JsonlMetricWriter : IMetricSink, IDisposable
{
    public const string FilePrefix = "metrics-";
    public const string FileExtension = ".jsonl";

    private readonly string _directory;
    private readonly long _maxBytes;
    private readonly int _retentionDays;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger _logger;
    private readonly object _gate = new();

    private readonly CompactMetricEncoder _encoder = new();
    private readonly TimeSpan _logInterval;
    private readonly System.Text.RegularExpressions.Regex? _exclude;
    private readonly Dictionary<string, bool> _excludeCache = new(StringComparer.Ordinal);
    private DateTimeOffset _lastWritten = DateTimeOffset.MinValue;
    private readonly MemoryStream _buffer = new();
    private FileStream? _writer;
    private DateOnly _currentDay;

    public JsonlMetricWriter(MonitoringOptions options, ILogger<JsonlMetricWriter>? logger = null, Func<DateTimeOffset>? clock = null)
    {
        _directory = options.ResolvedLogDirectory;
        _maxBytes = Math.Max(1, options.MaxLogFileSizeMb) * 1024L * 1024L;
        _retentionDays = Math.Max(1, options.RetentionDays);
        _clock = clock ?? (() => DateTimeOffset.Now);
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _logInterval = TimeSpan.FromMilliseconds(Math.Max(0, options.LogIntervalMs));
        _exclude = BuildExclude(options.LogExcludeSensors);
    }

    private static System.Text.RegularExpressions.Regex? BuildExclude(IReadOnlyCollection<string> patterns)
    {
        if (patterns.Count == 0) return null;
        var parts = patterns.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => "^" + System.Text.RegularExpressions.Regex.Escape(p.Trim()).Replace("\\*", ".*") + "$");
        return new System.Text.RegularExpressions.Regex(string.Join("|", parts),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private bool IsExcluded(SensorReading r)
    {
        if (_exclude is null) return false;
        if (_excludeCache.TryGetValue(r.Identifier, out var cached)) return cached;
        var result = _exclude.IsMatch(r.SensorName) || _exclude.IsMatch($"{r.HardwareName}/{r.SensorName}") || _exclude.IsMatch(r.Identifier);
        _excludeCache[r.Identifier] = result;
        return result;
    }

    /// <summary>Путь к текущему файлу (null, пока ничего не записано).</summary>
    public string? CurrentFilePath { get; private set; }

    public ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            // Небольшой допуск, чтобы дрожание таймера не пропускало каждый второй интервал.
            if (sample.Timestamp - _lastWritten < _logInterval - TimeSpan.FromMilliseconds(200))
                return ValueTask.CompletedTask;
            _lastWritten = sample.Timestamp;
            if (_exclude is not null)
                sample = sample with { Readings = sample.Readings.Where(r => !IsExcluded(r)).ToList() };

            EnsureWriter();
            _buffer.SetLength(0);
            _encoder.Encode(sample, _buffer);
            _writer!.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
            _writer.Flush();
        }
        return ValueTask.CompletedTask;
    }

    private void EnsureWriter()
    {
        var now = _clock();
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (_writer is not null && today == _currentDay && _writer.Length < _maxBytes)
            return;

        _writer?.Dispose();
        Directory.CreateDirectory(_directory);
        CurrentFilePath = Path.Combine(_directory, $"{FilePrefix}{now.LocalDateTime:yyyyMMdd-HHmmss}{FileExtension}");
        _writer = new FileStream(CurrentFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _encoder.Reset();
        var header = Encoding.UTF8.GetBytes(CompactMetricEncoder.HeaderLine() + "\n");
        _writer.Write(header);
        _currentDay = today;
        _logger.LogInformation("Пишу метрики в {File}", CurrentFilePath);
        CleanupOldFiles(now);
    }

    private void CleanupOldFiles(DateTimeOffset now)
    {
        var cutoff = now.UtcDateTime.AddDays(-_retentionDays);
        foreach (var file in Directory.EnumerateFiles(_directory, $"{FilePrefix}*{FileExtension}"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                    File.Delete(file);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Не удалось удалить старый лог {File}", file);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
