using System.Text.RegularExpressions;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>
/// §9.4 P5 (D35): the Trusted Publishing workflow read as text. nuget.org's policy (P.3) names the file <c>build.yml</c> of
/// watchtower15/watchtower15-dotnet, no environment, the profile <c>watchtower15</c>; the split publishes <c>dotnet/.github/workflows/build.yml</c> as
/// that repository's own.
/// </summary>
public class PublishWorkflowTests
{
    internal const string FileName = "build.yml";
    private const string Profile = "watchtower15";
    private const string Pack = "dotnet pack WatchTower15.slnx -c Release -p:PackageOutputPath=\"${GITHUB_WORKSPACE}/out\" -p:ContinuousIntegrationBuild=true -p:WarningsAsErrors=NU1901%3BNU1902%3BNU1903%3BNU1904";
    private const string PushTail = " --api-key ${{ steps.login.outputs.NUGET_API_KEY }} --source https://api.nuget.org/v3/index.json --skip-duplicate";
    private static readonly string[] Packages = ["WatchTower15", "WatchTower15.Extensions.Hosting", "WatchTower15.Serilog"];

    private static string[] Lines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WatchTower15.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var workflows = Path.Combine(dir!.FullName, ".github", "workflows");
        Assert.Equal(FileName, string.Join(" ", Directory.GetFiles(workflows).Select(Path.GetFileName)));
        return File.ReadAllLines(Path.Combine(workflows, FileName));
    }

    /// <summary>The lines of a YAML block: those after <paramref name="key"/>'s line indented deeper than it, comments left out.</summary>
    private static string[] Block(string[] lines, string key)
    {
        var at = Array.FindIndex(lines, l => l.Trim() == key);
        Assert.True(at >= 0, key + " is missing");
        var indent = lines[at].Length - lines[at].TrimStart().Length;
        return lines.Skip(at + 1)
            .TakeWhile(l => l.Trim().Length == 0 || l.Trim().StartsWith('#') || l.Length - l.TrimStart().Length > indent)
            .Where(l => l.Trim().Length > 0 && !l.Trim().StartsWith('#'))
            .Select(l => l.Trim())
            .ToArray();
    }

    private static int IndexOf(string[] lines, string text)
    {
        var at = Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal));
        Assert.True(at >= 0, text + " is missing");
        return at;
    }

    [Fact]
    public void P5TheTriggersAreTheTagAndADispatch()
    {
        var lines = Lines();
        Assert.Equal("push: tags: - 'v*' workflow_dispatch:", string.Join(" ", Block(lines, "on:")));
        Assert.DoesNotContain(lines, l => l.Contains("pull_request", StringComparison.Ordinal));
        Assert.Equal("group: publish-${{ github.ref }} cancel-in-progress: false", string.Join(" ", Block(lines, "concurrency:")));
    }

    [Fact]
    public void P5PermissionsAreExactlyReadAndTheOidcToken()
    {
        var lines = Lines();
        Assert.Single(lines, l => l.Trim().StartsWith("permissions:", StringComparison.Ordinal));
        Assert.Equal("contents: read id-token: write", string.Join(" ", Block(lines, "permissions:")));
        // P.3 recorded no environment.
        Assert.DoesNotContain(lines, l => l.Trim().StartsWith("environment:", StringComparison.Ordinal));
    }

    [Fact]
    public void P5TheTagIsCheckedAgainstTheVersionBeforeThePack()
    {
        var lines = Lines();
        var check = IndexOf(lines, "Directory.Build.props");
        Assert.True(check < IndexOf(lines, Pack));
        Assert.Contains("<Version>", lines[check], StringComparison.Ordinal);
        Assert.Contains(lines.Skip(check), l => l.Contains("if [ \"${GITHUB_REF_NAME}\" != \"v${version}\" ]; then", StringComparison.Ordinal));
    }

    [Fact]
    public void P5LoginAfterThePackThenThreePushesCoreFirst()
    {
        var lines = Lines();
        var pack = IndexOf(lines, Pack);
        var login = IndexOf(lines, "uses: NuGet/login@v1");
        Assert.True(pack < login);
        Assert.Equal("id: login with: user: " + Profile, string.Join(" ", lines.Skip(login + 1).Take(3).Select(l => l.Trim())));
        var pushes = lines.Select((l, i) => (Line: l.Trim(), Index: i)).Where(p => p.Line.StartsWith("dotnet nuget push", StringComparison.Ordinal)).ToArray();
        Assert.Equal(
            string.Join("\n", Packages.Select(p => $"dotnet nuget push \"out/{p}.${{VERSION}}.nupkg\"" + PushTail)),
            string.Join("\n", pushes.Select(p => p.Line)));
        Assert.All(pushes, p => Assert.True(p.Index > login));
    }

    [Fact]
    public void P5ActionsArePinnedAndNothingSecretIsNamed()
    {
        var lines = Lines();
        var uses = lines.Select(l => l.Trim()).Where(l => l.StartsWith("- uses:", StringComparison.Ordinal) || l.StartsWith("uses:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, uses.Length);
        Assert.Matches(new Regex(@"^- uses: actions/checkout@[0-9a-f]{40} # v\d+\.\d+\.\d+$"), uses[0]);
        Assert.Matches(new Regex(@"^- uses: actions/setup-dotnet@[0-9a-f]{40} # v\d+\.\d+\.\d+$"), uses[1]);
        Assert.Equal("- uses: NuGet/login@v1", uses[2]);
        Assert.Equal("global-json-file: global.json", lines[IndexOf(lines, "actions/setup-dotnet@") + 2].Trim());
        Assert.DoesNotContain(lines, l => l.Contains("secrets.", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => Regex.IsMatch(l, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+\.[A-Za-z]{2,}"));
    }
}
