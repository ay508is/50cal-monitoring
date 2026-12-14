using FiftyCal.Core.Models;

namespace FiftyCal.Core.Abstractions;

/// <summary>
/// Adds readings to every sample besides the hardware sensors, e.g. FPS of the running game.
/// Called by the agent on each tick right after <see cref="ISensorSource.Read"/>; must be fast and must not throw.
/// The readings then reach every <see cref="IMetricSink"/> (metrics log, black box, overlay) like any other sensor.
/// </summary>
public interface IReadingContributor
{
    void Contribute(DateTimeOffset now, List<SensorReading> readings);
}
