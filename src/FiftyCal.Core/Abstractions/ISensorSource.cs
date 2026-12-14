using FiftyCal.Core.Models;

namespace FiftyCal.Core.Abstractions;

/// <summary>Источник показаний железа. Реализации: LibreHardwareMonitor (Windows), Fake (разработка/тесты).</summary>
public interface ISensorSource : IDisposable
{
    /// <summary>Подготовить источник (открыть драйверы и т.п.). Вызывается один раз.</summary>
    void Open();

    /// <summary>Опросить все включённые сенсоры и вернуть снимок.</summary>
    MetricSample Read();
}
