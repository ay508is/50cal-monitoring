using System.Runtime.CompilerServices;

namespace FiftyCal.Dashboard.Tests;

internal static class TestLanguage
{
    /// <summary>Тесты проверяют русские тексты (исходный язык), независимо от языка машины, где они идут.</summary>
    [ModuleInitializer]
    internal static void Init() => FiftyCal.Core.Localization.L.Language = FiftyCal.Core.Localization.L.Russian;
}
