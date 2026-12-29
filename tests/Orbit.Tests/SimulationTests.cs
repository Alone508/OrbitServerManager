using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Agent;
using Orbit.Application;
using Orbit.Client;
using Orbit.Contracts;
using Orbit.Core;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Xunit;

namespace Orbit.Tests;

public sealed class SimulationTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Orbit 模拟 ");
    private Simulator Create() => new(new SimulationStore(Path.Combine(folder.FullName, "data.db")),
        [new DirectSimulator(), new McdrSimulator()]);
    public void Dispose() => folder.Delete(true);

    [Fact]
    public async Task DuplicateStartsAndRestartsRunOnceAndPersist()
    {
        var node = Create();
        var id = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            node.ExecuteAsync(id, "direct", ActionKind.Start, default)));
        Assert.All(results, r => Assert.Equal(1, r.State.Revision));
        Assert.Equal("RequestConflict",
            (await node.ExecuteAsync(id, "direct", ActionKind.Shutdown, default)).Error);
        Assert.Equal("InvalidTransition",
            (await node.ExecuteAsync(Guid.NewGuid(), "direct", ActionKind.StartWrapper, default)).Error);
        var restart = Guid.NewGuid();
        await node.ExecuteAsync(restart, "direct", ActionKind.RestartGame, default);
        await node.ExecuteAsync(restart, "direct", ActionKind.RestartGame, default);
        var restored = await Create().ReadAsync(default);
        Assert.Equal(2, restored.Revision);
        Assert.Equal(2, restored.Instances[0].Generation);
        Assert.Equal(Phase.Off, restored.Instances[0].Wrapper);
        var result = await node.ExecuteAsync(Guid.NewGuid(), "direct", ActionKind.Shutdown, default);
        Assert.Equal(Phase.Off, result.State.Instances[0].Game);
    }

    [Fact]
    public async Task McdrSeparatesWrapperFromGame()
    {
        var node = Create();
        async Task Check(ActionKind action, Phase wrapper, Phase game, int generation)
        {
            var result = await node.ExecuteAsync(Guid.NewGuid(), "mcdr", action, default);
            Assert.Null(result.Error);
            var server = result.State.Instances[1];
            Assert.Equal((wrapper, game, (long)generation), (server.Wrapper, server.Game, server.Generation));
        }
        await Check(ActionKind.StartWrapper, Phase.Running, Phase.Off, 0);
        await Check(ActionKind.Start, Phase.Running, Phase.Running, 1);
        await Check(ActionKind.StopGame, Phase.Running, Phase.Off, 1);
        await Check(ActionKind.Start, Phase.Running, Phase.Running, 2);
        await Check(ActionKind.RestartGame, Phase.Running, Phase.Running, 3);
        await Check(ActionKind.CrashGame, Phase.Running, Phase.Failed, 3);
        await Check(ActionKind.Shutdown, Phase.Off, Phase.Off, 3);
        await Check(ActionKind.Start, Phase.Running, Phase.Running, 4);
    }

    [Fact]
    public async Task LocalPipePublishesChangesAndReconnectsWithLatestSnapshot()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        var name = $"orbit-test-{Guid.NewGuid():N}";
        using var worker = new PipeWorker(name, new SimulationApi(Create()), NullLogger<PipeWorker>.Instance);
        await worker.StartAsync(token);
        try
        {
            var client = new AgentClient(name);
            async Task<Response> Send(string op, int version = Protocol.Version) =>
                await client.SendAsync(new Request(op, "mcdr", Guid.NewGuid(), version), token);
            await using (var watch = client.WatchAsync(token).GetAsyncEnumerator())
            {
                Assert.True(await watch.MoveNextAsync());
                Assert.Equal(0, watch.Current.Revision);
                Assert.Equal("ProtocolMismatch", (await Send("Start", 999)).Error);
                Assert.Equal("InvalidRequest", (await Send("Other")).Error);
                Assert.Null((await Send("Start")).Error);
                Assert.True(await watch.MoveNextAsync());
                Assert.Equal(1, watch.Current.Revision);
                Assert.Equal("Running", watch.Current.Instances[1].Game);
            }
            await Send("StopGame");
            await using var reconnected = client.WatchAsync(token).GetAsyncEnumerator();
            Assert.True(await reconnected.MoveNextAsync());
            Assert.Equal(2, reconnected.Current.Revision);
            Assert.Equal("Off", reconnected.Current.Instances[1].Game);
            Assert.Equal("Running", reconnected.Current.Instances[1].Wrapper);
        }
        finally { await worker.StopAsync(token); }
    }

    [Fact]
    public async Task RejectsOversizedFrameBeforeAllocation()
    {
        using var bytes = new MemoryStream([0xff, 0xff, 0xff, 0x7f]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Protocol.ReadAsync<Request>(bytes, default));
    }
}
