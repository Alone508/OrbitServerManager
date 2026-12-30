using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Core;

namespace Orbit.Application;

public sealed class InstallService(IDownloads downloads, IRuntimeProbe probe, ILocalPlatform platform,
    IMcdrTools mcdr, string home)
{
    public IMcdrTools Mcdr => mcdr;

    private static string Target(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("请填写新目录绝对路径");
        var dir = new DirectoryInfo(path);
        if (dir.Parent == null || dir.Name.EndsWith('.') || dir.Name != dir.Name.Trim() ||
            dir.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("无效的新目录名");
        LocalPath.DirectoryPath(dir.Parent.FullName);
        for (var parent = dir.Parent; parent != null; parent = parent.Parent)
            if (File.Exists(Path.Combine(parent.FullName, "config.yml")) &&
                File.Exists(Path.Combine(parent.FullName, "permission.yml")))
                throw new InvalidDataException("不能在已有 MCDR 实例内新建目录");
        if (Path.Exists(dir.FullName) || dir.LinkTarget != null) throw new IOException("目标已存在，请使用新目录");
        return dir.FullName;
    }

    private static string Describe(Artifact? file) => file == null ? "" :
        $"{file.Label} · {(file.Size > 0 ? $"{file.Size / 1048576.0:F1} MiB" : "大小未知")}\n{file.Source}\n" +
        (file.Digest == null ? "上游未提供摘要，首次启动还需联网下载依赖" :
            $"{(file.Digest.Length == 40 ? "SHA-1" : "SHA-256")} {file.Digest}") + "\n";

    private static void CheckJava(RuntimeInfo info, int minimum)
    {
        var match = Regex.Match(info.Version, "version \"(?:1\\.)?(\\d+)");
        if (minimum > 0 && (!match.Success || int.Parse(match.Groups[1].Value) < minimum))
            throw new InvalidDataException($"此版本至少需要 Java {minimum}，检测到 {info.Version}");
    }

    public async Task<InstallPlan> PlanAsync(NewServer form, CancellationToken token)
    {
        var root = Target(form.Root);
        form = form with { Root = root };
        bool onlyJava = form.Engine == "Java";
        if (!onlyJava)
        {
            if (form.Port is < 1 or > 65535 || platform.PortBusy(form.Port))
                throw new InvalidDataException("端口无效或已占用");
            if (form.Memory is < 512 or > 1048576 || form.Jvm.Length > 1024 ||
                form.Jvm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(a =>
                    !Regex.IsMatch(a, @"\A-(?:X(?:ms|ss)\d+[kKmMgG]|XX:[+\-]?[A-Za-z0-9]+(?:=\d+[kKmMgG]?)?)\z")))
                throw new InvalidDataException("堆上限至少 512 MiB。额外参数支持 -Xms、-Xss 和常规 -XX 选项，以空格分隔");
            if (form.Mcdr != "" && (!Regex.IsMatch(form.Mcdr, @"\A2\.(1[3-9]|[2-9]\d)\.\d{1,4}\z") ||
                !Regex.IsMatch(form.Handler, @"\A[a-zA-Z0-9_.-]+\z")))
                throw new InvalidDataException("请指定 MCDR 2.13 以上的 2.x 精确版本及 handler");
        }
        if (!onlyJava && form.Mcdr != "" && (!Path.IsPathFullyQualified(form.Python) ||
            !File.Exists(form.Python) || !Regex.IsMatch(Path.GetFileName(form.Python), @"^python3?(\.exe)?$", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("请指定可信的 Python 绝对路径");
        if (form.Engine == "Custom" && form.DownloadJava < 0)
            throw new InvalidDataException("自定义 JAR 请指定 Java 主版本");
        var core = onlyJava ? null : await downloads.ServerAsync(form, token);
        int minimum = core?.Java ?? 0;
        var major = form.DownloadJava < 0 ? minimum : form.DownloadJava;
        if (major != 0 && major < minimum) throw new InvalidDataException($"至少需要 Java {minimum}");
        Artifact? runtime = null;
        string java = "";
        if (onlyJava || major != 0)
            runtime = await downloads.JavaAsync(major, token);
        else
        {
            var info = await probe.DetectAsync("java", form.Java, token);
            CheckJava(info, minimum);
            java = $"{info.Version} · {info.Path}\n";
            form = form with { Java = info.Path };
        }
        var free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
        if (free < (core?.Size ?? 0) + (core?.BaseServer?.Size ?? 0) + (runtime?.Size ?? 0) * 5 + 128L * 1024 * 1024)
            throw new IOException("目标磁盘可用空间不足");
        var text = $"新建 {root} · 可用 {free / 1073741824.0:F1} GiB\n" + Describe(core) + Describe(core?.BaseServer) + Describe(runtime) + java;
        if (!onlyJava)
        {
            text += $"仅本机 127.0.0.1:{form.Port} · -Xmx{form.Memory}M {form.Jvm}\n";
            if (form.Mcdr.Length > 0)
                text += $"Python {form.Python} → 独立 venv · PyPI 安装 MCDReforged=={form.Mcdr} 及依赖\n" +
                    $"初始化 config.yml、permission.yml · server/ · {form.Handler} · exec 参数列表\n";
            text += "确认 Minecraft EULA 后写入 eula.txt，注册后保持停止。Paper / Fabric 首启可能继续联网。";
        }
        return new(form, core, runtime, text);
    }

    private static async Task<string> ExtractJava(string archive, string destination, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        long total = 0;
        string? executable = null;
        if (zip.Entries.Count > 30000) throw new InvalidDataException("Java 包条目过多");
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName;
            if (name.Contains(':') || name.Contains('\\') || name.StartsWith('/') ||
                name.Split('/').Any(s => s is ".." or ".") || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 ||
                entry.Length > 2L * 1024 * 1024 * 1024 - total)
                throw new InvalidDataException("Java 压缩包路径或大小异常");
            total += entry.Length;
            if (name.EndsWith('/')) continue;
            var path = LocalPath.Inside(destination, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var input = await entry.OpenAsync(token);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await input.CopyToAsync(output, token);
            if (name.EndsWith("/bin/java.exe", StringComparison.OrdinalIgnoreCase)) executable = path;
        }
        return executable ?? throw new InvalidDataException("安装包缺少 bin/java.exe");
    }

    public async Task<ImportOptions?> InstallAsync(InstallPlan plan, bool accepted, Action<string> progress, CancellationToken token)
    {
        var form = plan.Form;
        if (plan.Core != null && !accepted) throw new InvalidOperationException("请先阅读并接受 Minecraft EULA");
        string root = Target(form.Root);
        var id = Guid.NewGuid().ToString("N");
        string stage = Path.Combine(Path.GetDirectoryName(root)!, ".orbit-" + id);
        var site = Path.Combine(stage, "instance");
        var environment = Path.Combine(home, "venvs", id);
        bool committed = false;
        Directory.CreateDirectory(site);
        try
        {
            string java = form.Java;
            if (plan.Runtime is { } runtime)
            {
                string zip = Path.Combine(stage, "runtime.zip");
                await downloads.FetchAsync(runtime, zip, progress, token);
                progress("解压并验证 Temurin");
                var bin = await ExtractJava(zip, Directory.CreateDirectory(Path.Combine(stage, "runtime")).FullName, token);
                var version = await probe.DetectAsync("java", bin, token);
                CheckJava(version, runtime.Java);
                java = Path.Combine(root, "runtime", Path.GetRelativePath(Path.Combine(stage, "runtime"), bin));
            }
            if (plan.Core is { } file)
            {
                progress("下载并验证服务端");
                var jar = Path.Combine(stage, "server.jar");
                await downloads.FetchAsync(file, jar, progress, token);
                using (var zip = ZipFile.OpenRead(jar))
                    if (zip.GetEntry("META-INF/MANIFEST.MF") == null) throw new InvalidDataException("不是可执行 JAR");
                string jvm = $"-Xmx{form.Memory}M {form.Jvm}".Trim();
                string python = "";
                if (form.Mcdr.Length > 0)
                    python = await mcdr.InstallAsync(form, site, environment, java, jvm.Split(' ', StringSplitOptions.RemoveEmptyEntries), progress, token);
                string game = python == "" ? site : Directory.CreateDirectory(Path.Combine(site, "server")).FullName;
                if (file.BaseServer is { } vanilla)
                {
                    var path = form.Engine == "Paper" ? $"cache/mojang_{form.Version}.jar" :
                        $".fabric/server/{form.Version}-server.jar";
                    var target = LocalPath.Inside(game, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    progress("预取并校验原版服务端");
                    await downloads.FetchAsync(vanilla, target, progress, token);
                }
                File.Move(jar, Path.Combine(game, "server.jar"));
                await File.WriteAllTextAsync(Path.Combine(game, "server.properties"),
                    $"server-ip=127.0.0.1\nserver-port={form.Port}\nonline-mode=true\nwhite-list=true\n", token);
                await File.WriteAllTextAsync(Path.Combine(game, "eula.txt"), "eula=true\n", token);
                await File.WriteAllTextAsync(Path.Combine(site, "orbit.json"),
                    JsonSerializer.Serialize(new { schema = 1, form.Engine, form.Version, file.Label, file.Digest,
                        form.Mcdr, form.Port, jvm, runtime = plan.Runtime?.Label }), token);
                if (platform.PortBusy(form.Port)) throw new IOException("端口已被占用");
                form = form with { Python = python, Jvm = jvm };
            }
            if (plan.Runtime != null) Directory.Move(Path.Combine(stage, "runtime"), Path.Combine(site, "runtime"));
            token.ThrowIfCancellationRequested();
            Directory.Move(site, Target(root));
            committed = true;
            progress(plan.Core == null ? $"Java 已安装：{java}" : "正在注册实例");
            return plan.Core == null ? null : new(root, "server.jar", java, form.Python, Jvm: form.Jvm);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            if (!committed && Directory.Exists(environment)) Directory.Delete(environment, true);
        }
    }
}
