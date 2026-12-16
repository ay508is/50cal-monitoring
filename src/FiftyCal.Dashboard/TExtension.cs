using Avalonia.Markup.Xaml;
using FiftyCal.Core.Localization;

namespace FiftyCal.Dashboard;

/// <summary>
/// Перевод в XAML: <c>Text="{l:T 'Загрузка, %'}"</c>. Ключ — русский текст (см. <see cref="L"/>).
/// Значение берётся при загрузке окна; при смене языка окно пересоздаётся.
/// </summary>
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }

    public TExtension(string text) => Text = text;

    public string Text { get; set; } = "";

    // "{}" в начале — экранирование XAML для текста, который начинается с "{0}".
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text.StartsWith("{}", StringComparison.Ordinal) ? Text[2..] : Text);
}
