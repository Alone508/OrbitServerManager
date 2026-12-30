using System.IO.Compression;
using Orbit.Agent;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;
using Orbit.Infrastructure;
using Orbit.MCDR;
using Orbit.Minecraft;
using Orbit.Platform;
using Orbit.Providers;
using Xunit;

namespace Orbit.Tests;

public sealed class ProvisioningTests : IDisposable, IRuntimeProbe, ILocalPlatform
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("Orbit 新建 ");
    private readonly HttpClient http = new();
    private readonly WrapperPlans wrapper = new();
    private string Root => temp.FullName;
    public void Dispose()
    {
        http.Dispose();
        temp.Delete(true);
    }

    public Task<RuntimeInfo> DetectAsync(string kind, string path, CancellationToken token) =>
        Task.FromResult(new RuntimeInfo("fixture", "java version \"21\""));
    public IChild Start(Launch launch, Action<string, bool> output) => throw new InvalidOperationException();
    public bool PortBusy(int port) => false;

    private string Jar(string entry = "META-INF/MANIFEST.MF")
    {
        string file = Path.Combine(Root, "local.jar");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
        writer.WriteLine("Main-Class: Test");
        return file;
    }

    private InstallService Service() => new(new OfficialDownloads(http, Path.Combine(Root, "cache")), this,
        this, new McdrTools(Root), Root);

    private async Task<LocalApi> Node()
    {
        var node = new LocalApi(new ImportService(wrapper, this, this), new GamePlans(), wrapper,
            new ServerRegistry(Path.Combine(Root, "node.db")), this, Root, Service());
        await node.InitializeAsync(default);
        return node;
    }

    [Fact]
    public async Task LocalJarRequiresConsentAndOneUseTicket()
    {
        var api = await Node();
        string target = Path.Combine(Root, "新 服");
        var request = new Request("Plan", Create: new(target, "Custom", Jar: Jar(), Jvm: "-Xms512M"));
        var plan = await api.HandleAsync(request, default);
        Assert.Null(plan.Error);
        Assert.False(Directory.Exists(target));
        var submit = new Request("Create", RequestId: Guid.NewGuid(), Text: plan.Ticket, Confirmed: true);
        Assert.Contains("EULA", (await api.HandleAsync(submit, default)).Error);
        Assert.False(Directory.Exists(target));
        plan = await api.HandleAsync(request, default);
        submit = submit with { RequestId = Guid.NewGuid(), Text = plan.Ticket, AcceptEula = true };
        var created = await api.HandleAsync(submit, default);
        Assert.Null(created.Error);
        Assert.Equal("Off", Assert.Single(created.Instances).Game);
        Assert.Equal(created.Ticket, (await api.HandleAsync(submit, default)).Ticket);
        Assert.NotNull((await api.HandleAsync(submit with { RequestId = Guid.NewGuid() }, default)).Error);
        Assert.NotNull((await api.HandleAsync(request, default)).Error);
        Assert.Contains("server-ip=127.0.0.1", File.ReadAllText(Path.Combine(target, "server.properties")));
        var server = Assert.Single(await new ServerRegistry(Path.Combine(Root, "node.db")).ReadAsync(default));
        Assert.False(server.Interrupted);
        Assert.Contains("-Xms512M", new GamePlans().Direct(server.Profile).Arguments);
    }

    [Fact]
    public async Task ChangedCustomJarFailsBeforeRegistration()
    {
        var node = await Node();
        var jar = Jar();
        var target = Path.Combine(Root, "server");
        var preview = await node.HandleAsync(new("Plan", Create: new(target, "Custom", Jar: jar)), default);
        File.AppendAllText(jar, "changed");
        var result = await node.HandleAsync(new("Create", RequestId: Guid.NewGuid(),
            Text: preview.Ticket, Confirmed: true, AcceptEula: true), default);
        Assert.NotNull(result.Error);
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetDirectories(Root, ".orbit-*"));
        Assert.Empty((await node.ReadAsync(default)).Instances);
    }

    [Fact]
    public async Task RejectsEscapingRuntimeArchive()
    {
        var jar = Jar("../../escape");
        var form = new NewServer(Path.Combine(Root, "java"), "Java", "", "", "", 0, 0, "", 21, "", "", "", "");
        var plan = new InstallPlan(form, null, new("JRE", jar, 0, null), "");
        await Assert.ThrowsAsync<InvalidDataException>(() => Service().InstallAsync(plan, false, _ => { }, default));
        Assert.False(File.Exists(Path.Combine(Root, "escape")));
        Assert.False(Directory.Exists(form.Root));
    }

    private async Task<(LocalApi Node, string Id)> Managed()
    {
        var node = await Node();
        var root = temp.CreateSubdirectory("MCDR");
        root.CreateSubdirectory("server");
        root.CreateSubdirectory("扩展");
        File.WriteAllText(Path.Combine(root.FullName, "config.yml"),
            "start_command: [java, -jar, test.jar]\nplugin_directories: [扩展]\ncustom: keep\n");
        File.WriteAllText(Path.Combine(root.FullName, "permission.yml"), "default_level: user");
        var plan = await node.HandleAsync(new("Preview", Import: new(root.FullName)), default);
        var result = await node.HandleAsync(new("Import", RequestId: Guid.NewGuid(), Text: plan.Ticket), default);
        Assert.Null(result.Error);
        return (node, result.Ticket!);
    }

    [Fact]
    public async Task ConfigChangesAreReviewedAndReversible()
    {
        var (node, id) = await Managed();
        const string file = "config.yml";
        Task<Response> Read() => node.HandleAsync(new("InspectMcdr", id, Text: file), default);
        Task<Response> Apply(Response plan) => node.HandleAsync(new("ApplyEdit", id, Guid.NewGuid(),
            Text: plan.Ticket, Confirmed: true), default);
        var original = (await Read()).Preview!;
        string next = original + "language: zh_cn\n";
        var preview = await node.HandleAsync(new("PreviewEdit", id, Edit: new("Save", file, next, original)), default);
        Assert.Equal(original, (await Read()).Preview);
        Assert.Null((await Apply(preview)).Error);
        Assert.Equal(next, (await Read()).Preview);
        var restore = await node.HandleAsync(new("PreviewEdit", id, Edit: new("Restore", file)), default);
        Assert.Null((await Apply(restore)).Error);
        Assert.Equal(original, (await Read()).Preview);
        var bad = await node.HandleAsync(new("PreviewEdit", id,
            Edit: new("Save", file, original + "working_directory: ../\n", original)), default);
        Assert.NotNull((await Apply(bad)).Error);
        Assert.Equal(original, (await Read()).Preview);
    }

    [Fact]
    public async Task PluginChangesRespectConfiguredDirectoryAndDetectConflicts()
    {
        var (node, id) = await Managed();
        var source = Path.Combine(Root, "test.py");
        File.WriteAllText(source, "# fixture");
        string path = Path.Combine("扩展", "test.py");
        Task<Response> Preview(string action, string file) =>
            node.HandleAsync(new("PreviewEdit", id, Edit: new(action, file, source)), default);
        Task<Response> Apply(Response plan) => node.HandleAsync(new("ApplyEdit", id, Guid.NewGuid(),
            Text: plan.Ticket, Confirmed: true), default);
        Assert.NotNull((await Preview("Install", "../escape.py")).Error);
        Assert.Null((await Apply(await Preview("Install", ""))).Error);
        Assert.Contains("test.py", (await node.HandleAsync(new("InspectMcdr", id), default)).Preview);
        Assert.Null((await Apply(await Preview("Toggle", path))).Error);
        Assert.True(File.Exists(Path.Combine(Root, "MCDR", path + ".disabled")));
        Assert.Null((await Apply(await Preview("Toggle", path + ".disabled"))).Error);
        var remove = await Preview("Remove", path);
        File.AppendAllText(Path.Combine(Root, "MCDR", path), "new");
        Assert.NotNull((await Apply(remove)).Error);
        Assert.Null((await Apply(await Preview("Remove", path))).Error);
        Assert.Null((await Apply(await Preview("Restore", path))).Error);
        Assert.Equal("# fixturenew", File.ReadAllText(Path.Combine(Root, "MCDR", path)));
    }
}
