using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Agent;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Orbit.Platform;
using Serilog;

var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Orbit", "Local");
Directory.CreateDirectory(home);
using var lease = new FileStream(Path.Combine(home, "agent.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSerilog(config => config.WriteTo.File(Path.Combine(home, "agent-.log"),
    rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
    fileSizeLimitBytes: 4 * 1024 * 1024, rollOnFileSizeLimit: true));
var platform = new LocalPlatform();
var plans = new WrapperPlans();
var api = new LocalApi(new ImportService(plans, platform, platform), new GamePlans(), plans,
    new ServerRegistry(Path.Combine(home, "agent.db")), platform, home);
await api.InitializeAsync(CancellationToken.None);
builder.Services.AddHostedService(sp => new PipeWorker(Protocol.PipeName,
    api, sp.GetRequiredService<ILogger<PipeWorker>>()));
await builder.Build().RunAsync();
