namespace Orbit.Core;

public record NewServer(string Root, string Engine, string Version, string Build, string Jar, int Port,
    int Memory, string Java, int DownloadJava, string Python, string Mcdr, string Handler, string Jvm);

public record Artifact(string Label, string Source, long Size, string? Digest, int Java = 0, Artifact? BaseServer = null);
public record InstallPlan(NewServer Form, Artifact? Core, Artifact? Runtime, string Preview);
public record Edit(string Action, string Path, string Content);
public record Change(string Path, string? Before, byte[]? After, string Preview, string? MoveTo = null);
