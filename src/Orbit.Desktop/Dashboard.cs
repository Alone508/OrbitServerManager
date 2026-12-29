using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Client;
using Orbit.Contracts;

namespace Orbit.Desktop;

public record Card(InstanceView State)
{
    public string Name => State.Name;
    public override string ToString() => $"{Name} · {Mode} · {Game}";
    public bool Managed => State.Mode == "Mcdr";
    public string Mode => Managed ? "MCDR 托管" : "Java 直启";
    public bool Running => State.Game == "Running";
    public bool CanStart => (State.Game is "Off" or "Failed") && (State.Wrapper is "Off" or "Running" or "Failed");
    public bool Active => State.Wrapper != "Stopping" &&
        (State.Pid != null || Running || State.Wrapper == "Running");
    public bool Offline => !Active && CanStart;
    public string Game => Status(State.Game);
    public string Wrapper => Managed ? Status(State.Wrapper) : "不适用";
    public string Process => State.Pid is int pid ? $"PID {pid}   ·   #{State.Generation}" : "—";

    private static string Status(string phase) => phase switch
    {
        "Running" => "运行中", "Failed" => "异常退出", "Off" => "已停止",
        "Starting" => "启动中", "Stopping" => "停止中", _ => "待核验"
    };
}

public partial class Dashboard : ObservableObject, IDisposable
{
    private readonly AgentClient client;
    public Dashboard() : this(new AgentClient(Protocol.PipeName)) { }
    public Dashboard(AgentClient client) => this.client = client;
    private readonly CancellationTokenSource lifetime = new();
    public ObservableCollection<Card> Items { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Selected))]
    private int index = -1;
    [ObservableProperty] private string connection = "正在连接 Orbit Agent";
    [ObservableProperty] private bool ready;
    public Card? Selected => Items.ElementAtOrDefault(Index);

    [ObservableProperty] private bool importing;
    [ObservableProperty] private bool hasItems;
    [ObservableProperty] private string input = "";
    [ObservableProperty] private string message = "正在等待本机 Agent";
    [ObservableProperty] private bool follow = true;
    public ObservableCollection<string> Output { get; } = [];
    public event Action? ScrollRequested;

    private string? pendingSelection;
    private readonly List<string> history = [];
    private int historyIndex;

    private string draft = "";
    public void History(int delta)
    {
        if (historyIndex == history.Count) draft = Input;
        historyIndex = Math.Clamp(historyIndex + delta, 0, history.Count);
        Input = historyIndex == history.Count ? draft : history[historyIndex];
    }

    private void Apply(Response snapshot)
    {
        var selected = pendingSelection ?? Selected?.State.Id;
        if (snapshot.Instances.Length == 0 && !Ready) Importing = true;
        HasItems = snapshot.Instances.Length > 0;
        for (int i = 0; i < snapshot.Instances.Length; i++)
        {
            var card = new Card(snapshot.Instances[i]);
            if (i >= Items.Count) Items.Add(card);
            else if (Items[i] != card) Items[i] = card;
        }
        while (Items.Count > snapshot.Instances.Length) Items.RemoveAt(Items.Count - 1);
        var match = Array.FindIndex(snapshot.Instances, x => x.Id == selected);
        if (match >= 0) pendingSelection = null;
        Index = !HasItems ? -1 : Math.Max(0, match);
        OnPropertyChanged(nameof(Selected));
        if (!Ready) Note("已同步本机实例");
        Connection = "●  本机已连接";
        Ready = true;
    }

    public async Task ConnectAsync()
    {
        var logs = ReadConsoleAsync(lifetime.Token);
        await WatchAsync();
        await logs;
    }

    private async Task WatchAsync()
    {
        var token = lifetime.Token;
        bool attemptedLaunch = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await foreach (var snapshot in client.WatchAsync(token)) Apply(snapshot);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
                or InvalidDataException or System.Text.Json.JsonException)
            {
                Ready = false;
                Connection = "连接中断 · 自动重连中";
                if (!attemptedLaunch && ex is TimeoutException)
                {
                    attemptedLaunch = true;
                    TryLaunchAgent();
                }
                try { await Task.Delay(1500, token); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private void TryLaunchAgent()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Agent", "Orbit.Agent.exe");
        if (!File.Exists(path))
        {
            Note("请先启动 Orbit Agent，正在等待连接。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(path)!
            })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception) { Note("无法启动 Orbit Agent，请检查安装目录。"); }
    }

    private long selectionVersion;
    partial void OnIndexChanged(int value)
    {
        selectionVersion++;
        Output.Clear();
        Input = "";
        draft = "";
        history.Clear();
        historyIndex = 0;
    }

    partial void OnFollowChanged(bool value)
    {
        if (value) ScrollRequested?.Invoke();
    }

    private async Task ReadConsoleAsync(CancellationToken token)
    {
        string? active = null;
        long cursor = 0, selection = -1;
        bool catchingUp = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(catchingUp ? 15 : 250, token);
                catchingUp = false;
                var id = Selected?.State.Id;
                if (active != id || selection != selectionVersion)
                {
                    selection = selectionVersion;
                    active = id;
                    Output.Clear();
                    cursor = 0;
                }
                if (!Ready || id == null || Importing) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                var response = await client.SendAsync(new Request("Logs", id, Cursor: cursor), timeout.Token);
                if (selection != selectionVersion || Selected?.State.Id != id || response.Logs is not { Length: > 0 } logs) continue;
                catchingUp = logs.Length == 40;
                if (logs[0].Sequence != cursor + 1) Output.Add("··· 较早输出已过期 ···");
                foreach (var line in logs)
                {
                    Output.Add(line.Source switch
                    {
                        "stdout" or "MCDR" => line.Text,
                        _ => $"[{line.Source}] {line.Text}"
                    });
                    cursor = line.Sequence;
                }
                while (Output.Count > 1000) Output.RemoveAt(0);
                if (Follow) ScrollRequested?.Invoke();
            }
            catch (Exception ex) when (IsTransportError(ex)) { /* Retry reads only. */ }
        }
    }

    private static bool IsTransportError(Exception ex) =>
        ex is IOException or TimeoutException or OperationCanceledException or InvalidDataException
            or UnauthorizedAccessException or System.Text.Json.JsonException;

    private async Task<Response> CallAsync(Request request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await client.SendAsync(request, timeout.Token); }
        catch (Exception ex) when (IsTransportError(ex))
        { return new(0, [], "连接中断或超时，请核对实例状态。"); }
    }

    [RelayCommand]
    private async Task SendAsync(string operation)
    {
        if (!Ready || Selected is not { } card) return;
        var text = operation == "Console" ? Input : null;
        var result = await CallAsync(new Request(operation, card.State.Id, Guid.NewGuid(), Text: text));
        if (result.Error != null) Note(result.Error);
        else if (text != null && Selected?.State.Id == card.State.Id)
        {
            if (Input == text) Input = "";
            history.Add(text);
            if (history.Count > 100) history.RemoveAt(0);
            historyIndex = history.Count;
            Note("已发送到标准输入");
        }
        else Note("已提交操作，请以进程状态和输出为准。");
    }

    [ObservableProperty] private string root = "";
    [ObservableProperty] private string jar = "";
    [ObservableProperty] private string java = "";
    [ObservableProperty] private string python = "";
    [ObservableProperty] private string config = "config.yml";
    [ObservableProperty] private string permission = "permission.yml";
    [ObservableProperty] private bool gbk;
    [ObservableProperty] private string preview = "";
    [ObservableProperty] private bool reviewed;
    [ObservableProperty] private bool scanned;
    private string? ticket;
    private ImportForm? inspected;
    private ImportForm Form => new(Root, Jar, Java, Python, Config, Permission, Gbk ? "gbk" : "utf-8");

    [RelayCommand]
    private async Task ScanAsync()
    {
        Reviewed = Scanned = false;
        Preview = "正在检查目录和解释器…";
        inspected = Form;
        var response = await CallAsync(new Request("Preview", Import: inspected));
        Preview = response.Error ?? response.Preview ?? "";
        ticket = response.Ticket;
        Scanned = ticket != null;
    }

    [RelayCommand]
    private async Task RegisterAsync()
    {
        if (!Reviewed || ticket == null) return;
        if (Form != inspected) { Preview = "输入已更改，请重新扫描"; Scanned = false; return; }
        var result = await CallAsync(new Request("Import", RequestId: Guid.NewGuid(), Text: ticket));
        ticket = null;
        Reviewed = Scanned = false;
        if (result.Error != null) { Preview = result.Error; return; }
        pendingSelection = result.Ticket;
        var item = Items.FirstOrDefault(x => x.State.Id == pendingSelection);
        if (item != null) { Index = Items.IndexOf(item); pendingSelection = null; }
        Importing = false;
        Preview = "";
        Note("已原地注册，尚未启动。");
    }

    private void Note(string line) => Message = line;

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
