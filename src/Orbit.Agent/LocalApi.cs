using System.Collections.Concurrent;
using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;

namespace Orbit.Agent;

public interface ILocalApi
{
    event Action<Response>? Changed;
    Task<Response> ReadAsync(CancellationToken token);
    Task<Response> HandleAsync(Request request, CancellationToken token);
}

public sealed partial class LocalApi(ImportService imports, IGamePlans game, IWrapperPlans wrapper,
    IServerRegistry registry, ILocalPlatform platform, string home, InstallService? installer = null) : ILocalApi
{
    private readonly ConcurrentDictionary<string, LiveSession> sessions = new();
    private readonly Dictionary<string, ServerProfile> previews = [];
    private readonly Dictionary<Guid, (Request Request, Task<Response> Result)> requests = [];
    private readonly Queue<Guid> order = [];
    private readonly SemaphoreSlim importsGate = new(1);
    private readonly Guid agentId = Guid.NewGuid();
    private readonly object publication = new();
    private long revision;
    public event Action<Response>? Changed;

    internal bool Busy
    {
        get
        {
            lock (requests)
                return requests.Values.Any(r => !r.Result.IsCompleted) ||
                    sessions.Values.Any(s => s.State.Pid != null || !s.ExitCleanup.IsCompleted);
        }
    }

    public Task WaitForExitCleanupAsync() => Task.WhenAll(sessions.Values.Select(s => s.ExitCleanup));

    public async Task InitializeAsync(CancellationToken token)
    {
        foreach (var (profile, interrupted) in await registry.ReadAsync(token))
            sessions[profile.Id] = Create(profile, interrupted);
    }

    private LiveSession Create(ServerProfile profile, bool interrupted) =>
        new(profile, interrupted, Path.Combine(home, profile.Id), imports, game, wrapper, registry, platform,
            () => Publish());

    private Response Publish()
    {
        // With a one-slot subscriber queue an older producer must never overwrite a newer snapshot.
        lock (publication)
        {
            var response = Snapshot(++revision);
            Changed?.Invoke(response);
            return response;
        }
    }

    private Response Snapshot(long version) => new(version, sessions.Values.Select(x => x.State)
        .OrderBy(x => x.Name).ThenBy(x => x.Id).Select(x => new InstanceView(x.Id, x.Name,
            x.Mode.ToString(), x.Wrapper, x.Game, x.Generation, x.Directory, x.Pid)).ToArray(), AgentId: agentId);

    public Task<Response> ReadAsync(CancellationToken token)
    {
        lock (publication) return Task.FromResult(Snapshot(revision));
    }

    public Task<Response> HandleAsync(Request request, CancellationToken token)
    {
        if (request.Operation is "Logs" or "Preview" or "Plan" or "InspectMcdr" or "PreviewEdit" or "Progress" or "Cancel") return RunAsync(request, token);
        if (request.RequestId == Guid.Empty) return Task.FromResult(new Response(0, [], "缺少请求 ID"));
        lock (requests)
        {
            if (requests.TryGetValue(request.RequestId, out var item))
                return item.Request == request ? item.Result : Task.FromResult(new Response(0, [], "请求 ID 冲突"));
            while (order.Count >= 1024)
            {
                if (!requests[order.Peek()].Result.IsCompleted)
                    return Task.FromResult(new Response(0, [], "操作队列已满"));
                requests.Remove(order.Dequeue());
            }
            order.Enqueue(request.RequestId);
            var result = Task.Run(() => RunAsync(request, token));
            requests.Add(request.RequestId, (request, result));
            return result;
        }
    }

    private async Task<Response> RunAsync(Request r, CancellationToken token)
    {
        try
        {
            if (r.Operation is "Plan" or "Create" or "Progress" or "Cancel" or "InspectMcdr" or "PreviewEdit" or "ApplyEdit")
                return await ProvisionAsync(r, token);
            if (r.Operation == "Preview" && r.Import is { } form)
            {
                var (profile, text) = await imports.PreviewAsync(new(form.Root, form.Jar, form.Java, form.Python,
                    form.Config, form.Permission, form.Encoding), token);
                var existing = sessions.Values.FirstOrDefault(x =>
                    x.Profile.Options.Root.Equals(profile.Options.Root, LocalPath.Comparison));
                if (existing != null)
                {
                    if (existing.State.Pid != null || existing.State.Game == "Unknown")
                        throw new InvalidOperationException("此实例正在运行或需要核验，不能重新导入");
                    profile = profile with { Id = existing.Profile.Id,
                        Options = profile.Options with { Jvm = existing.Profile.Options.Jvm } };
                    text = "已注册目录：确认后将更新此实例的启动设置，不移动文件。\n" + text;
                }
                var ticket = Guid.NewGuid().ToString("N");
                lock (previews)
                {
                    if (previews.Count >= 32) previews.Remove(previews.Keys.First());
                    previews.Add(ticket, profile);
                }
                return new(0, [], Preview: text, Ticket: ticket);
            }
            if (r.Operation == "Import")
            {
                await importsGate.WaitAsync(token);
                try
                {
                    ServerProfile profile;
                    lock (previews)
                    {
                        if (!previews.Remove(r.Text ?? "", out var saved)) throw new InvalidDataException("请重新扫描");
                        profile = saved;
                    }
                    if (imports.Inspect(profile.Options) != (profile with { Id = "" })) throw new InvalidDataException("文件已变化，请重新扫描");
                    foreach (var existing in sessions.Values)
                    {
                        if (existing.Profile.Id == profile.Id) continue;
                        var root = existing.Profile.Options.Root;
                        if (LocalPath.Contains(root, profile.Options.Root) || LocalPath.Contains(profile.Options.Root, root))
                            throw new InvalidDataException("与已注册实例目录重复或嵌套");
                    }
                    if (profile.Id.Length == 0)
                    {
                        profile = profile with { Id = Guid.NewGuid().ToString("N") };
                        await registry.SaveAsync(profile, false, token);
                        sessions[profile.Id] = Create(profile, false);
                    }
                    else await sessions[profile.Id].RebindAsync(profile, token);
                    return Publish() with { Ticket = profile.Id };
                }
                finally { importsGate.Release(); }
            }
            if (!sessions.TryGetValue(r.InstanceId, out var session)) throw new InvalidDataException("未知实例");
            if (r.Operation == "Logs")
                return new(0, [], AgentId: agentId, Logs: session.Logs(r.Cursor).Select(x => new LogEntry(x.Sequence, x.Source, x.Text)).ToArray());
            await session.ExecuteAsync(r.Operation, r.Text, token);
            if (r.Operation == "Console") return new(0, []);
            return await ReadAsync(token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(0, [], ex.Message);
        }
    }
}
