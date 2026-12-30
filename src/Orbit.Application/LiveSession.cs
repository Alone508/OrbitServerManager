using Orbit.Core;
using System.Text.RegularExpressions;

namespace Orbit.Application;

public sealed class LiveSession(ServerProfile profile, bool interrupted, string scratch, ImportService imports,
    IGamePlans gamePlans, IWrapperPlans wrapperPlans, IServerRegistry registry, ILocalPlatform platform, Action changed)
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly object sync = new();
    private readonly Queue<ConsoleLine> lines = [];
    private int bufferedChars;
    private static readonly Regex Color = new(@"\x1B\[[0-9;?]*[a-zA-Z]", RegexOptions.NonBacktracking);
    private IChild? child;
    public Task ExitCleanup { get; private set; } = Task.CompletedTask;
    private string game = interrupted ? "Unknown" : "Off";
    private string wrapper = interrupted && profile.Mode == Mode.Mcdr ? "Unknown" : "Off";
    private long generation, sequence;
    private bool restarting, closing, innerRestart;
    private bool awaitingReady;
    private bool Managed => Profile.Mode == Mode.Mcdr;
    public ServerProfile Profile { get; private set; } = profile;
    private long transition;

    public async Task RebindAsync(ServerProfile updated, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (child != null || game == "Unknown")
                throw new InvalidOperationException("请先正常关闭整个实例，并核对进程归属");
            if (updated.Mode != Profile.Mode) throw new InvalidOperationException("不能通过导入切换运行方式");
            await registry.SaveAsync(updated, false, token);
            lock (sync) Profile = updated;
        }
        finally { gate.Release(); }
    }

    public async Task EditAsync(ServerProfile expected, Change change, IMcdrTools tools, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (child != null || game == "Unknown" || !Managed || Profile != expected)
                throw new InvalidOperationException("请关闭整个实例并重新预览");
            if (imports.Inspect(Profile.Options).Fingerprint != Profile.Fingerprint)
                throw new InvalidOperationException("MCDR 配置已在外部更改，请重新导入确认");
            var next = await tools.ApplyAsync(Profile, change, imports,
                p => registry.SaveAsync(p, false, CancellationToken.None), token);
            lock (sync) Profile = next;
        }
        finally { gate.Release(); }
        changed();
    }

    private async Task CheckTransitionAsync(long attempt, int pid)
    {
        await Task.Delay(TimeSpan.FromSeconds(60));
        lock (sync)
        {
            if (attempt != Interlocked.Read(ref transition) || child?.Id != pid) return;
            if (game is "Starting" or "Stopping") game = "Unknown";
            else if (wrapper is "Starting" or "Stopping") wrapper = "Unknown";
            else return;
            restarting = false;
        }
        Log("Orbit", "60 秒内未确认状态。请检查控制台输出和 handler，禁止重复启动。");
        changed();
    }

    public LiveState State
    {
        get
        {
            lock (sync) return new(Profile.Id, Profile.Name, Profile.Mode, wrapper, game, generation,
                Profile.Options.Root, child?.Id);
        }
    }

    public ConsoleLine[] Logs(long after)
    {
        lock (sync)
        {
            if (after == sequence) return [];
            if (after > sequence) after = 0;
            return lines.Where(x => x.Sequence > after).Take(40).ToArray();
        }
    }

    private void Log(string source, string text)
    {
        lock (sync)
        {
            // Bound UTF-16 payload even for a burst of very long stack traces.
            while (lines.Count > 0 && (lines.Count >= 1000 || bufferedChars + text.Length > 512 * 1024))
                bufferedChars -= lines.Dequeue().Text.Length;
            bufferedChars += text.Length;
            lines.Enqueue(new(++sequence, source, text));
        }
    }

    private void OnOutput(string text, bool error)
    {
        var clean = (text.Contains('\x1B') ? Color.Replace(text, "") : text).TrimEnd();
        Log(error ? "stderr" : clean.StartsWith("[MCDR]") ? "MCDR" : "stdout", clean);
        lock (sync)
        {
            var before = (wrapper, game, generation);
            var signal = Managed ? wrapperPlans.Parse(clean) : Signal.None;
            switch (signal)
            {
                case Signal.WrapperReady:
                    if (!closing) wrapper = "Running";
                    break;
                case Signal.Spawned:
                    if (!closing)
                    {
                        wrapper = "Running";
                        game = "Starting";
                        awaitingReady = true;
                        innerRestart = false;
                    }
                    break;
                case Signal.Stopped:
                case Signal.Failed:
                    if (game != "Failed") game = innerRestart ? "Starting" :
                        signal == Signal.Failed || (awaitingReady && !closing) ? "Failed" : "Off";
                    awaitingReady = false;
                    break;
            }
            if ((game is "Starting" or "Unknown") && !innerRestart && !closing && gamePlans.Ready(clean))
            {
                awaitingReady = false;
                game = "Running";
                generation++;
                if (Managed) wrapper = "Running";
            }
            if (before == (wrapper, game, generation)) return;
        }
        changed();
    }

    public async Task ExecuteAsync(string operation, string? command, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (child == null)
            {
                if (game == "Unknown") throw new InvalidOperationException("上次进程归属未知，禁止重复启动");
                if (operation != "Start" && !(Managed && operation == "StartWrapper"))
                    throw new InvalidOperationException("实例未运行");
                await StartAsync(operation == "StartWrapper", token);
                return;
            }

            string input;
            lock (sync)
            {
                if (closing) throw new InvalidOperationException("正在等待进程退出");
                if (operation == "Console")
                {
                    if (string.IsNullOrWhiteSpace(command) || command.Length > 2048 || command.IndexOfAny(['\r','\n','\0']) >= 0)
                        throw new InvalidDataException("请输入单行命令");
                    input = command;
                }
                else
                {
                    bool stopped = game is "Off" or "Failed";
                    switch (operation)
                    {
                        case "Start" when Managed && game == "Off" && wrapper == "Running":
                            ValidateLaunch();
                            awaitingReady = true;
                            game = "Starting";
                            break;
                        case "StopGame" when Managed && game == "Running":
                            game = "Stopping";
                            break;
                        case "RestartGame" when game == "Running":
                            game = "Stopping";
                            if (Managed) innerRestart = true;
                            else restarting = closing = true;
                            break;
                        case "RestartInstance" when Managed && game == "Running":
                            restarting = true;
                            operation = "Shutdown";
                            goto case "Shutdown";
                        case "Shutdown":
                            closing = true;
                            if (!stopped) game = "Stopping";
                            if (Managed) wrapper = "Stopping";
                            break;
                        default: throw new InvalidOperationException("当前状态不允许该操作");
                    }
                    input = Managed ? wrapperPlans.Command(operation, stopped) : "stop";
                }
            }
            if (operation != "Console") changed();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            if (operation != "Console") _ = CheckTransitionAsync(Interlocked.Increment(ref transition), child.Id);
            try { await child.WriteAsync(input, timeout.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
            {
                if (operation != "Console")
                {
                    lock (sync)
                    {
                        restarting = innerRestart = closing = false;
                        game = "Unknown";
                        if (Managed && wrapper == "Stopping") wrapper = "Unknown";
                    }
                    changed();
                }
                Log("Orbit", "标准输入写入未确认，请核验进程状态。未自动重试。");
                throw new IOException("写入未确认，请检查输出后再操作。", ex);
            }
        }
        finally { gate.Release(); }
    }

    private void ValidateLaunch()
    {
        var current = imports.Inspect(Profile.Options);
        if (current with { Id = Profile.Id, Entry = Managed ? Profile.Entry : current.Entry } != Profile)
            throw new InvalidOperationException("启动配置已变更，请重新确认导入");
        if (imports.Check(Profile) is { } problem) throw new InvalidOperationException(problem);
    }

    private async Task StartAsync(bool wrapperOnly, CancellationToken token)
    {
        ValidateLaunch();
        await registry.SaveAsync(Profile, true, token);
        lock (sync)
        {
            wrapper = Managed ? "Starting" : "Off";
            game = wrapperOnly ? "Off" : "Starting";
            awaitingReady = !wrapperOnly;
            closing = restarting = innerRestart = false;
        }
        try
        {
            var launch = Managed ? wrapperPlans.Start(Profile, wrapperOnly, scratch) : gamePlans.Direct(Profile);
            var process = platform.Start(launch, OnOutput);
            lock (sync) child = process;
            Log("Orbit", $"PID {process.Id} · 已创建进程，等待就绪");
            _ = CheckTransitionAsync(Interlocked.Increment(ref transition), process.Id);
            ExitCleanup = ObserveAsync(process);
        }
        catch
        {
            lock (sync) { game = "Failed"; wrapper = "Off"; }
            await registry.SaveAsync(Profile, false, CancellationToken.None);
            if (Managed && Directory.Exists(scratch)) File.Delete(Path.Combine(scratch, "console.yml"));
            throw;
        }
        finally { changed(); }
    }

    private async Task ObserveAsync(IChild process)
    {
        int code;
        try { code = await process.Completion; }
        catch (Exception ex)
        {
            Log("Orbit", ex.Message);
            lock (sync) game = "Unknown";
            changed();
            return;
        }
        await gate.WaitAsync();
        try
        {
            Log("Orbit", $"进程已退出 · {code}");
            lock (sync)
            {
                child = null;
                // Losing the wrapper while it may own a game process is not proof of child exit.
                bool uncertain = Managed && game is ("Starting" or "Running" or "Stopping" or "Unknown");
                if (uncertain)
                    Log("Orbit", "MCDR 已退出，未确认游戏进程结束。已禁止重复启动，请核验进程和端口。");
                // Vanilla can return zero after a fatal bootstrap error, including a failed bind.
                var failedBeforeReady = awaitingReady && !closing;
                if (failedBeforeReady)
                    Log("Orbit", "服务端在就绪前退出，请检查端口、Java 版本和上方错误。");
                game = uncertain ? "Unknown" : code != 0 || failedBeforeReady || (game == "Failed" && !closing)
                    ? "Failed" : "Off";
                wrapper = Managed && (code != 0 || uncertain) ? "Failed" : "Off";
            }
            process.Dispose();
            if (game != "Unknown") await registry.SaveAsync(Profile, false, CancellationToken.None);
            if (Managed) File.Delete(Path.Combine(scratch, "console.yml"));
            if (restarting && game == "Off" && code == 0) await StartAsync(false, CancellationToken.None);
        }
        catch (Exception ex) { Log("Orbit", ex.Message); }
        finally { gate.Release(); changed(); }
    }
}
