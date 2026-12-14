namespace FiftyCal.Core.Update;

/// <summary>Секция "Update" в appsettings.json службы.</summary>
public sealed class UpdateOptions
{
    public const string SectionName = "Update";

    public const string GitHubFeed = "https://github.com/ay508is/50cal-monitoring/releases/latest/download/";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Откуда брать update.json: https-адрес папки (по умолчанию последний релиз на GitHub)
    /// или локальная папка (для проверки в CI).
    /// </summary>
    public string FeedUrl { get; set; } = GitHubFeed;

    /// <summary>Открытый ключ проверки подписи (base64 SubjectPublicKeyInfo). Пусто = ключ, вшитый в сборку.</summary>
    public string? PublicKey { get; set; }

    /// <summary>Первая проверка после запуска службы.</summary>
    public TimeSpan FirstCheckDelay { get; set; } = TimeSpan.FromMinutes(2);

    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Ставить скачанное обновление самостоятельно (если пользователь не выключил это в Bullet Monitor).</summary>
    public bool AutoInstall { get; set; } = true;

    /// <summary>Сколько должно пройти без игры, прежде чем ставить обновление само.</summary>
    public TimeSpan AutoInstallIdle { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Папка для status.json и скачанных установщиков. Переменные окружения раскрываются.</summary>
    public string Directory { get; set; } = @"%ProgramData%\FiftyCal\updates";

    public string ResolvedDirectory => Path.GetFullPath(Environment.ExpandEnvironmentVariables(Directory));

    public string EffectivePublicKey => string.IsNullOrWhiteSpace(PublicKey) ? UpdateKeys.ReleasePublicKey : PublicKey.Trim();
}

/// <summary>
/// Открытый ключ релизов. Пара создаётся один раз скриптом installer/New-UpdateSigningKey.ps1:
/// закрытый ключ хранится только в секрете UPDATE_SIGNING_KEY репозитория, открытый вписывается сюда.
/// Пустая строка: обновления находятся и показываются, но сами не ставятся.
/// </summary>
public static class UpdateKeys
{
    public const string ReleasePublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEiiN5sgAEs8OGCaUU0WsUpo5omypMGLFkVki9Ejwo+cQvWiPNB90c9TD+l7nxqyhgnLhG9H90VgzTMtKJW1k1qA==";
}

/// <summary>Команды Bullet Monitor → служба по named pipe <see cref="PipeName"/>: одна строка запроса, одна строка ответа.</summary>
public static class UpdateProtocol
{
    public const string PipeName = "FiftyCal.Update";

    public const string Check = "check";
    public const string Install = "install";
    public const string AutoOn = "auto-on";
    public const string AutoOff = "auto-off";

    public const string Ok = "ok";

    public static string StatusPath(string directory) => Path.Combine(directory, "status.json");

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "updates");
}
