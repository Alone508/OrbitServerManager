using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Agent;
using Orbit.Application;
using Orbit.Client;
using Orbit.Contracts;
using Orbit.Core;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Orbit.Platform;
using System.Diagnostics;
using Xunit;

namespace Orbit.Tests;

public sealed class LocalServerTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("Orbit 本地 ");
    private readonly LocalPlatform platform = new();
    private readonly WrapperPlans wrapper = new();
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
    private CancellationToken Token => timeout.Token;
    private ImportService Imports => new(wrapper, platform, platform);
    private string Root => temp.FullName;
    public void Dispose()
    {
        timeout.Dispose();
        temp.Delete(true);
    }

    private async Task<LocalApi> Node()
    {
        var node = new LocalApi(Imports, new GamePlans(), wrapper,
            new ServerRegistry(Path.Combine(Root, "registry.db")), platform, Root);
        await node.InitializeAsync(Token);
        return node;
    }

    [Fact]
    public void ReadOnlyScanRejectsAmbiguousAndEscapingPaths()
    {
        File.WriteAllText(Path.Combine(Root, "a.jar"), "");
        File.WriteAllText(Path.Combine(Root, "b.jar"), "");
        Assert.Throws<InvalidDataException>(() => Imports.Inspect(new(Root)));
        Assert.Throws<InvalidDataException>(() => Imports.Inspect(new(Root, "../other.jar")));
        var valid = Imports.Inspect(new(Root, "b.jar"));
        Assert.Contains("EULA", Imports.Check(valid));
        Assert.Equal(2, Directory.GetFiles(Root).Length);
        File.WriteAllText(Path.Combine(Root, "permission.yml"), "");
        var cfg = Path.Combine(Root, "config.yml");
        File.WriteAllText(cfg, "working_directory: ..\nstart_command: run.bat");
        Assert.Throws<InvalidDataException>(() => Imports.Inspect(new(Root)));
        File.WriteAllText(cfg, "disable_console_thread: true");
        Assert.Throws<InvalidDataException>(() => Imports.Inspect(new(Root)));
        File.WriteAllText(cfg, "working_directory: .\nstart_command: run.bat\nhandler: custom");
        var profile = Imports.Inspect(new(Root));
        Assert.Equal("custom", profile.Handler);
        File.AppendAllText(cfg, "\n# changed");
        Assert.Throws<InvalidDataException>(() => wrapper.Start(profile, false, Root));
        Assert.False(File.Exists(Path.Combine(Root, "instance.json")));
    }

    [Theory]
    [InlineData("NOTE: Picked up JDK_JAVA_OPTIONS: -Xmx1G", "java version \"21.0.3\" 2024-04-16 LTS")]
    [InlineData("Picked up JAVA_TOOL_OPTIONS: -Dapp.version=test", "openjdk version \"17.0.10\" 2024-01-16")]
    public void JavaVersionIgnoresOptionBanners(string notice, string version)
    {
        Assert.Equal(version, LocalPlatform.ParseJavaVersion($"{notice}\r\n{version}\r\nVM details"));
        Assert.Throws<InvalidDataException>(() => LocalPlatform.ParseJavaVersion(notice));
    }

    [Fact]
    public void PlayerChatDoesNotSignalReadiness()
    {
        Assert.False(new GamePlans().Ready("[12:00:00] [Server thread/INFO]: <Eve> Done (1s)!"));
        Assert.Equal(Signal.None, wrapper.Parse("[Server] [12:00:00] [Server thread/INFO]: <Eve> Server stopped"));
        Assert.Equal(Signal.Spawned, wrapper.Parse("[MCDR] [12:00:00] [MainThread/INFO]: 服务端正在以 PID 100 运行中"));
    }

    [Theory]
    [InlineData("[19:24:54] [Server thread/INFO]: Done (4.745s)! For help, type \"help\"", true)]
    [InlineData("[19:24:35 INFO]: Done (20.263s)! For help, type \"help\"", true)]
    [InlineData("[Server] [19:25:37 INFO]: Done (17.402s)! For help, type \"help\"", true)]
    [InlineData("[Server] [19:25:37 INFO]: <Player> Done (1s)!", false)]
    [InlineData("[19:25:37 INFO]: [Plugin] Done (1s)!", false)]
    public void ReadinessMatchesOnlyServerOutput(string line, bool expected) =>
        Assert.Equal(expected, new GamePlans().Ready(line));

    [Fact]
    public void DetectsWindowsPortReservedBeforeListen()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var socket = new System.Net.Sockets.TcpClient(System.Net.Sockets.AddressFamily.InterNetwork);
        socket.ExclusiveAddressUse = true;
        socket.Client.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        Assert.True(platform.PortBusy(((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port));
    }

    private sealed class BrokenInput(bool ready = true) : ILocalPlatform, IChild
    {
        public int Id => 42;
        private int starts;
        public int Starts => starts;
        public TaskCompletionSource<int> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Completion => Exit.Task;
        public bool PortBusy(int port) => false;
        public IChild Start(Launch launch, Action<string, bool> output)
        {
            Interlocked.Increment(ref starts);
            for (int i = 0; i < 200; i++) output(new string('x', 4096), false);
            if (ready) output("[Server thread/INFO]: Done (1.0s)!", false);
            return this;
        }
        public Task WriteAsync(string input, CancellationToken token) => throw new IOException();
        public void Dispose() { }
    }

    [Fact]
    public async Task FailedRestartWriteCannotTriggerDelayedRelaunch()
    {
        File.WriteAllText(Path.Combine(Root, "fixture.jar"), "");
        File.WriteAllText(Path.Combine(Root, "eula.txt"), "eula=true");
        var child = new BrokenInput();
        var imports = new ImportService(wrapper, platform, child);
        var profile = imports.Inspect(new(Root)) with { Id = "fixture" };
        var registry = new ServerRegistry(Path.Combine(Root, "test.db"));
        await registry.ReadAsync(Token);
        var session = new LiveSession(profile, false, Root, imports, new GamePlans(), wrapper,
            registry, child, () => { });
        await session.ExecuteAsync("Start", null, Token);
        Assert.Equal("Running", session.State.Game);
        Assert.True(session.Logs(0)[0].Sequence > 70);
        await Assert.ThrowsAsync<IOException>(() => session.ExecuteAsync("RestartGame", null, Token));
        Assert.Equal("Unknown", session.State.Game);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteAsync("Start", null, Token));
        child.Exit.SetResult(0);
        await session.ExitCleanup.WaitAsync(Token);
        Assert.Equal(1, child.Starts);
        Assert.Null(session.State.Pid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrapperLossWithoutChildExitEvidenceLocksInstance(bool ready)
    {
        var folder = temp.CreateSubdirectory("server");
        File.WriteAllText(Path.Combine(folder.FullName, "eula.txt"), "eula=true");
        File.WriteAllText(Path.Combine(Root, "config.yml"), "start_command: [java, -jar, fixture.jar]");
        File.WriteAllText(Path.Combine(Root, "permission.yml"), "");
        var child = new BrokenInput(ready);
        var imports = new ImportService(wrapper, platform, child);
        var profile = imports.Inspect(new(Root)) with { Id = "managed" };
        var registry = new ServerRegistry(Path.Combine(Root, "registry.db"));
        await registry.ReadAsync(Token);
        var session = new LiveSession(profile, false, Path.Combine(Root, "scratch"), imports,
            new GamePlans(), wrapper, registry, child, () => { });
        await session.ExecuteAsync("Start", null, Token);
        child.Exit.SetResult(9);
        await session.ExitCleanup.WaitAsync(Token);
        Assert.Equal("Unknown", session.State.Game);
        Assert.Equal("Failed", session.State.Wrapper);
        Assert.True(Assert.Single(await registry.ReadAsync(Token)).Interrupted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteAsync("Start", null, Token));
        Assert.Equal(1, child.Starts);
    }

    [Fact]
    public async Task ConcurrentSessionsPublishOrderedSnapshotsAndDeduplicateStarts()
    {
        var registry = new ServerRegistry(Path.Combine(Root, "registry.db"));
        await registry.ReadAsync(Token);
        var child = new BrokenInput();
        var imports = new ImportService(wrapper, platform, child);
        var node = new LocalApi(imports, new GamePlans(), wrapper, registry, child, Root);
        for (int i = 0; i < 8; i++)
        {
            var dir = temp.CreateSubdirectory($"instance {i}").FullName;
            File.WriteAllText(Path.Combine(dir, "eula.txt"), "eula=true");
            File.WriteAllText(Path.Combine(dir, "fixture.jar"), "");
            File.WriteAllText(Path.Combine(dir, "server.properties"), $"server-port={28000 + i}");
            await registry.SaveAsync(imports.Inspect(new(dir)) with { Id = i.ToString() }, false, Token);
        }
        await node.InitializeAsync(Token);
        var revisions = new System.Collections.Concurrent.ConcurrentQueue<long>();
        node.Changed += r => revisions.Enqueue(r.Revision);
        var requests = Enumerable.Range(0, 8).Select(i => new Request("Start", i.ToString(), Guid.NewGuid())).ToArray();
        var responses = await Task.WhenAll(requests.Concat(requests).Select(r => node.HandleAsync(r, Token)));
        Assert.All(responses, r => Assert.Null(r.Error));
        Assert.All((await node.ReadAsync(Token)).Instances, x => Assert.Equal("Running", x.Game));
        Assert.Equal(8, child.Starts);
        child.Exit.SetResult(4);
        await node.WaitForExitCleanupAsync().WaitAsync(Token);
        Assert.All((await node.ReadAsync(Token)).Instances, x => Assert.Equal("Failed", x.Game));
        Assert.Equal(Enumerable.Range(1, revisions.Count).Select(i => (long)i), revisions);
    }

    private async Task RunTool(string file, string folder, params string[] args)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var tool = Process.Start(start)!;
        await tool.WaitForExitAsync(Token);
        Assert.Equal(0, tool.ExitCode);
    }

    [Fact, Trait("Category", "Runtime")]
    public Task DirectJarLifecycle() => RealPipeAndChildProcess(false);

    public sealed class McdrFactAttribute : FactAttribute
    {
        public McdrFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORBIT_TEST_PYTHON")))
                Skip = "Set ORBIT_TEST_PYTHON to the Python executable in an isolated MCDR venv";
        }
    }

    [McdrFact, Trait("Category", "Runtime")]
    public Task ManagedJarLifecycle() => RealPipeAndChildProcess(true);

    private async Task RealPipeAndChildProcess(bool managed)
    {
        var python = Environment.GetEnvironmentVariable("ORBIT_TEST_PYTHON") ?? "";
        var root = Directory.CreateDirectory(Path.Combine(Root, "已有 服务器")).FullName;
        var folder = managed ? Directory.CreateDirectory(Path.Combine(root, "后端 game")).FullName : root;
        var config = Path.Combine(root, "config.yml");
        if (managed)
        {
            Assert.True(File.Exists(python), "Set ORBIT_TEST_PYTHON to an isolated MCDR interpreter");
            await RunTool(python, root, "-m", "mcdreforged", "init");
            File.WriteAllText(config, """
                language: en_us
                working_directory: 后端 game
                start_command: [java, -Dfile.encoding=UTF-8, -Dstdout.encoding=UTF-8, -Dstderr.encoding=UTF-8, -jar, fixture.jar]
                handler: vanilla_handler
                check_update: false
                telemetry: false
                advanced_console: true
                """);
        }
        var original = managed ? File.ReadAllText(config) : "";
        // Generated fixture only. No Minecraft software or existing world is used.
        File.WriteAllText(Path.Combine(folder, "eula.txt"), "eula=true");
        // A fixed high port can be reserved by Windows even without a visible listener.
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        File.WriteAllText(Path.Combine(folder, "server.properties"), $"server-port={port}");
        File.WriteAllText(Path.Combine(folder, "Fixture.java"), """
            import java.io.*;
            public class Fixture {
                public static void main(String[] args) throws Exception {
                    if (new File("bootstrap-failure").exists()) {
                        System.out.println("[12:00:00] [Server thread/WARN]: **** FAILED TO BIND TO PORT!");
                        return;
                    }
                    System.out.println("[12:00:00] [Server thread/INFO]: Done (1.01s)! For help, type \"help\"");
                    BufferedReader r = new BufferedReader(new InputStreamReader(System.in));
                    String s;
                    while ((s=r.readLine())!=null && !s.equals("stop")) {
                        if (s.equals("crash")) System.exit(4);
                        System.out.println("echo:" + s);
                        System.err.println("err:" + s);
                    }
                }
            }
            """);
        await RunTool("javac", folder, "Fixture.java");
        await RunTool("jar", folder, "--create", "--file", "fixture.jar", "--main-class", "Fixture", "Fixture.class");

        var api = await Node();
        var pipe = $"orbit-live-{Guid.NewGuid():N}";
        using var worker = new PipeWorker(pipe, api, NullLogger<PipeWorker>.Instance);
        await worker.StartAsync(Token);
        var client = new AgentClient(pipe);
        var preview = await client.SendAsync(new Request("Preview", Import: new(root, Python: python)), Token);
        Assert.Null(preview.Error);
        var reg = await client.SendAsync(new Request("Import", RequestId: Guid.NewGuid(), Text: preview.Ticket), Token);
        Assert.Null(reg.Error);
        var id = Assert.Single(reg.Instances).Id;
        Assert.NotNull((await client.SendAsync(new Request("Import", RequestId: Guid.NewGuid(), Text: preview.Ticket), Token)).Error);
        Assert.Single((await (await Node()).ReadAsync(Token)).Instances);

        async Task<Response> Send(string op, string? text = null) =>
            await client.SendAsync(new Request(op, id, Guid.NewGuid(), Text: text), Token);
        async Task<LogEntry[]> ReadLogs()
        {
            var list = new List<LogEntry>();
            while (true)
            {
                var chunk = (await client.SendAsync(new Request("Logs", id, Cursor: list.LastOrDefault()?.Sequence ?? 0), Token)).Logs!;
                list.AddRange(chunk);
                if (chunk.Length < 40) return list.ToArray();
            }
        }
        async Task Wait(Func<InstanceView,bool> predicate)
        {
            for (int i = 0; i < 100; i++)
            {
                if (predicate((await api.ReadAsync(Token)).Instances.Single())) return;
                await Task.Delay(100, Token);
            }
            Assert.Fail($"{(await api.ReadAsync(Token)).Instances.Single()}\n" +
                string.Join("\n", (await ReadLogs()).Select(x => x.Text).TakeLast(15)));
        }
        try
        {
            if (managed)
            {
                Assert.Null((await Send("StartWrapper")).Error);
                await Wait(x => x.Wrapper == "Running" && x.Game == "Off");
            }
            var start = new Request("Start", id, Guid.NewGuid());
            Assert.Null((await client.SendAsync(start, Token)).Error);
            Assert.Null((await client.SendAsync(start, Token)).Error);
            await Wait(x => x.Game == "Running");
            var endpoint = pipe + "-gateway";
            var before = await api.ReadAsync(Token);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
                var relay = SessionGateway.RelayAsync(endpoint, pipe, lifetime.Token);
                try
                {
                    var attached = new AgentClient(endpoint);
                    await using var stream = attached.WatchAsync(Token).GetAsyncEnumerator();
                    Assert.True(await stream.MoveNextAsync());
                    Assert.Equal(before.AgentId, stream.Current.AgentId);
                    Assert.Equal(before.Instances.Single().Pid, stream.Current.Instances.Single().Pid);
                    Assert.Equal(1, stream.Current.Instances.Single().Generation);
                    Assert.Null((await attached.SendAsync(start, Token)).Error);
                    Assert.Null((await attached.SendAsync(new Request("Console", id, Guid.NewGuid(),
                        Text: $"say attached-{attempt}"), Token)).Error);
                }
                finally
                {
                    lifetime.Cancel();
                    try { await relay; } catch (OperationCanceledException) { }
                }
            }
            Assert.NotNull((await Send("Console", "say hi\nstop")).Error);
            Assert.Null((await Send("Console", "say 测试")).Error);
            for (int i = 0; i < 40; i++)
            {
                if ((await ReadLogs())
                    .Any(x => x.Text.Contains("echo:say 测试"))) break;
                await Task.Delay(50, Token);
            }
            var logs = (await ReadLogs());
            Assert.Contains(logs, x => x.Text.Contains("echo:say attached-0"));
            Assert.Contains(logs, x => x.Text.Contains("echo:say attached-1"));
            Assert.True(logs.Any(x => x.Text.Contains("echo:say 测试")), string.Join("\n", logs.TakeLast(8)));
            Assert.Null((await Send("RestartGame")).Error);
            await Wait(x => x.Game == "Running" && x.Generation == 2);
            if (managed)
            {
                Assert.Null((await Send("Console", "crash")).Error);
                await Wait(x => x.Game == "Failed" && x.Pid == null);
                Assert.Null((await Send("Start")).Error);
                await Wait(x => x.Game == "Running" && x.Generation == 3);
                Assert.Null((await Send("RestartInstance")).Error);
                await Wait(x => x.Game == "Running" && x.Generation == 4);
                Assert.Null((await Send("StopGame")).Error);
                await Wait(x => x.Game == "Off" && x.Wrapper == "Running");
            }
            else
            {
                await Send("Console", "crash");
                await Wait(x => x.Game == "Failed" && x.Pid == null);
                Assert.Null((await Send("Start")).Error);
                await Wait(x => x.Game == "Running");
            }
            Assert.Null((await Send("Shutdown")).Error);
            await Wait(x => x.Pid == null && x.Game == "Off");
            if (managed) Assert.Equal(original, File.ReadAllText(config));
            File.WriteAllText(Path.Combine(folder, "bootstrap-failure"), "");
            Assert.Null((await Send("Start")).Error);
            await Wait(x => x.Pid == null && x.Game == "Failed");
            await api.WaitForExitCleanupAsync();
            var restored = await Node();
            var again = await restored.HandleAsync(new("Preview", Import: new(root, Python: python)), Token);
            Assert.Null(again.Error);
            Assert.Contains("已注册目录", again.Preview);
            Assert.Null((await restored.HandleAsync(new("Import", RequestId: Guid.NewGuid(), Text: again.Ticket), Token)).Error);
            Assert.Single((await restored.ReadAsync(Token)).Instances);
            File.WriteAllText(Path.Combine(folder, "server.properties"), $"server-port={(port == 65535 ? port - 1 : port + 1)}");
            Assert.Contains("配置已变更", (await restored.HandleAsync(new("Start", id, Guid.NewGuid()), Token)).Error);
            if (managed)
            {
                var store = new ServerRegistry(Path.Combine(Root, "registry.db"));
                var saved = Assert.Single(await store.ReadAsync(Token)).Profile;
                Assert.Equal("", saved.Entry);
                await store.SaveAsync(saved, true, Token);
                var interrupted = await Node();
                Assert.Equal("Unknown", (await interrupted.ReadAsync(Token)).Instances.Single().Game);
                Assert.Contains("归属未知", (await interrupted.HandleAsync(new("Start", id, Guid.NewGuid()), Token)).Error);
            }
        }
        finally
        {
            if ((await api.ReadAsync(default)).Instances.Single().Pid is int pid)
            {
                using var process = Process.GetProcessById(pid);
                try { await Send("Shutdown"); } catch (Exception) when (Token.IsCancellationRequested) { }
                if (!process.WaitForExit(5000)) process.Kill(true);
                await process.WaitForExitAsync();
            }
            await worker.StopAsync(default);
            await api.WaitForExitCleanupAsync();
        }
    }
}
