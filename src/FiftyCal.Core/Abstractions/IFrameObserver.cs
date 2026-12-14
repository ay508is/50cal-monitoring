namespace FiftyCal.Core.Abstractions;

/// <summary>
/// Получает каждый кадр игры (после фильтра «только игры»). Нужен тем, кому мало посекундной статистики:
/// например, отчёт по игровой сессии считает 1% low по всем кадрам сессии, а не по 10-секундным окнам.
/// Вызывается из потока чтения PresentMon сотни раз в секунду: реализация должна быть быстрой и не бросать исключений.
/// </summary>
public interface IFrameObserver
{
    void OnFrame(string processName, int processId, double frameTimeMs);
}
