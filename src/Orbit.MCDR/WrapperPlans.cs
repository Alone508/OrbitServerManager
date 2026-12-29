using Orbit.Application;
using Orbit.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Orbit.MCDR;

public sealed class WrapperPlans : IWrapperPlans
{
    public ServerProfile Inspect(ImportOptions options)
    {
        var config = LocalPath.Inside(options.Root, options.Config);
        var text = LocalPath.Read(config);
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode map)
            throw new InvalidDataException("MCDR 配置格式错误");
        string Get(string key, string fallback) => map.Children.TryGetValue(key, out var value)
            ? (value as YamlScalarNode)?.Value ?? throw new InvalidDataException($"无效字段 {key}") : fallback;

        if (Get("disable_console_thread", "false") != "false")
            throw new InvalidDataException("MCDR 控制台已禁用，请检查 disable_console_thread");
        if (!File.Exists(LocalPath.Inside(options.Root, options.Permission)))
            throw new InvalidDataException("找不到 MCDR 权限文件");
        var game = LocalPath.DirectoryPath(LocalPath.Inside(options.Root, Get("working_directory", "server")));
        if (map.Children.TryGetValue("plugin_directories", out var plugins) && plugins is YamlSequenceNode dirs)
            foreach (var dir in dirs.Children.OfType<YamlScalarNode>())
                LocalPath.Inside(options.Root, dir.Value ?? "");
        if (!map.Children.TryGetValue("start_command", out var command))
            throw new InvalidDataException("缺少 MCDR start_command");
        var entry = command switch
        {
            YamlScalarNode { Value.Length: > 0 } s => "shell: " + s.Value,
            YamlSequenceNode { Children.Count: > 0 } list => "exec: " +
                string.Join(" ", list.Children.Select(x => ((YamlScalarNode)x).Value)),
            _ => throw new InvalidDataException("无效的 start_command")
        };
        bool basic = Get("advanced_console", "true") != "false";
        return new("", options, game, Mode.Mcdr, entry, Get("handler", "vanilla_handler"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), basic, 25565);
    }

    public Launch Start(ServerProfile profile, bool wrapperOnly, string scratch)
    {
        var o = profile.Options;
        var path = LocalPath.Inside(o.Root, o.Config);
        var text = LocalPath.Read(path);
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))) != profile.Fingerprint)
            throw new InvalidDataException("MCDR 配置在启动前发生变化");
        if (profile.BasicConsole)
        {
            // Keep the original file unchanged. prompt_toolkit needs a terminal, not redirected stdin.
            var key = new Regex(@"(?m)^advanced_console[ \t]*:.*$");
            text = key.IsMatch(text) ? key.Replace(text, "advanced_console: false") :
                text + "\nadvanced_console: false\n";
        }
        // MCDR fills missing keys on startup. Isolate that write from imported config files.
        Directory.CreateDirectory(scratch);
        path = Path.Combine(scratch, "console.yml");
        File.WriteAllText(path, text);
        List<string> args = ["-B", "-u", "-X", "utf8", "-m", "mcdreforged", "start",
            "--config", path, "--permission", LocalPath.Inside(o.Root, o.Permission)];
        if (wrapperOnly) args.Add("--no-server-start");
        return new(o.Python, o.Root, args.ToArray(), "utf-8");
    }

    public string Command(string operation, bool stopped) => operation switch
    {
        "Start" => "!!MCDR server start",
        "StopGame" => "!!MCDR server stop",
        "Shutdown" => stopped ? "!!MCDR server exit" : "!!MCDR server stop_exit",
        "RestartGame" => "!!MCDR server restart",
        _ => throw new InvalidOperationException("不支持此 MCDR 操作")
    };

    public Signal Parse(string line)
    {
        if (!line.StartsWith("[MCDR] [", StringComparison.Ordinal)) return Signal.None;
        var prefix = line.IndexOf("/INFO]: ", StringComparison.Ordinal);
        if (prefix < 0 || prefix > 70) return Signal.None;
        var message = line[(prefix + 8)..].Trim();
        if (message == "Server start skipped") return Signal.WrapperReady;
        if (message.StartsWith("Server is running at PID ") || message.StartsWith("服务端正在以 PID "))
            return Signal.Spawned;
        if (message is "Server stopped" or "服务端已关闭") return Signal.Stopped;
        if (message.StartsWith("Server process stopped with code ") || message.StartsWith("服务器进程已停止，返回代码为 "))
            return message.EndsWith(" 0") ? Signal.Stopped : Signal.Failed;
        return Signal.None;
    }
}
