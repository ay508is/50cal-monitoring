using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FiftyCal.Dashboard;

public static class Converters
{
    /// <summary>"Cpu" → геометрия иконки Icon.Cpu из ресурсов.</summary>
    public static readonly IValueConverter Icon = new FuncValueConverter<string?, Geometry?>(key =>
        key is not null && Application.Current?.TryGetResource("Icon." + key, null, out var g) == true ? g as Geometry : null);

    public static readonly IValueConverter NotEmpty = new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s));
}
