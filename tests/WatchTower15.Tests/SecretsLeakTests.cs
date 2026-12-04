using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using WatchTower15.Internal;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C5: no credential in any print of a client or its options (D6).</summary>
public class SecretsLeakTests
{
    private static readonly string[] Credentials = { Keys.ApiKey(), Keys.Metrics(), Keys.Logs() };

    private static WatchTower15Client Client() => new(new WatchTower15ClientOptions
    {
        ApiKey = Credentials[0],
        MetricsToken = Credentials[1],
        LogsToken = Credentials[2],
        ApiUrl = new Uri("http://127.0.0.1:9/v1"),
    });

    [Fact]
    public void C5ToStringShowsMaskedFormsOnly()
    {
        var described = Client().ToString();
        AssertNoCredential(described);
        Assert.Contains("ApiKey = wt15ak_…", described, StringComparison.Ordinal);
        Assert.Contains("MetricsToken = wt15ms_…bbbb", described, StringComparison.Ordinal);
        Assert.Contains("LogsToken = wt15ls_…cccc", described, StringComparison.Ordinal);
    }

    [Fact]
    public void C5TheOptionsToStringIsMaskedToo()
    {
        var options = new WatchTower15ClientOptions
        {
            ApiKey = Credentials[0],
            MetricsToken = " " + Credentials[1],
            LogsToken = "not a credential at all",
            ApiUrl = new Uri("https://user:secret-pass@example.com"),
        };
        var described = options.ToString();
        AssertNoCredential(described);
        Assert.DoesNotContain("not a credential", described, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-pass", described, StringComparison.Ordinal);
        Assert.Contains("LogsToken = …", described, StringComparison.Ordinal);
    }

    [Fact]
    public void C5JsonSerializingTheClientShowsNoCredential()
    {
#pragma warning disable IL2026, IL3050 // the test serialises by reflection on purpose: what a caller's logger or a debugger dump would do
        var json = JsonSerializer.Serialize(Client());
#pragma warning restore IL2026, IL3050
        AssertNoCredential(json);
    }

    [Fact]
    public void C5AReflectionWalkOfThePublicMembersFindsNoCredential()
    {
        var client = Client();
        var seen = new List<string>();
        foreach (var property in typeof(WatchTower15Client).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var value = property.GetValue(client);
            seen.Add(property.Name + "=" + value);
            AssertNoCredential(value?.ToString() ?? string.Empty);
        }

        foreach (var field in typeof(WatchTower15Client).GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
        {
            AssertNoCredential(field.GetValue(client)?.ToString() ?? string.Empty);
        }

        Assert.NotEmpty(seen);
        Assert.DoesNotContain(typeof(WatchTower15Client).GetMethods(BindingFlags.Public | BindingFlags.Instance), m => m.ReturnType == typeof(Secret));
    }

    [Fact]
    public void C5TheDebuggerSeesMaskedFormsAndNoSecretsField()
    {
        Assert.Equal("{ToString(),nq}", typeof(WatchTower15Client).GetCustomAttribute<DebuggerDisplayAttribute>()?.Value);
        Assert.Equal("{ToString(),nq}", typeof(Secret).GetCustomAttribute<DebuggerDisplayAttribute>()?.Value);
        var core = typeof(WatchTower15Client).GetProperty("Core", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(DebuggerBrowsableState.Never, core.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State);
        foreach (var field in typeof(ClientCore).GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Where(f => f.FieldType == typeof(Secret)))
        {
            Assert.Equal(DebuggerBrowsableState.Never, field.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State);
        }

        Assert.Equal("wt15ls_…cccc", new Secret(Credentials[2]).ToString());
#pragma warning disable SYSLIB0050 // the test reads that nothing is marked [Serializable] (D6)
        Assert.False(typeof(WatchTower15Client).IsSerializable);
        Assert.False(typeof(WatchTower15ClientOptions).IsSerializable);
#pragma warning restore SYSLIB0050
    }

    private static void AssertNoCredential(string text)
    {
        foreach (var credential in Credentials)
        {
            Assert.DoesNotContain(credential, text, StringComparison.Ordinal);
            Assert.DoesNotContain(credential.Substring(7, 40), text, StringComparison.Ordinal);
        }
    }
}
