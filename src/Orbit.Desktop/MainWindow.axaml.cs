using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;

namespace Orbit.Desktop;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private void SwitchTheme(object? sender, RoutedEventArgs args)
    {
        var app = Application.Current!;
        app.RequestedThemeVariant = app.ActualThemeVariant == ThemeVariant.Dark
            ? ThemeVariant.Light : ThemeVariant.Dark;
    }
}
