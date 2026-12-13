using System.Diagnostics;
using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>Окно оверлея + значок в трее + подключение к агенту.</summary>
internal sealed class OverlayApp : ApplicationContext
{
    private readonly OverlaySettings _settings = OverlaySettings.Load();
    private readonly OverlayForm _form;
    private readonly NotifyIcon _tray;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _client;

    public OverlayApp()
    {
        _form = new OverlayForm(_settings);
        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = $"50cal overlay ({_settings.Hotkey})",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.DoubleClick += (_, _) => _form.Toggle();
        _form.Notice += msg => _tray.ShowBalloonTip(5000, "50cal overlay", msg, ToolTipIcon.Warning);

        // Создаём handle сразу (горячая клавиша и BeginInvoke), окно покажется с первым снимком.
        _ = _form.Handle;

        var client = new LiveFeedClient();
        _client = Task.Run(() => client.RunAsync(_form.PostSnapshot, _form.PostConnection, _cts.Token));
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add($"Показать / скрыть ({_settings.Hotkey})", null, (_, _) => _form.Toggle());

        var corner = new ToolStripMenuItem("Угол экрана");
        foreach (var (c, title) in new[]
                 {
                     (OverlayCorner.TopLeft, "Слева сверху"), (OverlayCorner.TopRight, "Справа сверху"),
                     (OverlayCorner.BottomLeft, "Слева снизу"), (OverlayCorner.BottomRight, "Справа снизу"),
                 })
        {
            var item = new ToolStripMenuItem(title) { Checked = _settings.Corner == c };
            item.Click += (_, _) =>
            {
                _form.SetCorner(c);
                foreach (ToolStripMenuItem i in corner.DropDownItems) i.Checked = i == item;
            };
            corner.DropDownItems.Add(item);
        }
        menu.Items.Add(corner);

        menu.Items.Add("Открыть настройки (нужен перезапуск)", null, (_, _) =>
        {
            _settings.Save();
            Process.Start(new ProcessStartInfo(OverlaySettings.FilePath) { UseShellExecute = true });
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        return menu;
    }

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        try { _client.Wait(TimeSpan.FromSeconds(1)); } catch { /* выходим всё равно */ }
        _tray.Visible = false;
        _tray.Dispose();
        _form.Close();
        _form.Dispose();
        base.ExitThreadCore();
    }
}
