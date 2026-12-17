using FiftyCal.Core.Localization;
using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>
/// Окно оверлея: layered + click-through + topmost + no-activate. Содержимое рисуется в картинку и отдаётся
/// Windows через UpdateLayeredWindow, так что без новых данных окно ничего не делает (нет цикла отрисовки).
/// </summary>
internal sealed class OverlayForm : Form
{
    private const int HotkeyId = 0x50CA;
    private const int BenchHotkeyId = 0x50CB;
    /// <summary>Если снимков нет дольше, показываем «нет данных» (служба зависла или остановлена).</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    private OverlayConfig _cfg;
    private readonly OverlayRenderer _renderer = new();
    private readonly FpsHold _fpsHold = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };

    private LiveSnapshot? _snapshot;
    private OverlayRow? _alertRow;
    private DateTime _alertUntilUtc;
    private DateTime _lastSnapshotUtc;
    private bool _connected;
    private bool _wanted;
    private bool _hotkeyRegistered;
    private bool _benchHotkeyRegistered;
    private bool _alertForced;
    private Size _bitmapSize;
    private Point _shownAt;

    public event Action<string>? Notice;
    /// <summary>Горячая клавиша замера (Ctrl+Shift+B): UI-поток.</summary>
    public event Action? BenchmarkHotkey;

    public OverlayForm(OverlayConfig cfg)
    {
        _cfg = cfg;
        _wanted = cfg.StartVisible;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "50cal overlay";
        _tick.Tick += (_, _) => OnTick();
    }

    public OverlayConfig Config => _cfg;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                          | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public bool OverlayVisible => _wanted;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotkey();
        _tick.Start();
    }

    private void RegisterHotkey()
    {
        if (_hotkeyRegistered)
        {
            Native.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyRegistered = false;
        }
        if (!Hotkey.TryParse(_cfg.Hotkey, out var mods, out var key))
        {
            Notice?.Invoke(L.F("Не понял горячую клавишу \"{0}\". Поменяйте её в Bullet Monitor → Настройки → Оверлей.", _cfg.Hotkey));
            return;
        }
        _hotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, mods | Native.MOD_NOREPEAT, (uint)key);
        if (!_hotkeyRegistered)
            Notice?.Invoke(L.F("Горячая клавиша {0} занята другой программой. Поменяйте её в Bullet Monitor → Настройки → Оверлей.", _cfg.Hotkey));

        if (_benchHotkeyRegistered)
        {
            Native.UnregisterHotKey(Handle, BenchHotkeyId);
            _benchHotkeyRegistered = false;
        }
        if (string.IsNullOrWhiteSpace(_cfg.BenchmarkHotkey)) return;
        if (Hotkey.TryParse(_cfg.BenchmarkHotkey, out var bm, out var bk))
            _benchHotkeyRegistered = Native.RegisterHotKey(Handle, BenchHotkeyId, bm | Native.MOD_NOREPEAT, (uint)bk);
        if (!_benchHotkeyRegistered)
            Notice?.Invoke(L.F("Горячая клавиша замера {0} занята другой программой или не распознана.", _cfg.BenchmarkHotkey));
    }

    /// <summary>Применить новые настройки (из файла или из меню трея) сразу, без перезапуска.</summary>
    public void ApplyConfig(OverlayConfig cfg)
    {
        var hotkeyChanged = !string.Equals(cfg.Hotkey, _cfg.Hotkey, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(cfg.BenchmarkHotkey, _cfg.BenchmarkHotkey, StringComparison.OrdinalIgnoreCase);
        _cfg = cfg;
        if (hotkeyChanged && IsHandleCreated) RegisterHotkey();
        Redraw();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId)
        {
            Toggle();
            return;
        }
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == BenchHotkeyId)
        {
            BenchmarkHotkey?.Invoke();
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Показать строку предупреждения поверх игры на <paramref name="duration"/>. Только из UI-потока.</summary>
    /// <param name="force">Показать строку, даже если оверлей скрыт (замер запущен клавишей — человек ждёт ответа).</param>
    public void ShowAlert(OverlayRow row, TimeSpan duration, bool force = false)
    {
        _alertRow = row;
        _alertForced = force;
        _alertUntilUtc = DateTime.UtcNow + duration;
        Redraw();
    }

    private bool AlertShown => _alertRow is not null && DateTime.UtcNow < _alertUntilUtc;

    public void Toggle()
    {
        _wanted = !_wanted;
        Redraw();
    }

    /// <summary>Вызывается из фонового потока клиента.</summary>
    public void PostSnapshot(LiveSnapshot s)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            _lastSnapshotUtc = DateTime.UtcNow;
            _snapshot = _fpsHold.Apply(s, _lastSnapshotUtc);
            Redraw();
        });
    }

    public void PostConnection(bool connected)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            _connected = connected;
            if (!connected) _snapshot = null;
            Redraw();
        });
    }

    private bool IsStale => DateTime.UtcNow - _lastSnapshotUtc > StaleAfter;

    private void OnTick()
    {
        // Перерисовка нужна, только чтобы заметить «нет данных» и переехать на монитор игры.
        if (_alertRow is not null && !AlertShown) { _alertRow = null; Redraw(); }
        else if (_connected && IsStale) Redraw();
        else if (Visible && MovedToAnotherScreen()) Redraw();
        else if (Visible) ReassertTopmost();
    }

    private void Redraw()
    {
        var normal = _wanted && (!_cfg.OnlyWhenGameRunning || (_snapshot?.Fps is not null && !IsStale));
        var forced = AlertShown && _alertForced;
        if (!normal && !forced)
        {
            if (Visible) Hide();
            return;
        }

        var rows = normal ? OverlayLayout.Build(_snapshot, _connected, IsStale, _cfg.EffectiveMetrics) : [];
        if (AlertShown) rows = [_alertRow!, .. rows];
        var scale = DeviceDpi / 96f;
        var screen = TargetScreen();
        var stretch = _cfg.Layout == OverlayLayoutMode.Line && _cfg.StretchLine ? screen.Bounds.Width : 0;
        using var bmp = _renderer.Render(rows, _cfg, scale, stretch);
        _bitmapSize = bmp.Size;
        var pos = ComputePosition(bmp.Size, scale, screen);
        if (!Visible) Show();
        Present(bmp, pos);
        _shownAt = pos;
        ReassertTopmost();
    }

    private Screen TargetScreen()
    {
        if (_cfg.FollowForegroundMonitor)
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero) return Screen.FromHandle(fg);
        }
        return Screen.PrimaryScreen ?? Screen.AllScreens[0];
    }

    private Point ComputePosition(Size size, float scale, Screen screen)
    {
        // Безрамочные игры занимают весь экран, поэтому берём Bounds, а не WorkingArea (без панели задач).
        var a = screen.Bounds;
        // Строка во всю ширину прижимается к краю вплотную.
        var full = size.Width >= a.Width;
        var m = full ? 0 : (int)MathF.Round(Math.Max(0, _cfg.Margin) * scale);
        int left = a.Left + m, right = a.Right - size.Width - m, cx = a.Left + (a.Width - size.Width) / 2;
        int top = a.Top + m, bottom = a.Bottom - size.Height - m, cy = a.Top + (a.Height - size.Height) / 2;
        return _cfg.Position switch
        {
            OverlayPosition.Top => new(cx, top),
            OverlayPosition.TopRight => new(right, top),
            OverlayPosition.Left => new(left, cy),
            OverlayPosition.Right => new(right, cy),
            OverlayPosition.BottomLeft => new(left, bottom),
            OverlayPosition.Bottom => new(cx, bottom),
            OverlayPosition.BottomRight => new(right, bottom),
            _ => new(left, top),
        };
    }

    private void Present(Bitmap bmp, Point pos)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = IntPtr.Zero;
        var old = IntPtr.Zero;
        try
        {
            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            old = Native.SelectObject(memDc, hBitmap);
            var size = new Native.SIZE(bmp.Width, bmp.Height);
            var src = new Native.POINT(0, 0);
            var dst = new Native.POINT(pos.X, pos.Y);
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER,
                SourceConstantAlpha = 255,
                AlphaFormat = Native.AC_SRC_ALPHA,
            };
            Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, screenDc);
            if (hBitmap != IntPtr.Zero)
            {
                Native.SelectObject(memDc, old);
                Native.DeleteObject(hBitmap);
            }
            Native.DeleteDC(memDc);
        }
    }

    /// <summary>Игра в безрамочном окне может встать поверх: раз в секунду возвращаем себя наверх, не трогая фокус.</summary>
    private void ReassertTopmost() =>
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);

    /// <summary>Активное окно (игра) на другом мониторе: надо перерисовать там (ширина растянутой строки зависит от экрана).</summary>
    private bool MovedToAnotherScreen() =>
        _cfg.FollowForegroundMonitor && _bitmapSize != Size.Empty
        && ComputePosition(_bitmapSize, DeviceDpi / 96f, TargetScreen()) != _shownAt;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tick.Dispose();
        if (IsHandleCreated && _hotkeyRegistered) Native.UnregisterHotKey(Handle, HotkeyId);
        if (IsHandleCreated && _benchHotkeyRegistered) Native.UnregisterHotKey(Handle, BenchHotkeyId);
        _renderer.Dispose();
        base.OnFormClosed(e);
    }
}
