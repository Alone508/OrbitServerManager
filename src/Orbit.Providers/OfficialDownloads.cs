using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Application;
using Orbit.Core;

namespace Orbit.Providers;

public sealed class OfficialDownloads(HttpClient http, string cache) : IDownloads
{
    private const long MaxFile = 1024L * 1024 * 1024;
    private static string SafeUrl(string url, params string[] hosts)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            !u.IsDefaultPort || !hosts.Contains(u.Host)) throw new InvalidDataException("下载地址不属于指定来源");
        return url;
    }

    private async Task<JsonElement> Metadata(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("OrbitServerManager/0.3.0 (https://github.com/Alone508/OrbitServerManager)");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw new IOException($"{request.RequestUri!.Host} 返回 {(int)response.StatusCode}，请检查版本和网络");
        await response.Content.LoadIntoBufferAsync(12 * 1024 * 1024, token);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        return document.RootElement.Clone();
    }

    private static string Value(JsonElement item, string key) =>
        item.GetProperty(key).GetString() ?? throw new InvalidDataException("版本元数据不完整");

    public async Task<Artifact> ServerAsync(NewServer form, CancellationToken token)
    {
        if (form.Engine == "Custom")
        {
            if (!Path.IsPathFullyQualified(form.Jar) || !form.Jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请指定本地可执行 JAR 的绝对路径");
            var file = new FileInfo(form.Jar);
            if (!file.Exists || file.Length is <= 0 or > MaxFile || file.LinkTarget != null)
                throw new InvalidDataException("本地 JAR 无效或超过 1 GiB");
            LocalPath.DirectoryPath(file.DirectoryName!);
            await using var input = file.OpenRead();
            return new("自定义 JAR", file.FullName, file.Length, Convert.ToHexString(await SHA256.HashDataAsync(input, token)));
        }

        string version = form.Version;
        if (!Regex.IsMatch(version, @"^\d+(\.\d+){1,2}\z") || !Regex.IsMatch(form.Build, @"^[0-9.]*\z"))
            throw new InvalidDataException("请输入正式版游戏版本和可选的数字构建号");
        var manifest = await Metadata("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", token);
        var match = manifest.GetProperty("versions").EnumerateArray().FirstOrDefault(v => Value(v, "id") == version);
        if (match.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("找不到游戏版本");
        var info = await Metadata(SafeUrl(Value(match, "url"), "piston-meta.mojang.com"), token);
        int java = info.TryGetProperty("javaVersion", out var runtime) ? runtime.GetProperty("majorVersion").GetInt32() : 8;
        var jar = info.GetProperty("downloads").GetProperty("server");
        var vanilla = new Artifact($"Vanilla {version}", SafeUrl(Value(jar, "url"), "piston-data.mojang.com"),
                    jar.GetProperty("size").GetInt64(), Value(jar, "sha1"), java);
        switch (form.Engine)
        {
            case "Vanilla": return vanilla;
            case "Paper":
                var path = $"https://fill.papermc.io/v3/projects/paper/versions/{version}/builds";
                var paper = form.Build.Length > 0 ? await Metadata($"{path}/{form.Build}", token)
                    : (await Metadata(path, token)).EnumerateArray().Where(b => Value(b, "channel") == "STABLE")
                        .OrderByDescending(b => b.GetProperty("id").GetInt32()).FirstOrDefault();
                if (paper.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("无稳定构建，请指定构建号");
                var download = paper.GetProperty("downloads").GetProperty("server:default");
                return new($"Paper {version} #{paper.GetProperty("id")} · {Value(paper, "channel")}",
                    SafeUrl(Value(download, "url"), "fill-data.papermc.io"), download.GetProperty("size").GetInt64(),
                    Value(download.GetProperty("checksums"), "sha256"), java, vanilla);
            case "Fabric":
                const string api = "https://meta.fabricmc.net/v2/versions";
                var loaders = await Metadata($"{api}/loader/{version}", token);
                var loader = loaders.EnumerateArray().Select(x => x.GetProperty("loader"))
                    .FirstOrDefault(x => form.Build.Length == 0 ? x.GetProperty("stable").GetBoolean() : Value(x, "version") == form.Build);
                if (loader.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("找不到匹配的 Fabric Loader");
                var installer = (await Metadata($"{api}/installer", token)).EnumerateArray().First(x => x.GetProperty("stable").GetBoolean());
                string l = Value(loader, "version"), i = Value(installer, "version");
                return new($"Fabric {version} · Loader {l} · Installer {i}",
                    $"{api}/loader/{version}/{l}/{i}/server/jar", 0, null, java, vanilla);
            default: throw new InvalidDataException("不支持此服务端");
        }
    }

    public async Task<Artifact> JavaAsync(int major, CancellationToken token)
    {
        if (major is < 8 or > 99 || !OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new InvalidDataException("自动安装 Temurin 当前支持 Windows x64，请检查 Java 主版本");
        var assets = await Metadata($"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=x64&image_type=jre&os=windows", token);
        if (assets.GetArrayLength() == 0) throw new InvalidDataException("该版本暂无 Windows JRE，请改选版本或指定本机 Java");
        var package = assets[0].GetProperty("binary").GetProperty("package");
        return new(Value(package, "name"), SafeUrl(Value(package, "link"), "github.com"),
            package.GetProperty("size").GetInt64(), Value(package, "checksum"), major);
    }

    private static async Task Verify(string path, Artifact file, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > MaxFile || file.Size > 0 && file.Size != stream.Length)
            throw new InvalidDataException("下载文件大小不符");
        if (file.Digest == null) return;
        var hash = file.Digest.Length == 40 ? await SHA1.HashDataAsync(stream, token) : await SHA256.HashDataAsync(stream, token);
        if (!Convert.ToHexString(hash).Equals(file.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("文件摘要不匹配，已拒绝安装");
    }

    public async Task FetchAsync(Artifact file, string path, Action<string> progress, CancellationToken token)
    {
        if (file.Size > MaxFile || (file.Digest != null && !Regex.IsMatch(file.Digest, @"\A(?:[a-fA-F0-9]{40}|[a-fA-F0-9]{64})\z")))
            throw new InvalidDataException("无效的文件大小或摘要");
        Directory.CreateDirectory(cache);
        var cached = file.Digest == null ? null : LocalPath.Inside(LocalPath.DirectoryPath(cache), file.Digest);
        if (cached != null && File.Exists(cached))
        {
            try
            {
                await Verify(cached, file, token);
                File.Copy(cached, path);
                return;
            }
            catch (InvalidDataException) { File.Delete(cached); }
        }
        if (Path.IsPathFullyQualified(file.Source))
        {
            File.Copy(file.Source, path);
            await Verify(path, file, token);
            return;
        }
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, file.Source);
                request.Headers.UserAgent.ParseAdd("OrbitServerManager/0.3.0 (https://github.com/Alone508/OrbitServerManager)");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                var buffer = new byte[65536];
                int n;
                while ((n = await source.ReadAsync(buffer, token)) > 0)
                {
                    if (dest.Position + n > MaxFile) throw new InvalidDataException("文件超过 1 GiB");
                    await dest.WriteAsync(buffer.AsMemory(0, n), token);
                    progress($"{file.Label} · {dest.Position / 1048576} MiB");
                }
                break;
            }
            catch (Exception ex) when (attempt < 3 && ex is HttpRequestException or IOException)
            {
                File.Delete(path);
                await Task.Delay(attempt * 1000, token);
            }
        }
        await Verify(path, file, token);
        if (cached != null)
        {
            try { File.Copy(path, cached); }
            catch (IOException) { /* A verified download can still be used when the cache is full. */ }
        }
    }
}
