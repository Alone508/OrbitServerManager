using Orbit.Application;
using Orbit.Core;

namespace Orbit.MCDR;

public sealed class McdrSimulator : ISupervisor
{
    public Mode Mode => Mode.Mcdr;

    public Simulation Apply(Simulation current, ActionKind action)
    {
        bool online = current.Wrapper == Phase.Running;
        return action switch
        {
            ActionKind.StartWrapper when !online => current with { Wrapper = Phase.Running },
            ActionKind.Start when current.CanStart => current.StartGame() with { Wrapper = Phase.Running },
            ActionKind.StopGame when !current.CanStart => current.StopGame(),
            ActionKind.RestartGame when !current.CanStart => current.StartGame(),
            ActionKind.Shutdown when online => current.StopGame() with { Wrapper = Phase.Off },
            ActionKind.CrashGame when !current.CanStart => current with { Game = Phase.Failed },
            _ => throw new InvalidOperationException()
        };
    }
}
