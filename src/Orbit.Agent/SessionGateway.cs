using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Extensions.Hosting;
using Orbit.Contracts;

namespace Orbit.Agent;

// One independent session host per local database retains process handles, logs and stdin.
// The public listener forwards bytes only and never retries a partially delivered request.
public static class SessionGateway
{
    internal static string SessionPipe => Protocol.PipeName + "-sessions-023";

    internal static FileStream? TryLease(string home, string name)
    {
        try { return File.Open(Path.Combine(home, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private static NamedPipeClientStream Connect(string name) => new(".", name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static void StartHost()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("缺少 Agent 程序路径");
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(SessionGateway).Assembly.Location);
        info.ArgumentList.Add("--session-host");
        Process.Start(info)?.Dispose();
    }

    internal static async Task RunAsync(string home)
    {
        using var gateway = TryLease(home, "gateway.lock");
        if (gateway == null) return;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
            while (!stop.IsCancellationRequested)
            {
                bool start;
                using (var probe = TryLease(home, "agent.lock")) start = probe != null;
                if (start) StartHost();

                // Check the private endpoint before exposing the public pipe. The subscription
                // also detects loss of the host even when no desktop is connected.
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                await using var monitor = Connect(SessionPipe);
                await monitor.ConnectAsync(10000, lifetime.Token);
                await Protocol.WriteAsync(monitor, new Request("Subscribe"), lifetime.Token);
                var initial = await Protocol.ReadAsync<Response>(monitor, lifetime.Token);
                if (initial.Version != Protocol.Version || initial.AgentId == null) return;
                var listener = RelayAsync(Protocol.PipeName, SessionPipe, lifetime.Token);
                try
                {
                    var buffer = new byte[4096];
                    while (await monitor.ReadAsync(buffer, lifetime.Token) > 0) { }
                }
                catch (IOException) { }
                finally
                {
                    lifetime.Cancel();
                    try { await listener; } catch (OperationCanceledException) { }
                }
                await Task.Delay(500, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is TimeoutException or IOException) { Console.Error.WriteLine("无法连接会话进程，请检查旧版 Agent 和实例状态。"); }
    }

    public static Task RelayAsync(string endpoint, string target, CancellationToken token) =>
        PipeWorker.ListenAsync(endpoint, (desktop, ct) => ForwardAsync(desktop, target, ct), token);

    private static async Task ForwardAsync(NamedPipeServerStream desktop, string target, CancellationToken token)
    {
        await using var client = desktop;
        await using var host = Connect(target);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            await host.ConnectAsync(2000, link.Token);
            var sending = desktop.CopyToAsync(host, 8192, link.Token);
            var receiving = host.CopyToAsync(desktop, 8192, link.Token);
            await Task.WhenAny(sending, receiving);
            link.Cancel();
            await Task.WhenAll(sending, receiving);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { }
    }
}

internal sealed class SessionLifetime(string home, LocalApi api, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (api.Busy) continue;
            using var vacant = SessionGateway.TryLease(home, "gateway.lock");
            if (vacant == null) continue;
            // Keep the gateway lease until shutdown to avoid racing a new attachment.
            if (api.Busy) continue;
            lifetime.StopApplication();
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
    }
}
