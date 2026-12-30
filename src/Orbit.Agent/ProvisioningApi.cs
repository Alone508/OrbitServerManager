using Orbit.Application;
using Orbit.Contracts;
using Orbit.Core;

namespace Orbit.Agent;

public sealed partial class LocalApi
{
    private sealed record Pending(ServerProfile Profile, Change Change);
    private sealed class Job(CancellationTokenSource source)
    {
        public CancellationTokenSource Source { get; } = source;
        public volatile string Message = "等待安装";
    }

    private readonly Dictionary<string, object> plans = [];
    private readonly Dictionary<string, Job> jobs = [];

    private string Remember(object plan)
    {
        lock (plans)
        {
            if (plans.Count >= 8) plans.Remove(plans.Keys.First());
            string ticket = Guid.NewGuid().ToString("N");
            plans.Add(ticket, plan);
            return ticket;
        }
    }

    private T Take<T>(Request request)
    {
        lock (plans)
        {
            if (!request.Confirmed || !plans.Remove(request.Text ?? "", out var item) || item is not T plan)
                throw new InvalidOperationException("请重新预览并确认变更");
            return plan;
        }
    }

    private void CheckTarget(NewServer form)
    {
        foreach (var session in sessions.Values)
        {
            string root = session.Profile.Options.Root;
            if (LocalPath.Contains(root, form.Root) || LocalPath.Contains(form.Root, root))
                throw new InvalidDataException("不能与已注册实例目录重叠");
            if (form.Engine != "Java" && session.Profile.Port == form.Port)
                throw new InvalidDataException($"端口已分配给 {session.Profile.Name}");
        }
    }

    private async Task<Response> ProvisionAsync(Request r, CancellationToken token)
    {
        var service = installer ?? throw new InvalidOperationException("此节点不支持安装");
        if (r.Operation is "Progress" or "Cancel")
        {
            lock (jobs)
            {
                if (!jobs.TryGetValue(r.Text ?? "", out var job)) return new(0, []);
                if (r.Operation == "Cancel") job.Source.Cancel();
                return new(0, [], Preview: job.Message);
            }
        }
        if (r.Operation == "Plan" && r.Create is { } f)
        {
            var plan = await service.PlanAsync(new(f.Root, f.Engine, f.Version, f.Build, f.Jar, f.Port,
                f.Memory, f.Java, f.DownloadJava, f.Python, f.Mcdr, f.Handler, f.Jvm), token);
            CheckTarget(plan.Form);
            return new(0, [], Ticket: Remember(plan), Preview: plan.Preview);
        }
        if (r.Operation == "Create")
        {
            var plan = Take<InstallPlan>(r);
            using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
            source.CancelAfter(TimeSpan.FromMinutes(30));
            var job = new Job(source);
            lock (jobs) jobs.Add(r.Text!, job);
            try
            {
                await importsGate.WaitAsync(source.Token);
                try
                {
                    CheckTarget(plan.Form);
                    var options = await service.InstallAsync(plan, r.AcceptEula, s => job.Message = s, source.Token);
                    if (options == null) return new(0, [], Preview: job.Message);
                    var profile = imports.Inspect(options) with { Id = Guid.NewGuid().ToString("N") };
                    await registry.SaveAsync(profile, false, CancellationToken.None);
                    sessions[profile.Id] = Create(profile, false);
                    return Publish() with { Ticket = profile.Id, Preview = "已创建并注册，实例保持停止。" };
                }
                finally { importsGate.Release(); }
            }
            catch (OperationCanceledException) { return new(0, [], "安装已取消或超时，请核对目标目录。"); }
            finally { lock (jobs) jobs.Remove(r.Text!); }
        }
        if (!sessions.TryGetValue(r.InstanceId, out var session) || session.Profile.Mode != Mode.Mcdr)
            throw new InvalidOperationException("请选择 MCDR 实例");
        var profileBefore = session.Profile;
        if (r.Operation == "ApplyEdit")
        {
            var pending = Take<Pending>(r);
            await session.EditAsync(pending.Profile, pending.Change, service.Mcdr, token);
            return new(0, [], Preview: "变更已提交，重启实例后生效。");
        }
        if (r.Operation == "InspectMcdr")
            return new(0, [], Preview: service.Mcdr.Read(profileBefore, r.Text ?? "plugins"));
        if (r.Operation != "PreviewEdit" || r.Edit is not { } edit || session.State.Pid != null || session.State.Game == "Unknown")
            throw new InvalidOperationException("请先正常关闭整个 MCDR 实例");
        if (edit.Action == "Save" && service.Mcdr.Read(profileBefore, edit.Path) != edit.Original)
            throw new IOException("请先读取原文件。若文件已更改，请重新读取。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        var change = await service.Mcdr.PreviewAsync(profileBefore, new(edit.Action, edit.Path, edit.Content), limit.Token);
        return new(0, [], Preview: change.Preview, Ticket: Remember(new Pending(profileBefore, change)));
    }
}
