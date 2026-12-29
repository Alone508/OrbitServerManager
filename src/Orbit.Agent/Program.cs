using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Agent;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Serilog;

var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Orbit", "Simulation");
Directory.CreateDirectory(home);
using var lease = new FileStream(Path.Combine(home, "agent.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSerilog(config => config.WriteTo.File(Path.Combine(home, "agent-.log"),
    rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7));
builder.Services.AddSingleton<IStore>(new SimulationStore(Path.Combine(home, "simulation-v1.db")));
builder.Services.AddSingleton<ISupervisor, DirectSimulator>();
builder.Services.AddSingleton<ISupervisor, McdrSimulator>();
builder.Services.AddSingleton<Simulator>();
builder.Services.AddHostedService(sp => new PipeWorker(Protocol.PipeName,
    sp.GetRequiredService<Simulator>(), sp.GetRequiredService<ILogger<PipeWorker>>()));
await builder.Build().RunAsync();
