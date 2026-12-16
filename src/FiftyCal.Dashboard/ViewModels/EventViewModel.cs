using FiftyCal.Core.Localization;
using System.Windows.Input;
using Avalonia.Media;

namespace FiftyCal.Dashboard.ViewModels;

/// <summary>Строка таблицы «События»: время, статус (точка + слово), описание.</summary>
public sealed class EventViewModel(DateTimeOffset time, Level level, string title, string? detail = null, ICommand? open = null, object? openArg = null)
{
    public DateTimeOffset Time { get; } = time;
    public Level Level { get; } = level;
    public string Title { get; } = title;
    public string? Detail { get; } = detail;
    public ICommand? OpenCommand { get; } = open;
    public object? OpenArgument { get; } = openArg;
    public bool CanOpen => OpenCommand is not null;

    public string TimeText => Time.ToLocalTime() is var t && t.Date == DateTimeOffset.Now.Date ? t.ToString("HH:mm:ss") : t.ToString("dd.MM HH:mm");
    public string LevelText => Level switch
    {
        Level.Ok => L.T("Онлайн"),
        Level.Warning => L.T("Внимание"),
        Level.Critical => L.T("Критично"),
        _ => L.T("Инфо"),
    };
    public IBrush LevelBrush => new SolidColorBrush(Palette.For(Level));
}

/// <summary>Карточка отчёта о сбое на странице «Сбои».</summary>
public sealed class ReportViewModel(Services.ReportInfo info)
{
    public Services.ReportInfo Info { get; } = info;
    public string Title => Info.TypeTitle;
    public string TimeText => Info.IncidentTime.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    public string Summary => string.IsNullOrWhiteSpace(Info.Summary) ? Info.Reason : Info.Summary;
    public string Counts => L.F("фактов: {0} · гипотез: {1}", Info.Facts, Info.Hypotheses);
    public string? Culprit => Info.Culprit;
    public bool HasCulprit => !string.IsNullOrEmpty(Info.Culprit);
    public IBrush LevelBrush => new SolidColorBrush(Palette.For(Info.Level));
}
