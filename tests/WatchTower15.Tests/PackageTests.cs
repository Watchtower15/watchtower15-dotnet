using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>
/// §9.4 P1 and P2 (D5, D27): the three packages the 10.0 core cell packs into <c>WT15_SDK_PACK_DIR</c> before its tests (the recipe sets it; skipped
/// anywhere else): a <c>.nupkg</c> and a <c>.snupkg</c> each, the dependencies per target framework exactly D5's lists at Directory.Packages.props'
/// versions, both assets with their XML docs, the README, the icon and MIT, and every assembly strong-named with the SDK's key.
/// </summary>
public class PackageTests
{
    private static readonly string[] Ids = ["WatchTower15", "WatchTower15.Extensions.Hosting", "WatchTower15.Serilog"];
    private static readonly string[] Frameworks = ["net10.0", "netstandard2.0"];

    private static string PackDir()
    {
        var dir = Environment.GetEnvironmentVariable("WT15_SDK_PACK_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            Assert.Skip("WT15_SDK_PACK_DIR is not set: the package checks run in the 10.0 core cell, after its pack.");
        }

        return dir!;
    }

    private static string Nupkg(string id, string extension = "nupkg") => Path.Combine(PackDir(), $"{id}.{SdkInfo.Version}.{extension}");

    private static XElement Nuspec(ZipArchive package, string id)
    {
        var entry = package.GetEntry(id + ".nuspec");
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        return XDocument.Load(stream).Root!;
    }

    private static XElement Child(XElement parent, string name) => parent.Elements().Single(e => e.Name.LocalName == name);

    /// <summary>The versions Directory.Packages.props pins, by package id (the folder holding WatchTower15.slnx).</summary>
    private static Dictionary<string, string> Pinned()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WatchTower15.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return XDocument.Load(Path.Combine(dir!.FullName, "Directory.Packages.props")).Descendants("PackageVersion")
            .ToDictionary(e => (string)e.Attribute("Include")!, e => (string)e.Attribute("Version")!, StringComparer.Ordinal);
    }

    /// <summary>D5's runtime dependencies, per package and target framework, at their pinned versions; the SDK's own at its version.</summary>
    private static Dictionary<string, string> Expected(string id, string framework)
    {
        var pinned = Pinned();
        string[] names = (id, framework) switch
        {
            ("WatchTower15", "net10.0") => ["Microsoft.Extensions.Logging.Abstractions"],
            ("WatchTower15", _) => ["Microsoft.Extensions.Logging.Abstractions", "System.Text.Json", "System.Threading.Channels", "Microsoft.Bcl.AsyncInterfaces", "Microsoft.Bcl.TimeProvider"],
            ("WatchTower15.Extensions.Hosting", _) => ["Microsoft.Extensions.Hosting.Abstractions", "Microsoft.Extensions.Logging", "Microsoft.Extensions.Options.ConfigurationExtensions", "Microsoft.Extensions.Configuration.Binder"],
            _ => ["Serilog"],
        };
        var expected = names.ToDictionary(n => n, n => pinned[n], StringComparer.Ordinal);
        if (id != "WatchTower15")
        {
            expected["WatchTower15"] = SdkInfo.Version;
        }

        return expected;
    }

    [Fact]
    public void P1ThreePackagesAndTheirSymbols()
    {
        var files = Directory.GetFiles(PackDir()).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        var expected = Ids.SelectMany(id => new[] { $"{id}.{SdkInfo.Version}.nupkg", $"{id}.{SdkInfo.Version}.snupkg" }).Order(StringComparer.Ordinal);
        Assert.Equal(string.Join(" ", expected), string.Join(" ", files));
        foreach (var id in Ids)
        {
            using var symbols = ZipFile.OpenRead(Nupkg(id, "snupkg"));
            foreach (var framework in Frameworks)
            {
                Assert.NotNull(symbols.GetEntry($"lib/{framework}/{id}.pdb"));
            }
        }
    }

    [Fact]
    public void P2DependenciesPerFrameworkAreD5s()
    {
        foreach (var id in Ids)
        {
            using var package = ZipFile.OpenRead(Nupkg(id));
            var groups = Child(Child(Nuspec(package, id), "metadata"), "dependencies").Elements().ToArray();
            Assert.Equal(".NETStandard2.0 net10.0", string.Join(" ", groups.Select(g => (string)g.Attribute("targetFramework")!).Order(StringComparer.Ordinal)));
            foreach (var group in groups)
            {
                var framework = (string)group.Attribute("targetFramework")! == "net10.0" ? "net10.0" : "netstandard2.0";
                var actual = group.Elements().ToDictionary(d => (string)d.Attribute("id")!, d => (string)d.Attribute("version")!, StringComparer.Ordinal);
                var expected = Expected(id, framework);
                Assert.Equal(
                    string.Join(" ", expected.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "@" + p.Value)),
                    string.Join(" ", actual.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "@" + p.Value)));
            }
        }
    }

    [Fact]
    public void P2ContentsAndMetadata()
    {
        foreach (var id in Ids)
        {
            using var package = ZipFile.OpenRead(Nupkg(id));
            var lib = package.Entries.Select(e => e.FullName).Where(n => n.StartsWith("lib/", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
            var expected = Frameworks.Order(StringComparer.Ordinal).SelectMany(f => new[] { $"lib/{f}/{id}.dll", $"lib/{f}/{id}.xml" });
            Assert.Equal(string.Join(" ", expected), string.Join(" ", lib));
            Assert.NotNull(package.GetEntry("README.md"));
            Assert.NotNull(package.GetEntry("icon.png"));
            var metadata = Child(Nuspec(package, id), "metadata");
            Assert.Equal(id, Child(metadata, "id").Value);
            Assert.Equal(SdkInfo.Version, Child(metadata, "version").Value);
            Assert.Equal("WatchTower15", Child(metadata, "authors").Value);
            var license = Child(metadata, "license");
            Assert.Equal("expression", (string?)license.Attribute("type"));
            Assert.Equal("MIT", license.Value);
            Assert.Equal("README.md", Child(metadata, "readme").Value);
            Assert.Equal("icon.png", Child(metadata, "icon").Value);
            Assert.Equal("https://developer.watchtower15.com/sdks/dotnet/", Child(metadata, "projectUrl").Value);
            var repository = Child(metadata, "repository");
            Assert.Equal("git", (string?)repository.Attribute("type"));
            Assert.Equal("https://github.com/watchtower15/watchtower15-dotnet", (string?)repository.Attribute("url"));
            Assert.Matches("^[0-9a-f]{40}$", (string?)repository.Attribute("commit") ?? string.Empty);
            Assert.False(string.IsNullOrWhiteSpace(Child(metadata, "description").Value));
        }
    }

    [Fact]
    public void P2EveryAssemblyIsStrongNamedWithTheSdksKey()
    {
        var token = Convert.ToHexString(typeof(WatchTower15Client).Assembly.GetName().GetPublicKeyToken()!);
        Assert.Equal(16, token.Length);
        foreach (var id in Ids)
        {
            using var package = ZipFile.OpenRead(Nupkg(id));
            foreach (var framework in Frameworks)
            {
                using var bytes = new MemoryStream();
                using (var entry = package.GetEntry($"lib/{framework}/{id}.dll")!.Open())
                {
                    entry.CopyTo(bytes);
                }

                bytes.Position = 0;
                using var pe = new PEReader(bytes);
                Assert.True((pe.PEHeaders.CorHeader!.Flags & CorFlags.StrongNameSigned) != 0, $"{id} {framework} is not strong-name signed");
                var reader = pe.GetMetadataReader();
                var name = reader.GetAssemblyDefinition().GetAssemblyName();
                Assert.Equal(id, name.Name);
                Assert.Equal(token, Convert.ToHexString(name.GetPublicKeyToken()!));
            }
        }
    }
}
