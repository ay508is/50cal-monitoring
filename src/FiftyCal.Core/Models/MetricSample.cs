namespace FiftyCal.Core.Models;

/// <summary>Снимок всех сенсоров за один тик опроса.</summary>
public sealed record MetricSample(DateTimeOffset Timestamp, IReadOnlyList<SensorReading> Readings);
