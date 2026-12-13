using FiftyCal.Core.Models;

namespace FiftyCal.Core.Abstractions;

/// <summary>Источник статистики кадров (FPS) для текущей игры. Реализация: FiftyCal.Fps (PresentMon, ETW).</summary>
public interface IFrameStatsSource
{
    /// <summary>Последняя статистика для текущей игры; null, если игры нет или данные старше ~2 с.</summary>
    FrameStats? Current { get; }
}
