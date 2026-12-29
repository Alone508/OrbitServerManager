using System.IO.Pipes;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;
using Orbit.Platform;

namespace Orbit.Agent;

public sealed class PipeWorker(string name, Simulator simulator, ILogger<PipeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var clients = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                clients.RemoveAll(t => t.IsCompleted);
                if (clients.Count >= 64) await Task.WhenAny(clients).WaitAsync(stoppingToken);
                var pipe = UserPipe.Create(name);
                try { await pipe.WaitForConnectionAsync(stoppingToken); }
                catch { await pipe.DisposeAsync(); throw; }
                clients.Add(ServeAsync(pipe, stoppingToken));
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
            else if (request.RequestId != Guid.Empty &&
                     Enum.TryParse<ActionKind>(request.Operation, out var action) &&
                     action.ToString() == request.Operation && Enum.IsDefined(action))
            {
                var result = await simulator.ExecuteAsync(request.RequestId, request.InstanceId, action, token);
                await Protocol.WriteAsync(pipe, Map(result.State, result.Error), token);
            }
            else await Protocol.WriteAsync(pipe, new Response(0, [], "InvalidRequest"), token);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* Client disconnected. */ }
        catch (Exception ex) { logger.LogWarning(ex, "Local session failed"); }
    }

    private async Task SubscribeAsync(Stream pipe, CancellationToken token)
    {
        // Each event carries a complete snapshot, so slow readers only need the latest one.
        var events = Channel.CreateBounded<Snapshot>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        void Publish(Snapshot snapshot) => events.Writer.TryWrite(snapshot);
        simulator.Changed += Publish;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var disconnected = pipe.ReadAsync(new byte[1].AsMemory(), session.Token).AsTask();
        try
        {
            var initial = await simulator.ReadAsync(token);
            await Protocol.WriteAsync(pipe, Map(initial), token);
            while (true)
            {
                var pending = events.Reader.ReadAsync(session.Token).AsTask();
                if (await Task.WhenAny(disconnected, pending) == disconnected) return;
                await Protocol.WriteAsync(pipe, Map(await pending), token);
            }
        }
        finally
        {
            simulator.Changed -= Publish;
            session.Cancel();
            try { await disconnected; } catch (OperationCanceledException) { }
        }
    }

    private static Response Map(Snapshot state, string? error = null) =>
        new(state.Revision, state.Instances.Select(x => new InstanceView(x.Id, x.Name,
            x.Mode.ToString(), x.Wrapper.ToString(), x.Game.ToString(), x.Generation)).ToArray(), error);
}
