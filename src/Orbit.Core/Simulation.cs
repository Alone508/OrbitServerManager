namespace Orbit.Core;

public enum Mode { Direct, Mcdr }
public enum Phase { Off, Running, Failed }
public enum ActionKind { Start, StopGame, Shutdown, RestartGame, StartWrapper, CrashGame }

public sealed record Simulation(string Id, string Name, Mode Mode,
    Phase Wrapper = Phase.Off, Phase Game = Phase.Off, long Generation = 0)
{
    public bool CanStart => Game != Phase.Running;

    public Simulation StartGame() => this with
    {
        Game = Phase.Running,
        Generation = Generation + 1
    };

    public Simulation StopGame() => this with { Game = Phase.Off };
}
