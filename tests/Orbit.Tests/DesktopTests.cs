using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Orbit.Desktop;
using Orbit.Contracts;
using Orbit.Agent;
using Orbit.Core;
using Orbit.Platform;
using Orbit.Application;
using Orbit.Client;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Orbit.Tests;

public class DesktopTests
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

    [Fact]
    public async Task SetupAndManagementWindowsRenderAtMinimumSize()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            using var model = new Dashboard();
            model.Items.Add(new(new("test", "Managed", "Mcdr", "Off", "Off", 0)));
            model.Index = 0;
            foreach (var window in new Window[] { new SetupWindow(), new McdrWindow() })
            {
                window.DataContext = model;
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.Show();
                try
                {
                    window.UpdateLayout();
                    Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
                    model.EngineIndex = 4;
                    Assert.True(model.OnlyJava);
                    model.EngineIndex = 1;
                    Assert.Equal("bukkit_handler", model.HandlerName);
                }
                finally { window.Close(); }
            }
        }, default);
    }

    [Fact]
    public async Task DashboardSwitchesBetweenDirectAndManagedControls()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch(() =>
        {
            using var model = new Dashboard();
            model.Items.Add(new(new("direct", "Direct", "Direct", "Off", "Off", 0)));
            model.Items.Add(new(new("mcdr", "Managed", "Mcdr", "Running", "Running", 1)));
            model.Index = 0;
            model.Ready = true;
            var window = new MainWindow { DataContext = model, Width = 860, Height = 600 };
            window.Show();
            try
            {
                var stop = window.GetVisualDescendants().OfType<Button>()
                    .Single(x => x.Content as string == "仅停游戏服");
                Assert.False(stop.IsEffectivelyVisible);
                window.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "Instances").SelectedIndex = 1;
                Assert.Equal("Managed", model.Selected?.Name);
                Assert.True(stop.IsEffectivelyVisible);
                Assert.True(stop.IsEffectivelyEnabled);
                for (int batch = 0; batch < 30; batch++)
                {
                    model.Console.Append(Enumerable.Range(batch * 40, 40)
                        .Select(i => new LogEntry(i, "stdout", $"测试 {i}")).ToArray(), false);
                    window.UpdateLayout();
                }
                model.Console.Query = "测试 1199";
                Assert.Single(model.Console.Visible);
                window.UpdateLayout();
                Assert.True(window.GetVisualDescendants().OfType<ListBox>()
                    .Single(x => x.Name == "ConsoleLines").Bounds.Height > 80);
            }
            finally { window.Close(); }
        }, default);
    }

    [Fact]
    public async Task EmptyDashboardConnectsAndControlsMcdrWithoutLosingSelection()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var folder = Directory.CreateTempSubdirectory("Orbit UI ");
        var simulator = new Simulator(new SimulationStore(Path.Combine(folder.FullName, "simulation.db")),
            [new DirectSimulator(), new McdrSimulator()]);
        var name = $"orbit-ui-{Guid.NewGuid():N}";
        using var worker = new PipeWorker(name, new SimulationApi(simulator), NullLogger<PipeWorker>.Instance);
        await worker.StartAsync(limit.Token);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
            await session.Dispatch(async () =>
            {
                var model = new Dashboard(new AgentClient(name));
                var window = new MainWindow { DataContext = model };
                window.Show();
                var connection = model.ConnectAsync();
                try
                {
                    while (!model.Ready) await Task.Delay(20, limit.Token);
                    var list = window.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "Instances");
                    Assert.Equal(0, list.SelectedIndex);
                    list.SelectedIndex = 1;
                    await model.SendCommand.ExecuteAsync("Start");
                    while (model.Items[1].State.Generation == 0) await Task.Delay(20, limit.Token);
                    Assert.Equal(1, list.SelectedIndex);
                    Assert.True(model.Selected!.Running);
                    await model.SendCommand.ExecuteAsync("StopGame");
                    while (model.Items[1].Running) await Task.Delay(20, limit.Token);
                    Assert.Equal("运行中", model.Selected!.Wrapper);
                }
                finally
                {
                    window.Close();
                    model.Dispose();
                    await connection;
                }
                return true;
            }, limit.Token);
        }
        finally
        {
            await worker.StopAsync(default);
            folder.Delete(true);
        }
    }

    private sealed class LogApi(string text) : ILocalApi
    {
        private readonly Guid id = Guid.NewGuid();
        public int Reads;
        public event Action<Response>? Changed { add { } remove { } }
        public Task<Response> ReadAsync(CancellationToken token) => Task.FromResult(
            new Response(1, [new("same", "local", "Direct", "Off", "Off", 0)], AgentId: id));
        public Task<Response> HandleAsync(Request request, CancellationToken token)
        {
            Interlocked.Increment(ref Reads);
            return Task.FromResult(new Response(0, [], AgentId: id,
                Logs: request.Cursor == 0 ? [new(1, "stdout", text)] : []));
        }
    }

    [Fact]
    public async Task IdleConsoleSleepsAndReplaysFromNewAgentWithoutMixingLogs()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var name = $"orbit-reconnect-{Guid.NewGuid():N}";
        var api = new LogApi("first");
        using var first = new PipeWorker(name, api, NullLogger<PipeWorker>.Instance);
        using var second = new PipeWorker(name, new LogApi("second"), NullLogger<PipeWorker>.Instance);
        await first.StartAsync(limit.Token);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
            await session.Dispatch(async () =>
            {
                var model = new Dashboard(new AgentClient(name));
                var connection = model.ConnectAsync();
                try
                {
                    while (model.Console.Visible.Count == 0) await Task.Delay(20, limit.Token);
                    Assert.Equal("first", Assert.Single(model.Console.Visible).Text);
                    await Task.Delay(650, limit.Token);
                    Assert.Equal(1, api.Reads);
                    model.Minimized = true;
                    await first.StopAsync(limit.Token);
                    await second.StartAsync(limit.Token);
                    while (model.Console.Visible.Count != 0) await Task.Delay(20, limit.Token);
                    model.Minimized = false;
                    while (!model.Console.Visible.Any(x => x.Text == "second")) await Task.Delay(20, limit.Token);
                    Assert.Single(model.Console.Visible);
                }
                finally
                {
                    model.Dispose();
                    await connection;
                }
                return true;
            }, limit.Token);
        }
        finally
        {
            await first.StopAsync(default);
            await second.StopAsync(default);
        }
    }

    private sealed class TestProbe : IRuntimeProbe
    {
        public Task<RuntimeInfo> DetectAsync(string kind, string path, CancellationToken token)
            => Task.FromResult(new RuntimeInfo("fixture", "Java 21"));
    }

    [Fact]
    public async Task ImportRequiresMatchingPreviewAndConsent()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var folder = Directory.CreateTempSubdirectory("Orbit UI ");
        var root = folder.CreateSubdirectory("Existing server").FullName;
        File.WriteAllText(Path.Combine(root, "fixture.jar"), "");
        var platform = new LocalPlatform();
        var plans = new WrapperPlans();
        var node = new LocalApi(new ImportService(plans, new TestProbe(), platform), new GamePlans(), plans,
            new ServerRegistry(Path.Combine(folder.FullName, "test.db")), platform, folder.FullName);
        await node.InitializeAsync(limit.Token);
        var name = $"orbit-import-{Guid.NewGuid():N}";
        using var worker = new PipeWorker(name, node, NullLogger<PipeWorker>.Instance);
        await worker.StartAsync(limit.Token);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
            await session.Dispatch(async () =>
            {
                var model = new Dashboard(new AgentClient(name)) { Root = root };
                var window = new MainWindow { DataContext = model };
                window.Show();
                var connection = model.ConnectAsync();
                try
                {
                    while (!model.Ready) await Task.Delay(20, limit.Token);
                    Assert.True(model.Importing);
                    await model.ScanCommand.ExecuteAsync(null);
                    Assert.Contains("Java 21", model.Preview);
                    await model.RegisterCommand.ExecuteAsync(null);
                    Assert.Empty(model.Items);
                    model.Reviewed = true;
                    model.Jar = "fixture.jar";
                    await model.RegisterCommand.ExecuteAsync(null);
                    Assert.False(model.Scanned);
                    await model.ScanCommand.ExecuteAsync(null);
                    model.Reviewed = true;
                    await model.RegisterCommand.ExecuteAsync(null);
                    while (model.Selected == null) await Task.Delay(20, limit.Token);
                    Assert.False(model.Importing);
                    Assert.Equal(root, model.Selected.State.Directory);
                    await model.SendCommand.ExecuteAsync("Start");
                    Assert.Contains("EULA", model.Message);
                    Assert.Single(Directory.GetFiles(root));
                }
                finally
                {
                    window.Close();
                    model.Dispose();
                    await connection;
                }
                return true;
            }, limit.Token);
        }
        finally
        {
            await worker.StopAsync(default);
            folder.Delete(true);
        }
    }
}
