namespace FiftyCal.Core.Live;

/// <summary>
/// Сглаживает пропуски FPS в оверлее: если в снимке нет FPS (или пришёл 0 при живой игре), ещё <see cref="Hold"/>
/// показываем последние нормальные значения. Так строка FPS не мигает и не пропадает на тиках, где данные ETW
/// опоздали. Если игра правда закрыта, строка уйдёт через <see cref="Hold"/>.
/// </summary>
public sealed class FpsHold
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(3);

    private LiveSnapshot? _lastGood;
    private DateTime _lastGoodAt;

    public LiveSnapshot Apply(LiveSnapshot s, DateTime nowUtc)
    {
        if (s.Fps is > 0)
        {
            _lastGood = s;
            _lastGoodAt = nowUtc;
            return s;
        }

        if (_lastGood is { } g && nowUtc - _lastGoodAt <= Hold)
            return s with
            {
                Game = g.Game,
                Fps = g.Fps,
                FrameTimeMs = g.FrameTimeMs,
                Low1Fps = g.Low1Fps,
                Low01Fps = g.Low01Fps,
                Stutters = g.Stutters,
            };

        // 0 FPS без недавних нормальных данных — не показываем вовсе, это не настоящее значение.
        return s.Fps is not null ? s with { Fps = null, FrameTimeMs = null } : s;
    }
}
