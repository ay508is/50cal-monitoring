using FiftyCal.Core.Localization;

namespace FiftyCal.Games.Advisor;

/// <summary>Text in all three languages: Russian template from the code, en/uk from the dictionaries. English goes to AI reports.</summary>
public readonly record struct Loc(string Ru, string Uk, string En)
{
    public static Loc Of(string ruFormat, params object?[] args) =>
        new(L.Format(L.Russian, ruFormat, args), L.Format(L.Ukrainian, ruFormat, args), L.Format(L.English, ruFormat, args));

    /// <summary>Template whose first argument is itself translated text (each language gets its own).</summary>
    public static Loc With(string ruFormat, Loc first, params object?[] more) =>
        new(L.Format(L.Russian, ruFormat, [first.Ru, .. more]), L.Format(L.Ukrainian, ruFormat, [first.Uk, .. more]), L.Format(L.English, ruFormat, [first.En, .. more]));

    /// <summary>On the current UI language.</summary>
    public string Text => L.Pick(Ru, En, Uk);

    public override string ToString() => Text;
}

/// <summary>Russian names of the game settings the readers report in English (for the UI and advice texts).</summary>
public static class SettingNames
{
    private static readonly Dictionary<string, string> Ru = new()
    {
        ["Resolution width"] = "Ширина разрешения",
        ["Resolution height"] = "Высота разрешения",
        ["Window mode"] = "Режим окна",
        ["V-Sync"] = "V-Sync",
        ["Frame rate limit"] = "Ограничение FPS в игре",
        ["Dynamic resolution"] = "Динамическое разрешение",
        ["Resolution scale, %"] = "Масштаб разрешения, %",
        ["View distance"] = "Дальность прорисовки",
        ["Shadows"] = "Тени",
        ["Global illumination"] = "Глобальное освещение",
        ["Reflections"] = "Отражения",
        ["Post-processing"] = "Постобработка",
        ["Textures"] = "Текстуры",
        ["Effects"] = "Эффекты",
        ["Foliage"] = "Растительность",
        ["Shading"] = "Затенение",
        ["Anti-aliasing"] = "Сглаживание",
        ["Quality level index"] = "Уровень качества (номер)",
    };

    /// <summary>Russian name (a translation key) or the English name itself for unknown settings.</summary>
    public static string RuOf(string en) => Ru.TryGetValue(en, out var ru) ? ru : en;

    /// <summary>Name on the current UI language.</summary>
    public static string Title(string en) => Ru.TryGetValue(en, out var ru) ? L.T(ru) : en;
}
