using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace FiftyCal.Dashboard.Views;

public sealed partial class DashboardPage : UserControl
{
    public DashboardPage() => AvaloniaXamlLoader.Load(this);
}
