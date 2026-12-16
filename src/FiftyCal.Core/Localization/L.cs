using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FiftyCal.Core.Localization;

/// <summary>
/// Перевод интерфейса: русский (исходный), английский, украинский.
/// Ключ перевода — сам русский текст (для строк с подстановками — русский шаблон с {0}, {1}...), поэтому код
/// читается как раньше, а пропущенный перевод показывает русский/английский текст, а не пустоту.
/// Словари: Localization/en.json и uk.json (вшиты в сборку). Язык: %LocalAppData%\FiftyCal\ui.json,
/// по умолчанию — язык Windows (русский → ru, украинский → uk, остальные → en).
/// Отчёты для ИИ и логи сюда не относятся: они всегда на английском.
/// </summary>
public static class L
{
    public const string Russian = "ru";
    public const string English = "en";
    public const string Ukrainian = "uk";

    /// <summary>Языки в порядке показа в настройках: код и самоназвание.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
        [(English, "English"), (Ukrainian, "Українська"), (Russian, "Русский")];

    private static readonly Lazy<FrozenDictionary<string, string>> En = new(() => LoadTable(English));
    private static readonly Lazy<FrozenDictionary<string, string>> Uk = new(() => LoadTable(Ukrainian));

    private static string? _language;

    /// <summary>Текущий язык интерфейса ("ru", "en", "uk"). Читается из ui.json при первом обращении.</summary>
    public static string Language
    {
        get => _language ??= UiSettings.Load().Language ?? DetectSystemLanguage();
        set => _language = Normalize(value) ?? English;
    }

    /// <summary>Перевод русского текста на текущий язык.</summary>
    public static string T(string ru) => Get(Language, ru);

    /// <summary>Перевод шаблона и подстановка аргументов (string.Format, текущая культура).</summary>
    public static string F(string ruFormat, params object?[] args) => Format(Language, ruFormat, args);

    /// <summary>Текст на текущем языке: английский, украинский (если есть, иначе английский) или русский.</summary>
    public static string Pick(string ru, string en, string? uk) => Language switch
    {
        English => en,
        Ukrainian => string.IsNullOrEmpty(uk) ? en : uk,
        _ => ru,
    };

    /// <summary>Перевод на заданный язык (служба пишет тексты сразу на всех языках).</summary>
    public static string Get(string language, string ru)
    {
        if (string.IsNullOrEmpty(ru)) return ru;
        switch (language)
        {
            case English:
                return En.Value.TryGetValue(ru, out var en) ? en : ru;
            case Ukrainian:
                // Нет украинского — лучше английский, чем русский.
                if (Uk.Value.TryGetValue(ru, out var uk)) return uk;
                return En.Value.TryGetValue(ru, out var en2) ? en2 : ru;
            default:
                return ru;
        }
    }

    public static string Format(string language, string ruFormat, params object?[] args)
    {
        var fmt = Get(language, ruFormat);
        if (args.Length == 0) return fmt;
        if (args.Any(a => a is LocText))
        {
            args = (object?[])args.Clone(); // один и тот же массив форматируется на нескольких языках
            for (var i = 0; i < args.Length; i++)
                if (args[i] is LocText t) args[i] = t.For(language);
        }
        try { return string.Format(CultureInfo.CurrentCulture, fmt, args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, ruFormat, args); }
    }

    /// <summary>Есть ли перевод (для тестов полноты словарей).</summary>
    public static bool Has(string language, string ru) => language switch
    {
        English => En.Value.ContainsKey(ru),
        Ukrainian => Uk.Value.ContainsKey(ru),
        _ => true,
    };

    public static IReadOnlyDictionary<string, string> Table(string language) => language == Ukrainian ? Uk.Value : En.Value;

    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var c = code.Trim().ToLowerInvariant();
        if (c.Length > 2) c = c[..2];
        return c switch { "ru" => Russian, "uk" or "ua" => Ukrainian, "en" => English, _ => null };
    }

    /// <summary>Язык Windows: GetUserDefaultUILanguage (работает и с InvariantGlobalization, как у оверлея).</summary>
    public static string DetectSystemLanguage()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var primary = GetUserDefaultUILanguage() & 0x3FF;
                return primary switch { 0x19 => Russian, 0x22 => Ukrainian, _ => English };
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? English;
    }

    private static FrozenDictionary<string, string> LoadTable(string language)
    {
        try
        {
            using var stream = typeof(L).Assembly.GetManifestResourceStream($"FiftyCal.Core.Localization.{language}.json");
            if (stream is null) return FrozenDictionary<string, string>.Empty;
            var d = JsonSerializer.Deserialize(stream, LocJson.Default.DictionaryStringString);
            return (d ?? []).Where(p => !string.IsNullOrEmpty(p.Value)).ToFrozenDictionary(p => p.Key, p => p.Value);
        }
        catch (JsonException)
        {
            return FrozenDictionary<string, string>.Empty;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}

/// <summary>%LocalAppData%\FiftyCal\ui.json: общие настройки интерфейса для Bullet Monitor и оверлея.</summary>
public sealed class UiSettings
{
    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "ui.json");

    /// <summary>"ru", "en", "uk" или null (как в Windows).</summary>
    public string? Language { get; set; }

    public static UiSettings Load(string? path = null)
    {
        try
        {
            path ??= DefaultFilePath;
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize(File.ReadAllText(path), LocJson.Default.UiSettings) ?? new();
                s.Language = L.Normalize(s.Language);
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, LocJson.Default.UiSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(UiSettings))]
internal sealed partial class LocJson : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>
/// Текст сразу на русском и украинском (английский пишется отдельно, он же идёт в отчёты для ИИ). Нужен там,
/// где текст сохраняется в файл и потом показывается на любом языке: выводы стресс-теста и игровых сессий.
/// В <see cref="L.Format"/> аргумент-LocText подставляется на языке шаблона.
/// </summary>
public readonly record struct LocText(string Ru, string Uk)
{
    public static LocText Of(string ruFormat, params object?[] args) =>
        new(L.Format(L.Russian, ruFormat, args), L.Format(L.Ukrainian, ruFormat, args));

    public string For(string language) => language == L.Ukrainian ? Uk : Ru;

    public override string ToString() => Ru;
}
