using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.Core.Logging;

/// <summary>
/// Пишет снимки в JSON Lines: одна строка = один тик. Формат легко читается и человеком, и ИИ,
/// а обрыв на середине (сбой питания, BSOD) портит максимум последнюю строку.
/// Каждая строка сбрасывается на диск сразу, чтобы последние секунды перед сбоем не терялись.
/// Новый файл начинается при смене суток или превышении размера; старые удаляются по RetentionDays.
/// </summary>
public sealed class JsonlMetricWriter : IMetricSink, IDisposable
{
    public const string FilePrefix = "metrics-";
    public const string FileExtension = ".jsonl";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _directory;
    private readonly long _maxBytes;
    private readonly int _retentionDays;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger _logger;
    private readonly object _gate = new();

    private StreamWriter? _writer;
    private DateOnly _currentDay;

    public JsonlMetricWriter(MonitoringOptions options, ILogger<JsonlMetricWriter>? logger = null, Func<DateTimeOffset>? clock = null)
    {
        _directory = options.ResolvedLogDirectory;
        _maxBytes = Math.Max(1, options.MaxLogFileSizeMb) * 1024L * 1024L;
        _retentionDays = Math.Max(1, options.RetentionDays);
        _clock = clock ?? (() => DateTimeOffset.Now);
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Путь к текущему файлу (null, пока ничего не записано).</summary>
    public string? CurrentFilePath { get; private set; }

    public ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        var line = JsonSerializer.Serialize(sample, JsonOptions);
        lock (_gate)
        {
            EnsureWriter();
            _writer!.WriteLine(line);
            _writer.Flush();
        }
        return ValueTask.CompletedTask;
    }

    private void EnsureWriter()
    {
        var now = _clock();
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (_writer is not null && today == _currentDay && _writer.BaseStream.Length < _maxBytes)
            return;

        _writer?.Dispose();
        Directory.CreateDirectory(_directory);
        CurrentFilePath = Path.Combine(_directory, $"{FilePrefix}{now.LocalDateTime:yyyyMMdd-HHmmss}{FileExtension}");
        var stream = new FileStream(CurrentFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
