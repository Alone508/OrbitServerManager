using Orbit.Core;

namespace Orbit.Application;

public interface ISupervisor
{
    Mode Mode { get; }
    Simulation Apply(Simulation current, ActionKind action);
}

public record Snapshot(long Revision, Simulation[] Instances);
public record Result(Snapshot State, string? Error = null);

public interface IStore
{
    Task<Snapshot> LoadAsync(CancellationToken token);
    Task SaveAsync(Snapshot state, CancellationToken token);
}

// One writer per node. The v0.1 store contains only two simulated instances.
public sealed class Simulator(IStore store, IEnumerable<ISupervisor> supervisors)
{
    private readonly Dictionary<Mode, ISupervisor> routes = supervisors.ToDictionary(x => x.Mode);
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<Guid, (string Id, ActionKind Action, string? Error)> recent = [];
    private readonly Queue<Guid> requestOrder = new();
    private Snapshot? state;
    public event Action<Snapshot>? Changed;

    public async Task<Snapshot> ReadAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { return state ??= await store.LoadAsync(token); }
        finally { gate.Release(); }
    }

    public async Task<Result> ExecuteAsync(Guid request, string id, ActionKind action, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            state ??= await store.LoadAsync(token);
            if (recent.TryGetValue(request, out var previous))
                return new(state, previous.Id == id && previous.Action == action
                    ? previous.Error : "RequestConflict");

            var current = state.Instances.SingleOrDefault(x => x.Id == id);
            if (current is null) return new(state, "UnknownInstance");

            Simulation next;
            try { next = routes[current.Mode].Apply(current, action); }
            catch (InvalidOperationException)
            {
                Remember("InvalidTransition");
                return new(state, "InvalidTransition");
            }

            var updated = new Snapshot(state.Revision + 1,
                state.Instances.Select(x => x.Id == id ? next : x).ToArray());
            await store.SaveAsync(updated, token);
            state = updated;
            Remember(null);
            Changed?.Invoke(state);
            return new(state);
        }
        finally { gate.Release(); }

        void Remember(string? error)
        {
            if (recent.Count >= 1024) recent.Remove(requestOrder.Dequeue());
            requestOrder.Enqueue(request);
            recent[request] = (id, action, error);
        }
    }
}
