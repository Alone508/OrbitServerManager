using Orbit.Application;
using Orbit.Core;
using System.Text.RegularExpressions;

namespace Orbit.Minecraft;

public sealed class GamePlans : IGamePlans
{
    public Launch Direct(ServerProfile profile) =>
        new(profile.Options.Java, profile.GameDirectory, [
            .. (profile.Options.Jvm ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
            $"-Dfile.encoding={profile.Options.Encoding}",
            $"-Dstdout.encoding={profile.Options.Encoding}",
            $"-Dstderr.encoding={profile.Options.Encoding}",
            "-jar", profile.Entry, "nogui"
        ], profile.Options.Encoding);

    private static readonly Regex Done = new(
        @"^(?:\[Server\]\s*)?(?:\[[\d:., -]+\]\s*)?\[(?:Server thread/INFO|(?:\d{2}:\d{2}:\d{2} )?INFO)\](?:\s*\[[^\]]+\])?:?\s*Done \([\d.,]+s\)!",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public bool Ready(string line) => Done.IsMatch(line);
}
