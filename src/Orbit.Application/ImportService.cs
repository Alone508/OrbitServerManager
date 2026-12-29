using Orbit.Core;

namespace Orbit.Application;

public sealed class ImportService(IWrapperPlans wrapper, IRuntimeProbe probe, ILocalPlatform platform)
{
    public ServerProfile Inspect(ImportOptions input)
    {
        var root = LocalPath.DirectoryPath(input.Root.Trim().Trim('"'));
        if (input.Encoding is not ("utf-8" or "gbk")) throw new InvalidDataException("编码应为 utf-8 或 gbk");
        var options = input with { Root = root };
        ServerProfile profile;
        if (File.Exists(LocalPath.Inside(root, options.Config)))
            profile = wrapper.Inspect(options);
        else
        {
            if (input.Config != "config.yml") throw new InvalidDataException("找不到指定的 MCDR 配置");
            for (var parent = Directory.GetParent(root); parent != null; parent = parent.Parent)
            {
                var config = Path.Combine(parent.FullName, "config.yml");
                if (File.Exists(config) && File.Exists(Path.Combine(parent.FullName, "permission.yml")))
                    throw new InvalidDataException($"检测到上层 MCDR，请选择 {parent.FullName}");
            }
            var jar = input.Jar.Trim();
            if (jar.Length == 0)
            {
                var jars = Directory.EnumerateFiles(root, "*.jar").Take(4).Select(Path.GetFileName).ToArray();
                if (jars.Length != 1)
                    throw new InvalidDataException("请指定服务端 JAR 文件名。候选：" + string.Join(", ", jars));
                jar = jars[0]!;
            }
            var path = LocalPath.Inside(root, jar);
            if (!File.Exists(path) || !path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("指定的 JAR 不存在");
            profile = new("", options with { Jar = jar }, root, Mode.Direct, path, "", "", false, 25565);
        }
        var props = LocalPath.Inside(profile.GameDirectory, "server.properties");
        var port = 25565;
        if (File.Exists(props))
        {
            var setting = LocalPath.Read(props).Split('\n').Select(x => x.Trim())
                .LastOrDefault(x => x.StartsWith("server-port=", StringComparison.Ordinal));
            if (setting != null && (!int.TryParse(setting[12..], out port) || port is < 1 or > 65535))
                throw new InvalidDataException("server-port 无效");
        }
        return profile with { Port = port };
    }

    public async Task<(ServerProfile Profile, string Preview)> PreviewAsync(ImportOptions options, CancellationToken token)
    {
        var profile = Inspect(options);
        var managed = profile.Mode == Mode.Mcdr;
        var runtime = await probe.DetectAsync(managed ? "python" : "java",
            managed ? options.Python : options.Java, token);
        var resolved = managed ? profile.Options with { Python = runtime.Path } : profile.Options with { Java = runtime.Path };
        var runtimeText = $"{runtime.Path} · {runtime.Version} {runtime.Mcdr}";
        if (managed)
        {
            try
            {
                var java = await probe.DetectAsync("java", "", token);
                runtimeText += $"\nPATH 中的 Java：{java.Version}（实际由 start_command 决定）";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException)
            { runtimeText += "\n未检测到默认 Java，请核对启动命令"; }
        }
        var scripts = Directory.EnumerateFiles(profile.GameDirectory)
            .Where(x => Path.GetExtension(x).ToLowerInvariant() is ".bat" or ".cmd" or ".sh")
            .Select(Path.GetFileName).Take(5);
        var preflight = Check(profile);
        var preview = $"{profile.Mode} · {profile.Handler} · {profile.GameDirectory}\n{runtimeText}\n" +
            $"{profile.Entry}\n端口 {profile.Port} · {preflight ?? "未检测到监听冲突，EULA 已配置"}" +
            $"\n目录脚本（仅识别）：{string.Join(", ", scripts)}";
        if (managed) preview += profile.BasicConsole
            ? "\n使用临时配置关闭高级控制台，不改写原配置。"
            : "\n使用临时配置副本，不改写原配置。";
        return (profile with { Options = resolved }, preview);
    }

    public string? Check(ServerProfile profile)
    {
        var eula = LocalPath.Inside(profile.GameDirectory, "eula.txt");
        if (!File.Exists(eula) || LocalPath.Read(eula).Split('\n').Select(x => x.Trim())
            .LastOrDefault(x => x.StartsWith("eula=")) != "eula=true")
            return "请自行阅读并确认 Minecraft EULA，Orbit 不会代为同意";
        if (platform.PortBusy(profile.Port)) return "端口被占用或不可绑定，请检查现有进程和端口设置";
        return null;
    }
}
