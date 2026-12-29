using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Orbit.Application;
using Orbit.Core;

namespace Orbit.Platform;

public sealed class LocalPlatform : ILocalPlatform, IRuntimeProbe
{
    public bool PortBusy(int port)
    {
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == port))
            return true;
        // A port reserved by Windows or bound but not yet listening won't appear above.
        if (!OperatingSystem.IsWindows()) return false;
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
        try
        {
            probe.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return false;
        }
        catch (SocketException) { return true; }
    }

    public IChild Start(Launch launch, Action<string, bool> output) => new Child(launch, output);

    private static ProcessStartInfo Prepare(Launch launch)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = launch.Encoding == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(launch.Encoding);
        var start = new ProcessStartInfo(launch.File)
        {
            WorkingDirectory = launch.Directory, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = encoding, StandardOutputEncoding = encoding, StandardErrorEncoding = encoding
        };
        foreach (var arg in launch.Arguments) start.ArgumentList.Add(arg);
        return start;
    }

    private sealed class Child : IChild
    {
        private readonly Process process;
        public int Id => process.Id;
        public Task<int> Completion { get; }

        public Child(Launch launch, Action<string, bool> output)
        {
            process = Process.Start(Prepare(launch)) ?? throw new IOException("进程启动失败");
            process.StandardInput.AutoFlush = true;
            Completion = ObserveAsync(output);
        }

        private async Task<int> ObserveAsync(Action<string, bool> output)
        {
            var stdout = PumpAsync(process.StandardOutput, false, output);
            var stderr = PumpAsync(process.StandardError, true, output);
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode;
        }

        private static async Task PumpAsync(StreamReader reader, bool error, Action<string, bool> output)
        {
            char[] buffer = new char[2048];
            var line = new StringBuilder();
            int read;
            while ((read = await reader.ReadAsync(buffer)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] is '\r' or '\n')
                    {
                        if (line.Length > 0) output(line.ToString(), error);
                        line.Clear();
                    }
                    else if (line.Length < 4096) line.Append(buffer[i]);
                }
            }
            if (line.Length > 0) output(line.ToString(), error);
        }

        public Task WriteAsync(string input, CancellationToken token) =>
            process.StandardInput.WriteLineAsync(input.AsMemory(), token);

        public void Dispose() => process.Dispose();
    }

    public static string ParseJavaVersion(string output)
    {
        // JVM options and warnings may precede the version on stderr.
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries))
            if (line.StartsWith("java version \"", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("openjdk version \"", StringComparison.OrdinalIgnoreCase))
                return line;
        throw new InvalidDataException("未能识别 Java 版本");
    }

    public async Task<RuntimeInfo> DetectAsync(string kind, string path, CancellationToken token)
    {
        bool java = kind == "java";
        var names = java ? new[] { "java" } : new[] { "python", "python3" };
        if (OperatingSystem.IsWindows()) names = names.Select(x => x + ".exe").ToArray();
        if (string.IsNullOrWhiteSpace(path))
        {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Where(x => Path.IsPathFullyQualified(x) && !x.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase));
            var home = Environment.GetEnvironmentVariable(java ? "JAVA_HOME" : "VIRTUAL_ENV");
            if (!string.IsNullOrEmpty(home))
                dirs = dirs.Prepend(Path.Combine(home, !java && OperatingSystem.IsWindows() ? "Scripts" : "bin"));
            path = dirs.SelectMany(d => names.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists)
                ?? throw new InvalidDataException($"找不到 {kind}，请指定解释器路径");
        }
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !names.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"请指定可信的 {kind} 可执行文件绝对路径");

        async Task<string> Probe(params string[] args)
        {
            var start = Prepare(new(path, AppContext.BaseDirectory, args, "utf-8"));
            using var proc = Process.Start(start) ?? throw new IOException("无法探测运行时");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var stdout = proc.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = proc.StandardError.ReadToEndAsync(timeout.Token);
                await proc.WaitForExitAsync(timeout.Token);
                var text = ((await stdout) + "\n" + (await stderr)).Trim();
                if (proc.ExitCode != 0) throw new InvalidDataException($"{kind} 探测失败：{text.Split('\n').LastOrDefault()}");
                return text;
            }
            catch (OperationCanceledException)
            {
                if (!proc.HasExited) proc.Kill(true); // Only this short-lived version probe.
                throw new TimeoutException($"{kind} 探测超时");
            }
        }

        if (java) return new(path, ParseJavaVersion(await Probe("-version")));
        var python = await Probe("--version");
        var mcdr = await Probe("-B", "-m", "mcdreforged", "-V");
        if (!Regex.IsMatch(mcdr, @"MCDReforged 2\.(1[3-9]|[2-9]\d)\."))
            throw new InvalidDataException("需要 MCDReforged 2.13 或以上的 2.x 版本");
        return new(path, python, mcdr);
    }
}
