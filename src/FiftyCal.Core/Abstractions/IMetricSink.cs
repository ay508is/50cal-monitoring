using FiftyCal.Core.Models;

namespace FiftyCal.Core.Abstractions;

/// <summary>Получатель снимков: запись в лог, чёрный ящик, оверлей и т.д.</summary>
public interface IMetricSink
{
    ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken);
}
