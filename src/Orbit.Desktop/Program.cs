using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Orbit.Desktop;

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsWindows() && !args.Contains("--platform-rendering"))
        {
            builder.With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.RedirectionSurface]
            });
        }
        builder.StartWithClassicDesktopLifetime(args);
    }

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
