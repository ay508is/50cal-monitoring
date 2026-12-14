using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.Services;

/// <summary>
/// Ищет отчёты по игровым сессиям: служба пишет в %ProgramData%\FiftyCal\sessions (пользователям только чтение),
/// запуск без прав админа пишет в %LocalAppData%\FiftyCal\sessions.
/// </summary>
public sealed class SessionScanner
{
    public SessionScanner(IEnumerable<string>? roots = null)
    {
        Roots = roots?.ToList() ??
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "sessions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "sessions"),
        ];
    }

    public IReadOnlyList<string> Roots { get; }

    public string PrimaryDirectory => Roots.FirstOrDefault(Directory.Exists) ?? Roots[0];

    public List<GameSession> Scan() => SessionStore.Scan(Roots);

    public string? MarkdownOf(GameSession s) => SessionStore.FindMarkdown(Roots, s);
}
