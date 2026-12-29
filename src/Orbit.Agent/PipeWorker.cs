using System.IO.Pipes;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;
using Orbit.Platform;

namespace Orbit.Agent;

public sealed class PipeWorker(string name, ILocalApi api, ILogger<PipeWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        ListenAsync(name, ServeAsync, stoppingToken);

    internal static async Task ListenAsync(string pipeName,
        Func<NamedPipeServerStream, CancellationToken, Task> serve, CancellationToken stoppingToken)
    {
        var clients = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                clients.RemoveAll(t => t.IsCompleted);
                if (clients.Count >= 64) await Task.WhenAny(clients).WaitAsync(stoppingToken);
                var pipe = UserPipe.Create(pipeName);
                try { await pipe.WaitForConnectionAsync(stoppingToken); }
                catch { await pipe.DisposeAsync(); throw; }
                clients.Add(serve(pipe, stoppingToken));
            }
        }
        finally { await Task.WhenAll(clients); }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        await using var connection = pipe;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var request = await Protocol.ReadAsync<Request>(pipe, timeout.Token);
            if (request.Version != Protocol.Version)
                await Protocol.WriteAsync(pipe, new Response(0, [], "ProtocolMismatch"), token);
            else if (request.Operation == "Subscribe")
                await SubscribeAsync(pipe, token);
            else await Protocol.WriteAsync(pipe, await api.HandleAsync(request, token), token);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* Client disconnected. */ }
        catch (Exception ex) { logger.LogWarning(ex, "Local session failed"); }
    }

    private async Task SubscribeAsync(Stream pipe, CancellationToken token)
    {
        // Each event carries a complete snapshot, so slow readers only need the latest one.
        var events = Channel.CreateBounded<Response>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        void Publish(Response snapshot) => events.Writer.TryWrite(snapshot);
        api.Changed += Publish;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var disconnected = pipe.ReadAsync(new byte[1].AsMemory(), session.Token).AsTask();
        try
        {
            var initial = await api.ReadAsync(token);
            await Protocol.WriteAsync(pipe, initial, token);
            while (true)
            {
                var pending = events.Reader.ReadAsync(session.Token).AsTask();
                if (await Task.WhenAny(disconnected, pending) == disconnected) return;
                await Protocol.WriteAsync(pipe, await pending, token);
            }
        }
        finally
        {
            api.Changed -= Publish;
            session.Cancel();
            try { await disconnected; } catch (OperationCanceledException) { }
        }
    }

}
