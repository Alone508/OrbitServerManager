using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Application;
using Orbit.Core;
using YamlDotNet.RepresentationModel;

namespace Orbit.MCDR;

public sealed class McdrTools(string home) : IMcdrTools
{
    private static async Task Run(string python, string directory, CancellationToken token, params string[] args)
    {
        if (!Path.IsPathFullyQualified(python) || !File.Exists(python) ||
            !Regex.IsMatch(Path.GetFileName(python), @"^python3?(\.exe)?$", RegexOptions.IgnoreCase))
            throw new InvalidDataException("请填写可信 Python 解释器的绝对路径");
        var info = new ProcessStartInfo(python)
        {
            WorkingDirectory = directory, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true
        };
        info.ArgumentList.Add("-I");
        info.ArgumentList.Add("-X");
        info.ArgumentList.Add("utf8");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("无法启动 Python");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync();
            throw;
        }
        await stdout;
        string error = await stderr;
        if (process.ExitCode != 0)
        {
            var reason = error.Contains("SSL") ? "证书或网络错误" :
                error.Contains("No matching distribution") ? "找不到兼容版本" : "请检查网络、Python 版本及依赖";
            throw new IOException($"{args[1]} 执行失败 ({process.ExitCode})，{reason}");
        }
    }

    public async Task<string> InstallAsync(NewServer form, string root, string environment, string java,
        string[] arguments, Action<string> progress, CancellationToken token)
    {
        if (Path.Exists(environment) || Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("仅允许初始化新的空环境");
        progress("创建隔离 Python 环境");
        await Run(form.Python, root, token, "-m", "venv", environment);
        var python = Path.Combine(environment, OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
        progress($"从 PyPI 安装 MCDReforged {form.Mcdr} 和依赖");
        await Run(python, root, token, "-m", "pip", "--isolated", "install", "--no-input",
            "--disable-pip-version-check", "--index-url", "https://pypi.org/simple", $"MCDReforged=={form.Mcdr}");
        await Run(python, root, token, "-m", "pip", "check");
        progress("生成 MCDR 配置和权限文件");
        await Run(python, root, token, "-m", "mcdreforged", "init");
        var path = Path.Combine(root, "config.yml");
        string text = LocalPath.Read(path);
        string command = JsonSerializer.Serialize(new[] { java, "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8" }.Concat(arguments).Concat(["-jar", "server.jar", "nogui"]));
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["start_command"] = command, ["handler"] = form.Handler, ["working_directory"] = "server",
            ["encoding"] = "utf8", ["decoding"] = "utf8", ["advanced_console"] = "false", ["check_update"] = "false", ["telemetry"] = "false"
        })
        {
            var pattern = new Regex($"(?m)^{key}:.*$");
            text = pattern.IsMatch(text) ? pattern.Replace(text, _ => $"{key}: {value}") : text + $"\n{key}: {value}\n";
        }
        await File.WriteAllTextAsync(path, text, token);
        return python;
    }

    private static YamlMappingNode Mapping(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        return yaml.Documents.Count == 1 && yaml.Documents[0].RootNode is YamlMappingNode map
            ? map : throw new InvalidDataException("需要单个 YAML 映射");
    }

    private static string[] Directories(ServerProfile profile)
    {
        var root = LocalPath.DirectoryPath(profile.Options.Root);
        var map = Mapping(LocalPath.Read(LocalPath.Inside(root, profile.Options.Config)));
        if (!map.Children.TryGetValue("plugin_directories", out var dirs)) return [LocalPath.Inside(root, "plugins")];
        if (dirs is not YamlSequenceNode list) throw new InvalidDataException("plugin_directories 应为列表");
        return list.Children.Select(x => x is YamlScalarNode { Value.Length: > 0 } dir
            ? LocalPath.Inside(root, dir.Value) : throw new InvalidDataException("无效插件目录")).ToArray();
    }

    private static bool Plugin(string name) =>
        Regex.IsMatch(name, @"\A[^\\/:]+?\.(?:mcdr|py|pyz)(?:\.disabled)?\z", RegexOptions.IgnoreCase);

    private static string Resolve(ServerProfile profile, string file)
    {
        var o = profile.Options;
        var root = LocalPath.DirectoryPath(o.Root);
        var path = LocalPath.Inside(root, file);
        if (file == o.Config || file == o.Permission) return path;
        if (Plugin(Path.GetFileName(path)) && Directories(profile).Contains(Path.GetDirectoryName(path)))
            return path;
        if (LocalPath.Contains(Path.Combine(root, "config"), path) &&
            Regex.IsMatch(path, @"\.(json|ya?ml)\z") && !file.Contains(':')) return path;
        throw new InvalidDataException("请指定配置、权限、config 下的 JSON/YAML 或实际插件目录中的文件");
    }

    private static byte[] Bytes(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is <= 0 or > 16777216 || info.LinkTarget != null)
            throw new InvalidDataException("文件不存在、为空、包含链接或超过 16 MiB");
        return File.ReadAllBytes(path);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Metadata(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var entry = zip.GetEntry("mcdreforged.plugin.json");
        if (entry == null || entry.Length > 65536) throw new InvalidDataException("插件元数据缺失或过大");
        using var stream = entry.Open();
        using var doc = JsonDocument.Parse(stream);
        var data = doc.RootElement;
        return $"{data.GetProperty("id")} @ {data.GetProperty("version")} · 依赖 " +
            (data.TryGetProperty("dependencies", out var deps) ? deps.ToString() : "{}") +
            (zip.GetEntry("requirements.txt") == null ? "" : " · 含 Python 依赖，未自动安装");
    }

    public string Read(ServerProfile profile, string file)
    {
        if (file == "plugins")
        {
            var lines = new List<string> { "磁盘清单 · 运行状态请在控制台使用 !!MCDR plugin list" };
            foreach (var dir in Directories(profile))
            {
                lines.Add(dir);
                if (!Directory.Exists(dir)) continue;
                foreach (var path in Directory.EnumerateFiles(dir).Where(PluginPath))
                {
                    var name = Path.GetRelativePath(profile.Options.Root, path);
                    try { lines.Add(name + (path.EndsWith(".py") || path.EndsWith(".py.disabled") ? "" :
                        " · " + Metadata(Bytes(Resolve(profile, name))))); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or KeyNotFoundException)
                    { lines.Add(name + " · 元数据不可用"); }
                }
            }
            return string.Join("\n", lines);
        }
        var target = Resolve(profile, file);
        if (Plugin(Path.GetFileName(target))) throw new InvalidDataException("请选择配置文件");
        var text = LocalPath.Read(target);
        return text.Length <= 130000 ? text : throw new InvalidDataException("配置过大，无法在线编辑");
    }

    private static bool PluginPath(string path) => Plugin(Path.GetFileName(path));

    private string Backup(ServerProfile profile, string file) =>
        Path.Combine(home, "backups", profile.Id, Hash(Encoding.UTF8.GetBytes(file)) + ".bak");

    public async Task<Change> PreviewAsync(ServerProfile profile, Edit edit, CancellationToken token)
    {
        string root = profile.Options.Root;
        string file = edit.Path;
        byte[]? after;
        string note = "";
        if (edit.Action == "Toggle" && PluginPath(file))
        {
            var next = file.EndsWith(".disabled") ? file[..^9] : file + ".disabled";
            if (Path.Exists(Resolve(profile, next))) throw new IOException("已存在同名插件");
            return new(file, Hash(Bytes(Resolve(profile, file))), null, $"切换启用状态：{file} → {next}。再次切换可撤销。", next);
        }
        if (edit.Action is "Install" or "Catalogue")
        {
            string source = edit.Content;
            string temp = Path.Combine(home, "pim-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (edit.Action == "Catalogue")
                {
                    if (!Regex.IsMatch(source, @"\A[a-z0-9_]{1,80}\z")) throw new InvalidDataException("无效插件 ID");
                    Directory.CreateDirectory(temp);
                    await Run(profile.Options.Python, temp, token, "-m", "mcdreforged", "pim", "download", "-o", temp, source);
                    source = Directory.EnumerateFiles(temp, "*.mcdr").Single();
                }
                if (!Path.IsPathFullyQualified(source) || !PluginPath(source)) throw new InvalidDataException("请选择可信插件文件");
                after = Bytes(source);
                if (!source.EndsWith(".py")) note = Metadata(after);
                if (file == "") file = Path.GetRelativePath(root, Path.Combine(Directories(profile).First(), Path.GetFileName(source)));
                if (!PluginPath(file) || Path.GetExtension(source) != Path.GetExtension(file))
                    throw new InvalidDataException("更新时请指定相同类型的插件文件");
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        }
        else if (edit.Action == "Save")
        {
            if (PluginPath(file) || edit.Content.Length > 130000) throw new InvalidDataException("仅允许写入配置文件");
            if (file == profile.Options.Config && edit.Content.Contains("start_command"))
                note = "本次将替换 MCDR 配置，务必检查编辑区中的启动命令、handler 和插件目录。";
            if (file.EndsWith(".json")) { using var json = JsonDocument.Parse(edit.Content); }
            else Mapping(edit.Content);
            after = Encoding.UTF8.GetBytes(edit.Content);
        }
        else if (edit.Action == "Remove" && PluginPath(file)) after = null;
        else if (edit.Action == "Restore") after = Bytes(Backup(profile, file));
        else throw new InvalidDataException("不支持此变更");
        var target = Resolve(profile, file);
        if (PluginPath(file) && !Directory.Exists(Path.GetDirectoryName(target)))
            throw new InvalidDataException("插件目录不存在，请先检查 plugin_directories");
        var before = File.Exists(target) ? Hash(Bytes(target)) : null;
        if (before == null && (after == null || edit.Action == "Save")) throw new FileNotFoundException("未找到目标文件");
        var action = after == null ? "移除" : before == null ? "新增" : "备份并替换";
        string text = $"{action} {file}\n{note}\n原 SHA-256 {before ?? "无"}\n新 SHA-256 {(after == null ? "无" : Hash(after))}";
        return new(file, before, after, text);
    }

    public async Task<ServerProfile> ApplyAsync(ServerProfile profile, Change change, ImportService imports,
        Func<ServerProfile, Task> save, CancellationToken token)
    {
        string file = change.Path;
        var path = Resolve(profile, file);
        var before = File.Exists(path) ? Bytes(path) : null;
        if ((before == null ? null : Hash(before)) != change.Before) throw new IOException("目标已变化，请重新预览");
        if (change.MoveTo != null)
        {
            File.Move(path, Resolve(profile, change.MoveTo));
            return profile;
        }
        if (before != null)
        {
            string backup = Backup(profile, file);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            await WriteAsync(backup, before, true, token);
        }
        await WriteAsync(path, change.After, before != null, token);
        try
        {
            var next = imports.Inspect(profile.Options) with { Id = profile.Id };
            if (next.Mode != Mode.Mcdr || next.GameDirectory != profile.GameDirectory)
                throw new InvalidDataException("不能通过配置编辑切换工作目录");
            await save(next);
            return next;
        }
        catch
        {
            await WriteAsync(path, before, true, CancellationToken.None);
            throw;
        }
    }

    private static async Task WriteAsync(string path, byte[]? data, bool overwrite, CancellationToken token)
    {
        if (data == null) { File.Delete(path); return; }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data, token);
            File.Move(temp, path, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
