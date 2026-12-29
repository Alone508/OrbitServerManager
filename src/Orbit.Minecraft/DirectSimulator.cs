using Orbit.Application;
using Orbit.Core;

namespace Orbit.Minecraft;

public sealed class DirectSimulator : ISupervisor
{
    public Mode Mode => Mode.Direct;

    public Simulation Apply(Simulation current, ActionKind action) => action switch
    {
        ActionKind.Start when current.CanStart => current.StartGame(),
        ActionKind.RestartGame when !current.CanStart => current.StartGame(),
        ActionKind.Shutdown when current.Game != Phase.Off => current.StopGame(),
        ActionKind.CrashGame when !current.CanStart => current with { Game = Phase.Failed },
        _ => throw new InvalidOperationException()
    };
}
