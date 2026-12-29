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
    public bool Managed => State.Mode == "Mcdr";
    public string Mode => Managed ? "Fabric   /   MCDR" : "Vanilla   /   直接运行";
    public bool Running => State.Game == "Running";
    public bool CanStart => !Running;
    public bool Active => State.Game != "Off" || State.Wrapper != "Off";
    public bool Offline => !Active;
    public string Game => State.Game switch
    {
        "Running" => "运行中", "Failed" => "异常退出", "Off" => "已停止", _ => "未知"
    };
    public string Wrapper => !Managed ? "不适用" : State.Wrapper == "Running" ? "运行中" : "已停止";
    public long Generation => State.Generation;
}

public partial class Dashboard : ObservableObject, IDisposable
{
    private readonly AgentClient client;
    public Dashboard() : this(new AgentClient(Protocol.PipeName)) { }
    public Dashboard(AgentClient client) => this.client = client;
    private readonly CancellationTokenSource lifetime = new();
    public ObservableCollection<Card> Items { get; } = [];
    public ObservableCollection<string> Activity { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Selected))]
    private int index = -1;
    [ObservableProperty] private string connection = "正在连接 Orbit Agent";
    [ObservableProperty] private bool ready;
    public Card? Selected => Items.ElementAtOrDefault(Index);

    public async Task ConnectAsync()
    {
        var token = lifetime.Token;
        bool attemptedLaunch = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await foreach (var snapshot in client.WatchAsync(token))
                {
                    if (!Ready) Note("已同步本机模拟状态");
                    var selected = Index;
                    for (int i = 0; i < snapshot.Instances.Length; i++)
                    {
                        var card = new Card(snapshot.Instances[i]);
                        if (i >= Items.Count) Items.Add(card);
                        else if (Items[i] != card)
                        {
                            Note($"{card.Name}   ·   游戏服 {card.Game}   ·   MCDR {card.Wrapper}   ·   #{card.Generation}");
                            Items[i] = card;
                        }
                    }
                    Index = selected >= 0 && selected < Items.Count ? selected : 0;
                    OnPropertyChanged(nameof(Selected));
                    Connection = $"●  本机已连接   /   {snapshot.Revision}";
                    Ready = true;
                }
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

    [RelayCommand]
    private async Task SendAsync(string operation)
    {
        if (!Ready || Selected is not { } card) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var result = await client.SendAsync(new Request(operation, card.State.Id, Guid.NewGuid()), timeout.Token);
            if (result.Error != null) Note($"操作未执行 · {result.Error}");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
            or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Note("操作结果待确认，请检查连接和实例状态。");
        }
    }

    private void Note(string line)
    {
        Activity.Insert(0, $"{DateTime.Now:HH:mm:ss}     {line}");
        if (Activity.Count > 6) Activity.RemoveAt(6);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
