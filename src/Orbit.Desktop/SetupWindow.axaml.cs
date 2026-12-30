using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Orbit.Desktop;

public partial class SetupWindow : Window
{
    public SetupWindow()
    {
        InitializeComponent();
        Closing += (_, e) => e.Cancel = DataContext is Dashboard { Installing: true };
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择新目录的父文件夹" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path && DataContext is Dashboard model)
            model.Target = Path.Combine(path, model.OnlyJava ? "Temurin" : "Minecraft Server");
    }
}
