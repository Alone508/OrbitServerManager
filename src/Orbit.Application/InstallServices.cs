using Orbit.Core;

namespace Orbit.Application;

public interface IDownloads
{
    Task<Artifact> ServerAsync(NewServer form, CancellationToken token);
    Task<Artifact> JavaAsync(int major, CancellationToken token);
    Task FetchAsync(Artifact file, string path, Action<string> progress, CancellationToken token);
}

public interface IMcdrTools
{
    Task<string> InstallAsync(NewServer form, string root, string environment, string java,
        string[] arguments, Action<string> progress, CancellationToken token);
    string Read(ServerProfile profile, string file);
    Task<Change> PreviewAsync(ServerProfile profile, Edit edit, CancellationToken token);
    Task<ServerProfile> ApplyAsync(ServerProfile profile, Change change, ImportService imports,
        Func<ServerProfile, Task> save, CancellationToken token);
}
