using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FiftyCal.Dashboard;

public static class Converters
{
    /// <summary>"Cpu" → геометрия иконки Icon.Cpu из ресурсов.</summary>
    public static readonly IValueConverter Icon = new FuncValueConverter<string?, Geometry?>(key =>
        key is not null && Application.Current?.TryGetResource("Icon." + key, null, out var g) == true ? g as Geometry : null);

    /// <summary>Предпросмотр оверлея: строка во всю ширину или по содержимому.</summary>
    public static readonly IValueConverter StretchToAlignment = new FuncValueConverter<bool, Avalonia.Layout.HorizontalAlignment>(
        b => b ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Left);

    public static readonly IValueConverter NotEmpty = new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s));
}
