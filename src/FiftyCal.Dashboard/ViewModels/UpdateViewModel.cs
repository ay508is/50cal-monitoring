using FiftyCal.Core.Localization;
using System.Diagnostics;
using System.Windows.Input;
using FiftyCal.Core.Update;

namespace FiftyCal.Dashboard.ViewModels;

/// <summary>
/// Карточка «Обновления» в настройках и плашка в боковом меню. Состояние читается из status.json службы,
/// команды (проверить, установить, автоустановка) уходят службе по named pipe.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly Func<string, Task<string>> _send;
    private UpdateStatus? _status;
    private bool _busy, _autoInstall = true, _applying;

    public UpdateViewModel(Func<string, Task<string>>? send = null)
    {
        _send = send ?? (cmd => UpdateCommandClient.SendAsync(cmd));
        CheckCommand = new RelayCommand(() => Run(UpdateProtocol.Check));
        InstallCommand = new RelayCommand(() => Run(UpdateProtocol.Install));
        OpenReleaseCommand = new RelayCommand(() =>
        {
            var url = _status?.ReleaseUrl ?? "https://github.com/ay508is/50cal-monitoring/releases";
            if (!url.StartsWith("https://github.com/", StringComparison.Ordinal)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        });
    }

    public static string StatusPath => UpdateProtocol.StatusPath(UpdateProtocol.DefaultDirectory);

    /// <summary>Сообщение пользователю (всплывашка окна).</summary>
    public Action<string>? Notify { get; set; }

    public ICommand CheckCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand OpenReleaseCommand { get; }

    public UpdateState? State => _status?.State;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) OnPropertyChanged(nameof(CanInstall)); } }
    public bool CanInstall => !_busy && _status?.State == UpdateState.Ready;
    public bool HasUpdate => _status?.State is UpdateState.Ready or UpdateState.Downloading or UpdateState.Installing;
    public string? AvailableVersion => _status?.AvailableVersion;
    public string BadgeText => _status?.State switch
    {
        UpdateState.Installing => L.T("Обновляется до ") + _status.AvailableVersion,
        UpdateState.Downloading => L.T("Скачивается ") + _status.AvailableVersion,
        _ => L.T("Доступна версия ") + _status?.AvailableVersion,
    };
    public string? Notes => string.IsNullOrWhiteSpace(_status?.Notes) ? null : _status!.Notes;

    public bool AutoInstall
    {
        get => _autoInstall;
        set
        {
            if (!Set(ref _autoInstall, value) || _applying) return;
            Run(value ? UpdateProtocol.AutoOn : UpdateProtocol.AutoOff, quiet: true);
        }
    }

    public string StatusText
    {
        get
        {
            var s = _status;
            if (s is null) return L.T("Служба ещё не проверяла обновления");
            return s.State switch
            {
                UpdateState.Idle => L.T("Первая проверка через пару минут после запуска службы"),
                UpdateState.Checking => L.T("Проверяю…"),
                UpdateState.UpToDate => L.T("Установлена последняя версия") + Checked(s),
                UpdateState.Downloading => L.F("Скачиваю {0}", s.AvailableVersion) + (s.Progress is { } p ? $": {p:P0}" : "…"),
                UpdateState.Ready when s.FailedVersion == s.AvailableVersion =>
                    L.F("Версия {0} не установилась в прошлый раз. {1} Можно попробовать ещё раз.", s.AvailableVersion, AgentText(s.Message)),
                UpdateState.Ready => L.F("Готова версия {0}. ", s.AvailableVersion) + (s.AutoInstall
                    ? L.T("Установится сама, когда не будет игры, или нажмите «Установить».")
                    : L.T("Нажмите «Установить».")),
                UpdateState.Installing => L.F("Устанавливаю {0}. Служба и окна перезапустятся сами.", s.InstallingVersion ?? s.AvailableVersion),
                UpdateState.Installed => L.F("Обновлено до {0}", s.CurrentVersion),
                UpdateState.Failed => AgentText(s.Message) ?? L.T("Ошибка обновления"),
                UpdateState.Disabled => L.T("Автообновление выключено в настройках службы"),
                _ => s.State.ToString(),
            };
        }
    }

    private static string Checked(UpdateStatus s) =>
        s.LastCheckUtc is { } t ? L.T(", проверено ") + t.ToLocalTime().ToString("dd.MM HH:mm") : "";

    /// <summary>Перечитать status.json (окно вызывает раз в пару секунд).</summary>
    public void Refresh() => Apply(UpdateStatus.TryRead(StatusPath));

    public void Apply(UpdateStatus? status)
    {
        if (status == _status) return;
        _status = status;
        _applying = true;
        try
        {
            if (status is not null && !_busy) AutoInstall = status.AutoInstall;
        }
        finally
        {
            _applying = false;
        }
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(AvailableVersion));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(Notes));
    }

    private async void Run(string command, bool quiet = false)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var reply = await _send(command);
            if (!quiet || reply != UpdateProtocol.Ok) Notify?.Invoke(reply == UpdateProtocol.Ok ? L.T("Готово") : AgentText(reply) ?? reply);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    /// <summary>
    /// Ответы службы пишутся по-русски (служба не знает языка окна). Постоянные фразы переводим по словарю,
    /// у фраз с подробностями переводим начало до двоеточия.
    /// </summary>
    internal static string? AgentText(string? text)
    {
        if (string.IsNullOrEmpty(text) || L.Language == L.Russian) return text;
        if (L.Has(L.Language, text)) return L.T(text);
        var colon = text.IndexOf(": ", StringComparison.Ordinal);
        if (colon > 0 && L.Has(L.Language, text[..(colon + 2)])) return L.T(text[..(colon + 2)]) + text[(colon + 2)..];
        foreach (var suffix in AgentSuffixes)
            if (text.EndsWith(suffix, StringComparison.Ordinal)) text = text[..^suffix.Length] + L.T(suffix);
        foreach (var prefix in AgentPrefixes)
            if (text.StartsWith(prefix, StringComparison.Ordinal)) return L.T(prefix) + text[prefix.Length..];
        return text;
    }

    private static readonly string[] AgentPrefixes = ["Скачана версия ", "Устанавливаю "];
    private static readonly string[] AgentSuffixes = [": служба и окна перезапустятся сами"];
}
