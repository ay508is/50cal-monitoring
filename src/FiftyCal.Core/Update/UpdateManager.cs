using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.Core.Update;

/// <summary>
/// Логика обновления без привязки к Windows: проверка, скачивание, решение «ставить сейчас или ждать», запись status.json.
/// Сам запуск установщика и перезапуск окон пользователя делает служба (FiftyCal.Agent.UpdateService) через <see cref="Launch"/>.
/// </summary>
public sealed class UpdateManager
{
    private readonly UpdateOptions _options;
    private readonly UpdateFeed _feed;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private UpdateStatus _status;
    private UpdateManifest? _ready;
    private string? _readyPath;

    public UpdateManager(UpdateOptions options, Version current, UpdateFeed? feed = null, ILogger? logger = null, Func<DateTimeOffset>? now = null)
    {
        _options = options;
        Current = current;
        _feed = feed ?? new UpdateFeed(options.FeedUrl, options.EffectivePublicKey);
        _logger = logger ?? NullLogger.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Directory = options.ResolvedDirectory;

        var previous = UpdateStatus.TryRead(StatusPath);
        _status = new UpdateStatus
        {
            State = options.Enabled ? UpdateState.Idle : UpdateState.Disabled,
            CurrentVersion = UpdateVersion.Format(current),
            LastCheckUtc = previous?.LastCheckUtc,
            FailedVersion = previous?.FailedVersion,
            InstallingVersion = previous?.InstallingVersion,
            AutoInstall = AutoInstall,
        };
    }

    public Version Current { get; }
    public string Directory { get; }
    public string StatusPath => UpdateProtocol.StatusPath(Directory);
    public string PreferencesPath => Path.Combine(Directory, "preferences.json");
    public string RelaunchPath => Path.Combine(Directory, "relaunch.json");
    public UpdateStatus Status => _status;
    public bool HasPublicKey => !string.IsNullOrWhiteSpace(_options.EffectivePublicKey);

    public bool AutoInstall => UpdatePreferences.Read(PreferencesPath).AutoInstall ?? _options.AutoInstall;

    /// <summary>Запуск установщика: путь к проверенному файлу и версия. Возвращает false, если не удалось запустить.</summary>
    public Func<string, UpdateManifest, bool>? Launch { get; set; }

    /// <summary>
    /// Вызывается при старте службы: если перед перезапуском ставили обновление, отмечаем, получилось ли,
    /// и убираем старые установщики.
    /// </summary>
    public void OnStartup()
    {
        var installing = _status.InstallingVersion;
        if (installing is not null && UpdateVersion.TryParse(installing, out var target))
        {
            if (Current >= target)
            {
                _logger.LogInformation("Обновление до {Version} установлено", installing);
                Set(_status with { State = UpdateState.Installed, InstallingVersion = null, FailedVersion = null, AvailableVersion = null, Message = null });
            }
            else
            {
                _logger.LogWarning("Обновление до {Version} не установилось, работает {Current}", installing, UpdateVersion.Format(Current));
                Set(_status with
                {
                    State = UpdateState.Failed, InstallingVersion = null, FailedVersion = installing,
                    Message = $"Обновление до {installing} не установилось. Лог: {Path.Combine(Directory, "install-" + installing + ".log")}",
                });
            }
        }
        else
        {
            Set(_status);
        }
        CleanupOldInstallers();
    }

    /// <summary>Проверить и, если есть новая версия, скачать. Возвращает итоговое состояние.</summary>
    public async Task<UpdateState> CheckAsync(CancellationToken ct)
    {
        if (!_options.Enabled) return Set(_status with { State = UpdateState.Disabled }).State;
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.State == UpdateState.Installing) return _status.State;
            Set(_status with { State = UpdateState.Checking, Message = null, Progress = null });

            UpdateManifest? m;
            try
            {
                m = await _feed.GetLatestAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Проверка обновлений не удалась: {Error}", ex.Message);
                return Set(_status with { State = UpdateState.Failed, Message = "Нет связи с GitHub: " + ex.Message, LastCheckUtc = _now() }).State;
            }
            catch (UpdateVerificationException ex)
            {
                _logger.LogWarning("Обновление отклонено: {Error}", ex.Message);
                return Set(_status with { State = UpdateState.Failed, Message = ex.Message, LastCheckUtc = _now() }).State;
            }

            if (m is null || UpdateVersion.Parse(m.Version) <= Current)
            {
                _ready = null;
                _readyPath = null;
                return Set(_status with
                {
                    State = UpdateState.UpToDate, AvailableVersion = null, ReleaseUrl = m?.ReleaseUrl, Notes = null,
                    Message = null, LastCheckUtc = _now(),
                }).State;
            }

            _logger.LogInformation("Найдено обновление {Version} (сейчас {Current})", m.Version, UpdateVersion.Format(Current));
            Set(_status with
            {
                State = UpdateState.Downloading, AvailableVersion = m.Version, ReleaseUrl = m.ReleaseUrl, Notes = m.Notes,
                Progress = 0, LastCheckUtc = _now(),
            });

            var lastReport = 0.0;
            var progress = new Progress<double>(p =>
            {
                if (p - lastReport < 0.05 && p < 1) return;
                lastReport = p;
                Set(_status with { Progress = Math.Round(p, 3) });
            });
            try
            {
                _readyPath = await _feed.DownloadAsync(m, Directory, progress, ct);
                _ready = m;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or UpdateVerificationException
                                           or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Скачивание обновления {Version} не удалось: {Error}", m.Version, ex.Message);
                return Set(_status with { State = UpdateState.Failed, Progress = null, Message = "Скачивание не удалось: " + ex.Message }).State;
            }

            _logger.LogInformation("Обновление {Version} скачано и проверено: {Path}", m.Version, _readyPath);
            return Set(_status with { State = UpdateState.Ready, Progress = null, Message = null }).State;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Можно ли ставить скачанное обновление само: включено, нет игры <see cref="UpdateOptions.AutoInstallIdle"/>,
    /// и эта версия раньше не падала при установке.
    /// </summary>
    public bool ShouldAutoInstall(DateTimeOffset? lastGameSeenUtc)
    {
        if (_ready is null || _status.State != UpdateState.Ready || !AutoInstall) return false;
        if (_status.FailedVersion == _ready.Version) return false;
        return lastGameSeenUtc is null || _now() - lastGameSeenUtc.Value >= _options.AutoInstallIdle;
    }

    /// <summary>Ставит скачанное обновление. Возвращает текст для пользователя.</summary>
    public async Task<string> InstallAsync(bool manual, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.State == UpdateState.Installing) return "Обновление уже устанавливается";
            if (_ready is null || _readyPath is null) return "Нет скачанного обновления. Нажмите «Проверить»";
            if (!HasPublicKey) return "В этой сборке нет ключа проверки обновлений, поставьте новую версию вручную со страницы релиза";
            if (!UpdateFeed.VerifyFile(_readyPath, _ready))
            {
                _ready = null;
                Set(_status with { State = UpdateState.Failed, Message = "Скачанный установщик изменился, скачаю заново при следующей проверке" });
                return _status.Message!;
            }
            if (Launch is null) return "Установка недоступна";

            _logger.LogInformation("Установка обновления {Version} ({How})", _ready.Version, manual ? "по кнопке" : "автоматически");
            Set(_status with { State = UpdateState.Installing, InstallingVersion = _ready.Version, Message = null });
            if (Launch(_readyPath, _ready)) return "Устанавливаю " + _ready.Version + ": служба и окна перезапустятся сами";

            Set(_status with { State = UpdateState.Failed, InstallingVersion = null, FailedVersion = _ready.Version, Message = "Не удалось запустить установщик" });
            return _status.Message!;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Установщик завершился, а служба всё ещё работает: значит, он не дошёл до замены файлов
    /// (иначе остановил бы службу). Эту версию больше не ставим сами.
    /// </summary>
    public void MarkInstallFailed(int exitCode)
    {
        var v = _status.InstallingVersion ?? _ready?.Version;
        _logger.LogWarning("Установщик {Version} завершился с кодом {Code}, служба не перезапускалась", v, exitCode);
        Set(_status with
        {
            State = UpdateState.Failed, InstallingVersion = null, FailedVersion = v,
            Message = $"Установщик {v} завершился с кодом {exitCode}. Лог: {Path.Combine(Directory, "install-" + v + ".log")}",
        });
        // Скачанный файл остаётся: по кнопке «Установить» можно попробовать ещё раз.
        if (_ready is not null) Set(_status with { State = UpdateState.Ready });
    }

    public void SetAutoInstall(bool on)
    {
        new UpdatePreferences { AutoInstall = on }.Write(PreferencesPath);
        Set(_status with { AutoInstall = on });
    }

    private UpdateStatus Set(UpdateStatus s)
    {
        s = s with { UpdatedUtc = _now(), AutoInstall = AutoInstall };
        _status = s;
        try
        {
            s.Write(StatusPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("Не удалось записать {Path}: {Error}", StatusPath, ex.Message);
        }
        return s;
    }

    private void CleanupOldInstallers()
    {
        try
        {
            if (!System.IO.Directory.Exists(Directory)) return;
            foreach (var f in System.IO.Directory.EnumerateFiles(Directory, "FiftyCal-Setup-*"))
            {
                var name = Path.GetFileNameWithoutExtension(f.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) ? f[..^8] : f);
                if (UpdateVersion.TryParse(name["FiftyCal-Setup-".Length..], out var v) && v > Current && !f.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                    continue;
                File.Delete(f);
            }
            // Логи установки храним только последние пять.
            foreach (var f in System.IO.Directory.EnumerateFiles(Directory, "install-*.log").OrderByDescending(File.GetLastWriteTimeUtc).Skip(5))
                File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("Очистка старых установщиков: {Error}", ex.Message);
        }
    }
}
