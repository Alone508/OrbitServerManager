using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Orbit.Desktop;

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var model = new Dashboard();
            var window = new MainWindow { DataContext = model };
            desktop.MainWindow = window;
            window.Opened += async (_, _) => await model.ConnectAsync();
            window.Closed += (_, _) => model.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
