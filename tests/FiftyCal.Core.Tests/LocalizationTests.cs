using System.Text.RegularExpressions;
using FiftyCal.Core.Localization;

namespace FiftyCal.Core.Tests;

public class LocalizationTests
{
    private static readonly Regex Cyrillic = new("[А-Яа-яЁё]");
    private static readonly Regex Placeholder = new(@"\{\d+[^}]*\}");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FiftyCal.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("FiftyCal.sln not found");
    }

    /// <summary>Все ключи из кода: L.T("…"), L.F("…"), LocText.Of("…"), L.Get(язык, "…") и {l:T '…'} в разметке.</summary>
    private static IEnumerable<(string Key, string File)> UsedKeys()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var cs = new Regex(@"(?:L\.T|L\.F|LocText\.Of|L\.Get\([^,]+,)\(?\s*""((?:\\.|[^""\\])*)""");
        var xaml = new Regex(@"\{l:T '([^']*)'\}");
        foreach (var file in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (file.EndsWith(".cs", StringComparison.Ordinal))
                foreach (Match m in cs.Matches(File.ReadAllText(file)))
                    yield return (Regex.Unescape(m.Groups[1].Value), file);
            else if (file.EndsWith(".axaml", StringComparison.Ordinal))
                foreach (Match m in xaml.Matches(File.ReadAllText(file)))
                {
                    var k = m.Groups[1].Value;
                    if (k.StartsWith("{}", StringComparison.Ordinal)) k = k[2..];
                    yield return (k.Replace("&#10;", "\n").Replace("&quot;", "\"").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">"), file);
                }
        }
    }

    [Theory]
    [InlineData(L.English)]
    [InlineData(L.Ukrainian)]
    public void Every_russian_text_in_the_code_is_translated(string language)
    {
        var missing = UsedKeys().Where(k => Cyrillic.IsMatch(k.Key) && !L.Has(language, k.Key))
            .Select(k => $"{Path.GetFileName(k.File)}: {k.Key}").Distinct().ToList();
        Assert.True(missing.Count == 0, $"No {language} translation for:\n" + string.Join("\n", missing));
    }

    [Theory]
    [InlineData(L.English)]
    [InlineData(L.Ukrainian)]
    public void Translations_keep_placeholders_and_edge_spaces(string language)
    {
        foreach (var (ru, tr) in L.Table(language))
        {
            Assert.Equal(Placeholder.Matches(ru).Select(m => m.Value).Order(), Placeholder.Matches(tr).Select(m => m.Value).Order());
            Assert.Equal(ru.StartsWith(' '), tr.StartsWith(' '));
            Assert.Equal(ru.EndsWith(' '), tr.EndsWith(' '));
        }
    }

    [Fact]
    public void Format_translates_and_falls_back()
    {
        Assert.Equal("CPU temperature 95 °C (threshold 90 °C).", L.Format(L.English, "Температура процессора {0} °C (порог {1} °C).", 95, 90));
        Assert.Equal("Температура процесора 95 °C (поріг 90 °C).", L.Format(L.Ukrainian, "Температура процессора {0} °C (порог {1} °C).", 95, 90));
        Assert.Equal("Нет такого ключа {0}", L.Format(L.Russian, "Нет такого ключа {0}", "{0}"));
        Assert.Equal("неизвестная строка", L.Get(L.English, "неизвестная строка"));
        var loc = LocText.Of("{0}: ошибок {1:N0}. {2} Первая: {3}", LocText.Of("Процессор"), 3, LocText.Of("Система стабильна"), "x");
        Assert.StartsWith("Процесор: помилок 3.", loc.Uk);
        Assert.Contains("Система стабільна", loc.Uk);
        Assert.StartsWith("Процессор: ошибок 3.", loc.Ru);
    }

    [Theory]
    [InlineData("uk-UA", L.Ukrainian)]
    [InlineData("ua", L.Ukrainian)]
    [InlineData("RU", L.Russian)]
    [InlineData("en-US", L.English)]
    [InlineData("de", null)]
    [InlineData("", null)]
    public void Normalizes_language_codes(string code, string? expected) => Assert.Equal(expected, L.Normalize(code));

    [Fact]
    public void Ui_settings_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), "fiftycal-ui-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new UiSettings { Language = L.Ukrainian }.Save(path);
            Assert.Equal(L.Ukrainian, UiSettings.Load(path).Language);
            Assert.Null(UiSettings.Load(path + ".missing").Language);
        }
        finally { File.Delete(path); }
    }
}
