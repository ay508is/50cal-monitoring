using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>
/// Окно оверлея: layered + click-through + topmost + no-activate. Содержимое рисуется в картинку и отдаётся
/// Windows через UpdateLayeredWindow, так что без новых данных окно ничего не делает (нет цикла отрисовки).
/// </summary>
internal sealed class OverlayForm : Form
{
    private const int HotkeyId = 0x50CA;
    /// <summary>Если снимков нет дольше, показываем «нет данных» (служба зависла или остановлена).</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    private readonly OverlaySettings _settings;
    private readonly OverlayRenderer _renderer = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };

    private LiveSnapshot? _snapshot;
    private DateTime _lastSnapshotUtc;
    private bool _connected;
    private bool _wanted;
    private Size _bitmapSize;

    public event Action<string>? Notice;

    public OverlayForm(OverlaySettings settings)
    {
        _settings = settings;
        _wanted = settings.StartVisible;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "50cal overlay";
        _tick.Tick += (_, _) => OnTick();
    }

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
        if (!OverlaySettings.TryParseHotkey(_settings.Hotkey, out var mods, out var key))
        {
            Notice?.Invoke($"Не понял горячую клавишу \"{_settings.Hotkey}\" в {OverlaySettings.FilePath}");
            return;
        }
        if (!Native.RegisterHotKey(Handle, HotkeyId, mods | Native.MOD_NOREPEAT, (uint)key))
            Notice?.Invoke($"Горячая клавиша {_settings.Hotkey} занята другой программой. Поменяйте её в {OverlaySettings.FilePath}");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId)
        {
            Toggle();
            return;
        }
        base.WndProc(ref m);
    }

    public void Toggle()
    {
        _wanted = !_wanted;
        Redraw();
    }

    public void SetCorner(OverlayCorner corner)
    {
        _settings.Corner = corner;
        _settings.Save();
        Redraw();
    }

    /// <summary>Вызывается из фонового потока клиента.</summary>
    public void PostSnapshot(LiveSnapshot s)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            _snapshot = s;
            _lastSnapshotUtc = DateTime.UtcNow;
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
        if (_connected && IsStale) Redraw();
        else if (Visible) ReassertTopmost();
    }

    private void Redraw()
    {
        var show = _wanted && (!_settings.OnlyWhenGameRunning || (_snapshot?.Fps is not null && !IsStale));
        if (!show)
        {
            if (Visible) Hide();
            return;
        }

        var rows = OverlayLayout.Build(_snapshot, _connected, IsStale);
        var scale = DeviceDpi / 96f;
        using var bmp = _renderer.Render(rows, _settings, scale);
        _bitmapSize = bmp.Size;
        var pos = ComputePosition(bmp.Size, scale);
        if (!Visible) Show();
        Present(bmp, pos);
        ReassertTopmost();
    }

    private Point ComputePosition(Size size, float scale)
    {
        Screen screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (_settings.FollowForegroundMonitor)
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero) screen = Screen.FromHandle(fg);
        }
        // Безрамочные игры занимают весь экран, поэтому берём Bounds, а не WorkingArea (без панели задач).
        var area = screen.Bounds;
        var m = (int)MathF.Round(_settings.Margin * scale);
        return _settings.Corner switch
        {
            OverlayCorner.TopRight => new(area.Right - size.Width - m, area.Top + m),
            OverlayCorner.BottomLeft => new(area.Left + m, area.Bottom - size.Height - m),
            OverlayCorner.BottomRight => new(area.Right - size.Width - m, area.Bottom - size.Height - m),
            _ => new(area.Left + m, area.Top + m),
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
    private void ReassertTopmost()
    {
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        if (_settings.FollowForegroundMonitor && _bitmapSize != Size.Empty)
        {
            var pos = ComputePosition(_bitmapSize, DeviceDpi / 96f);
            if (pos != Location) Native.SetWindowPos(Handle, IntPtr.Zero, pos.X, pos.Y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | 0x4 /* SWP_NOZORDER */);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tick.Dispose();
        if (IsHandleCreated) Native.UnregisterHotKey(Handle, HotkeyId);
        _renderer.Dispose();
        base.OnFormClosed(e);
    }
}
