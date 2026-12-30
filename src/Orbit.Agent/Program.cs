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
using Orbit.Providers;
using Serilog;

var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Orbit", "Local");
Directory.CreateDirectory(home);
bool isolated = OperatingSystem.IsWindows();
if (isolated && args is not ["--session-host"])
{
    await SessionGateway.RunAsync(home);
    return;
}

using var lease = new FileStream(Path.Combine(home, "agent.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
var builder = Host.CreateApplicationBuilder(isolated ? [] : args);
builder.Services.AddSerilog(config => config.WriteTo.File(Path.Combine(home, "agent-.log"),
    rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
    fileSizeLimitBytes: 4 * 1024 * 1024, rollOnFileSizeLimit: true));
var platform = new LocalPlatform();
var plans = new WrapperPlans();
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
var installer = new InstallService(new OfficialDownloads(http, Path.Combine(home, "cache")), platform, platform,
    new McdrTools(home), home);
var api = new LocalApi(new ImportService(plans, platform, platform), new GamePlans(), plans,
    new ServerRegistry(Path.Combine(home, "agent.db")), platform, home, installer);
await api.InitializeAsync(CancellationToken.None);
builder.Services.AddHostedService(sp => new PipeWorker(isolated ? SessionGateway.SessionPipe : Protocol.PipeName,
    api, sp.GetRequiredService<ILogger<PipeWorker>>()));
if (isolated) builder.Services.AddHostedService(sp => new SessionLifetime(home, api,
    sp.GetRequiredService<IHostApplicationLifetime>()));
await builder.Build().RunAsync();
