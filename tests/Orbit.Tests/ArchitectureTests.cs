using System.Xml.Linq;
using Xunit;

namespace Orbit.Tests;

public class ArchitectureTests
{
    [Fact]
    public void ProductionProjectsRespectReferenceBoundaries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Orbit.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.GetFiles(Path.Combine(root.FullName, "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.Equal(11, files.Length);
        foreach (var file in files)
        {
            var project = Path.GetFileNameWithoutExtension(file);
            string[] allowed = project switch
            {
                "Orbit.Core" or "Orbit.Contracts" => [],
                "Orbit.Application" => ["Orbit.Core"],
                "Orbit.Client" => ["Orbit.Contracts"],
                "Orbit.Desktop" => ["Orbit.Client", "Orbit.Contracts"],
                "Orbit.Agent" => ["Orbit.Core", "Orbit.Contracts", "Orbit.Application", "Orbit.Platform",
                    "Orbit.Infrastructure", "Orbit.Providers", "Orbit.Minecraft", "Orbit.MCDR"],
                _ => ["Orbit.Core", "Orbit.Application"]
            };
            foreach (var reference in XDocument.Load(file).Descendants("ProjectReference"))
                Assert.Contains(Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value), allowed);
        }
    }
}
