using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Orbit.Desktop;
using Orbit.Agent;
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
            var window = new MainWindow { DataContext = model };
            window.Show();
            try
            {
                var stop = window.GetVisualDescendants().OfType<Button>()
                    .Single(x => x.Content as string == "仅停游戏服");
                Assert.False(stop.IsEffectivelyVisible);
                window.GetVisualDescendants().OfType<ListBox>().Single().SelectedIndex = 1;
                Assert.Equal("Managed", model.Selected?.Name);
                Assert.True(stop.IsEffectivelyVisible);
                Assert.True(stop.IsEffectivelyEnabled);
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
        using var worker = new PipeWorker(name, simulator, NullLogger<PipeWorker>.Instance);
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
                    var list = window.GetVisualDescendants().OfType<ListBox>().Single();
                    Assert.Equal(0, list.SelectedIndex);
                    list.SelectedIndex = 1;
                    await model.SendCommand.ExecuteAsync("Start");
                    while (model.Items[1].Generation == 0) await Task.Delay(20, limit.Token);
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
}
