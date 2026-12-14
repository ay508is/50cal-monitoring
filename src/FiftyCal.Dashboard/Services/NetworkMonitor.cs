using System.Net.NetworkInformation;

namespace FiftyCal.Dashboard.Services;

/// <summary>
/// Скорость сети считается прямо в окне (по счётчикам адаптеров Windows): агенту для этого не нужны права,
/// а сенсоры сети в LibreHardwareMonitor у нас выключены, чтобы не раздувать лог.
/// </summary>
public sealed class NetworkMonitor
{
    private long _rx, _tx;
    private DateTimeOffset _last;

    /// <summary>Адаптер с наибольшим трафиком за последний замер.</summary>
    public string? ActiveAdapter { get; private set; }

    /// <summary>Байт/с приёма и отдачи с прошлого вызова; null при первом вызове или если адаптеров нет.</summary>
    public (float Down, float Up)? Sample()
    {
        long rx = 0, tx = 0, best = -1;
        string? bestName = null;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = nic.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
                if (s.BytesReceived + s.BytesSent > best)
                {
                    best = s.BytesReceived + s.BytesSent;
                    bestName = nic.Name;
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        (float, float)? result = null;
        if (_last != default)
        {
            var dt = (now - _last).TotalSeconds;
            if (dt > 0.2 && rx >= _rx && tx >= _tx)
                result = ((float)((rx - _rx) / dt), (float)((tx - _tx) / dt));
        }
        _rx = rx;
        _tx = tx;
        _last = now;
        ActiveAdapter = bestName;
        return result;
    }
}
