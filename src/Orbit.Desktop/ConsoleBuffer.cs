using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Contracts;

namespace Orbit.Desktop;

public sealed record ConsoleRow(string Source, string Text)
{
    public bool Warning => Source == "stderr" || Text.Contains("/ERROR]", StringComparison.OrdinalIgnoreCase)
        || Text.Contains("/WARN]", StringComparison.OrdinalIgnoreCase)
        || Text.Contains(" WARN]", StringComparison.OrdinalIgnoreCase)
        || Text.Contains(" ERROR]", StringComparison.OrdinalIgnoreCase);
    public string Color => Source == "Orbit" ? "#82DCD1" : Warning ? "#FFC480" : "#D6E4FF";
    public string Display => Source is "stdout" or "MCDR" ? Text : $"[{Source}] {Text}";
}

public partial class ConsoleBuffer : ObservableObject
{
    private readonly Queue<ConsoleRow> recent = [];
    private int chars;
    public AvaloniaList<ConsoleRow> Visible { get; } = [];
    [ObservableProperty] private string query = "";
    [ObservableProperty] private int filter;
    public event Action? Updated;

    private bool Matches(ConsoleRow row) =>
        (Filter switch { 1 => row.Warning, 2 => row.Source == "MCDR", 3 => row.Source == "Orbit", _ => true })
        && (string.IsNullOrEmpty(Query) || row.Display.Contains(Query, StringComparison.OrdinalIgnoreCase));

    partial void OnQueryChanged(string value) => Refresh();
    partial void OnFilterChanged(int value) => Refresh();

    private void Refresh()
    {
        Visible.Clear();
        Visible.AddRange(recent.Where(Matches));
        Updated?.Invoke();
    }

    [RelayCommand]
    public void Clear()
    {
        recent.Clear();
        chars = 0;
        Visible.Clear();
    }

    public void Append(LogEntry[] entries, bool gap)
    {
        var batch = new List<ConsoleRow>(entries.Length + 1);
        if (gap) batch.Add(new("Orbit", "较早输出已过期，以下日志可能不完整"));
        foreach (var entry in entries) batch.Add(new(entry.Source, entry.Text));
        foreach (var row in batch)
        {
            recent.Enqueue(row);
            chars += row.Text.Length;
        }
        // A protocol batch is at most 40 × 4096 characters and always fits on its own.
        int removed = 0;
        while (recent.Count > 1000 || chars > 512 * 1024)
        {
            var row = recent.Dequeue();
            chars -= row.Text.Length;
            if (Matches(row)) removed++;
        }
        if (removed > 0) Visible.RemoveRange(0, removed);
        int before = Visible.Count;
        if (Filter == 0 && string.IsNullOrEmpty(Query)) Visible.AddRange(batch);
        else Visible.AddRange(batch.Where(Matches));
        if (before != Visible.Count) Updated?.Invoke();
    }
}
