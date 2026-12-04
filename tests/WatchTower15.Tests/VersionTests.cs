using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace WatchTower15.Tests;

public class VersionTests
{
    // The folder holding WatchTower15.slnx is dotnet/ (the public repository's root), whose Directory.Build.props holds the one <Version>.
    private static string ManifestVersion()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WatchTower15.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return XDocument.Load(Path.Combine(dir!.FullName, "Directory.Build.props")).Descendants("Version").Single().Value;
    }

    [Fact]
    public void SdkInfoVersionIsTheManifests() => Assert.Equal(SdkInfo.Version, ManifestVersion());

    [Fact]
    public void TheVersionIsXYZ() => Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), SdkInfo.Version);
}
