using Orbit.Agent;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;

namespace Orbit.Tests;

internal sealed class SimulationApi : ILocalApi
{
    private readonly Simulator simulator;
    public SimulationApi(Simulator simulator)
    {
        this.simulator = simulator;
        simulator.Changed += snapshot => Changed?.Invoke(Map(snapshot));
    }

    public event Action<Response>? Changed;
    public async Task<Response> ReadAsync(CancellationToken token) => Map(await simulator.ReadAsync(token));

    public async Task<Response> HandleAsync(Request request, CancellationToken token)
    {
        if (!Enum.TryParse<ActionKind>(request.Operation, out var action)) return new(0, [], "InvalidRequest");
        var result = await simulator.ExecuteAsync(request.RequestId, request.InstanceId, action, token);
        return Map(result.State, result.Error);
    }

    private static Response Map(Snapshot state, string? error = null) =>
        new(state.Revision, state.Instances.Select(x => new InstanceView(x.Id, x.Name,
            x.Mode.ToString(), x.Wrapper.ToString(), x.Game.ToString(), x.Generation)).ToArray(), error);
}
