using Avalonia.Controls;

namespace Orbit.Desktop;

public partial class McdrWindow : Window
{
    public McdrWindow()
    {
        InitializeComponent();
        Closing += (_, e) => e.Cancel = DataContext is Dashboard { Editing: true };
    }
}
