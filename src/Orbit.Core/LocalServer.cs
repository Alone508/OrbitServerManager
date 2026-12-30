namespace Orbit.Core;

public record ImportOptions(string Root, string Jar = "", string Java = "", string Python = "",
    string Config = "config.yml", string Permission = "permission.yml", string Encoding = "utf-8", string Jvm = "");

public record ServerProfile(string Id, ImportOptions Options, string GameDirectory, Mode Mode,
    string Entry, string Handler, string Fingerprint, bool BasicConsole, int Port)
{
    public string Name => new DirectoryInfo(Options.Root).Name;
}

public record RuntimeInfo(string Path, string Version, string? Mcdr = null);
public record Launch(string File, string Directory, string[] Arguments, string Encoding);
public enum Signal { None, WrapperReady, Spawned, Ready, Stopped, Failed }
public record ConsoleLine(long Sequence, string Source, string Text);
public record LiveState(string Id, string Name, Mode Mode, string Wrapper, string Game,
    long Generation, string Directory, int? Pid);
