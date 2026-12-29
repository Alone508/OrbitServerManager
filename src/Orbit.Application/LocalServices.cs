using Orbit.Core;

namespace Orbit.Application;

public interface IRuntimeProbe
{
    Task<RuntimeInfo> DetectAsync(string kind, string path, CancellationToken token);
}

public interface IGamePlans
{
    Launch Direct(ServerProfile profile);
    bool Ready(string line);
}

public interface IWrapperPlans
{
    ServerProfile Inspect(ImportOptions options);
    Launch Start(ServerProfile profile, bool wrapperOnly, string scratch);
    Signal Parse(string line);
    string Command(string operation, bool stopped);
}

public interface IServerRegistry
{
    Task<IReadOnlyList<(ServerProfile Profile, bool Interrupted)>> ReadAsync(CancellationToken token);
    Task SaveAsync(ServerProfile profile, bool active, CancellationToken token);
}

public interface IChild : IDisposable
{
    int Id { get; }
    Task<int> Completion { get; }
    Task WriteAsync(string input, CancellationToken token);
}

public interface ILocalPlatform
{
    IChild Start(Launch launch, Action<string, bool> output);
    bool PortBusy(int port);
}

public static class LocalPath
{
    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string DirectoryPath(string input)
    {
        if (!Path.IsPathFullyQualified(input)) throw new InvalidDataException("请输入绝对目录路径");
        var dir = new DirectoryInfo(input);
        if (!dir.Exists || dir.Parent == null) throw new InvalidDataException("请选择存在的非根目录");
        for (var part = dir; part != null; part = part.Parent)
            if (part.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("目录包含链接或联接，请使用实际路径");
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }

    public static bool Contains(string root, string path) =>
        root.Equals(path, Comparison) || path.StartsWith(root + Path.DirectorySeparatorChar, Comparison);

    public static string Inside(string root, string path)
    {
        var full = Path.GetFullPath(path, root);
        if (!Contains(root, full)) throw new InvalidDataException("路径超出实例目录");
        for (var part = full; part != null && !part.Equals(root, Comparison); part = Path.GetDirectoryName(part))
        {
            if (new FileInfo(part).LinkTarget != null ||
                (Path.Exists(part) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidDataException("不支持链接文件或目录联接");
        }
        return full;
    }

    public static string Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 512 * 1024) throw new InvalidDataException($"找不到或文件过大：{info.Name}");
        return File.ReadAllText(path);
    }
}
