using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Orbit.Desktop;

public partial class MainWindow : Window
{
    private Dashboard Model => (Dashboard)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Model.ScrollRequested += Scroll;
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty && DataContext is Dashboard dashboard)
                dashboard.Minimized = WindowState == WindowState.Minimized;
        };
        Closed += (_, _) => Model.ScrollRequested -= Scroll;
    }

    private void Scroll()
    {
        if (ConsoleLines.ItemCount > 0) ConsoleLines.ScrollIntoView(ConsoleLines.ItemCount - 1);
    }

    private async void OpenSetup(object? sender, RoutedEventArgs e)
    {
        Model.ResetPlan();
        await new SetupWindow { DataContext = Model }.ShowDialog(this);
    }

    private async void OpenMcdr(object? sender, RoutedEventArgs e)
    {
        Model.ResetEditor();
        await new McdrWindow { DataContext = Model }.ShowDialog(this);
        Model.ResetEditor();
    }

    private void Import(object? sender, RoutedEventArgs e) => Model.Importing = true;
    private void Back(object? sender, RoutedEventArgs e) => Model.Importing = false;

    private async void Browse(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择游戏服或 MCDR 根目录", AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) Model.Root = path;
    }

    private void CommandKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Model.SendCommand.CanExecute("Console")) Model.SendCommand.Execute("Console");
        else if (e.Key is Key.Up or Key.Down && sender is TextBox input)
        {
            Model.History(e.Key == Key.Up ? -1 : 1);
            input.CaretIndex = Model.Input.Length;
        }
        else return;
        e.Handled = true;
    }

    private void SwitchTheme(object? sender, RoutedEventArgs args)
    {
        var app = Application.Current!;
        app.RequestedThemeVariant = app.ActualThemeVariant == ThemeVariant.Dark
            ? ThemeVariant.Light : ThemeVariant.Dark;
    }
}
