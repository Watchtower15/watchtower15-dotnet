using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>The tests that set the process's <c>WT15_*</c> variables: one collection, run alone, so no other test reads them half-set.</summary>
[CollectionDefinition(nameof(EnvironmentTestGroup), DisableParallelization = true)]
public sealed class EnvironmentTestGroup
{
}

/// <summary>§9.2 C2: <see cref="WatchTower15Client.FromEnvironment"/>.</summary>
[Collection(nameof(EnvironmentTestGroup))]
public sealed class EnvironmentTests : IDisposable
{
    private static readonly string[] Variables = { "WT15_API_KEY", "WT15_METRICS_TOKEN", "WT15_LOGS_TOKEN", "WT15_API_URL", "WT15_INGEST_URL" };

    public EnvironmentTests() => Clear();

    public void Dispose() => Clear();

    [Fact]
    public void C2TheFiveVariablesAreRead()
    {
        Environment.SetEnvironmentVariable("WT15_API_KEY", Keys.ApiKey());
        Environment.SetEnvironmentVariable("WT15_METRICS_TOKEN", Keys.Metrics());
        Environment.SetEnvironmentVariable("WT15_LOGS_TOKEN", Keys.Logs());
        Environment.SetEnvironmentVariable("WT15_API_URL", "http://127.0.0.1:48009/v1/");
        Environment.SetEnvironmentVariable("WT15_INGEST_URL", "http://localhost:48009");
        var client = WatchTower15Client.FromEnvironment();
        Assert.Equal("http://127.0.0.1:48009/v1", client.Core.ApiUrl);
        Assert.Equal("http://localhost:48009", client.Core.IngestUrl);
        var described = client.ToString();
        Assert.Contains("ApiKey = wt15ak_…", described, StringComparison.Ordinal);
        Assert.Contains("MetricsToken = wt15ms_…bbbb", described, StringComparison.Ordinal);
        Assert.Contains("LogsToken = wt15ls_…cccc", described, StringComparison.Ordinal);
    }

    [Fact]
    public void C2AnEmptyVariableIsNotGiven()
    {
        Environment.SetEnvironmentVariable("WT15_API_KEY", Keys.ApiKey());
        Environment.SetEnvironmentVariable("WT15_METRICS_TOKEN", " \n");
        Environment.SetEnvironmentVariable("WT15_API_URL", " ");
        var client = WatchTower15Client.FromEnvironment();
        Assert.False(client.Core.Has(Internal.CredentialKind.MetricsToken));
        Assert.Equal("https://rest.watchtower15.com/v1", client.Core.ApiUrl);
    }

    [Fact]
    public void C2ACredentialWithASpaceAndANewlineAroundItIsTrimmedThenChecked()
    {
        Environment.SetEnvironmentVariable("WT15_METRICS_TOKEN", " " + Keys.Metrics() + "\n");
        Environment.SetEnvironmentVariable("WT15_LOGS_TOKEN", "\n" + Keys.Logs() + "\n");
        Assert.Contains("MetricsToken = wt15ms_…bbbb", WatchTower15Client.FromEnvironment().ToString(), StringComparison.Ordinal);
        Environment.SetEnvironmentVariable("WT15_METRICS_TOKEN", " wt15ms_" + new string('b', 63) + "\n");
        var e = Assert.Throws<ClientConfigurationException>(() => WatchTower15Client.FromEnvironment());
        Assert.Contains("`MetricsToken`", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void C2ConfigureWins()
    {
        Environment.SetEnvironmentVariable("WT15_METRICS_TOKEN", Keys.Metrics('3'));
        Environment.SetEnvironmentVariable("WT15_API_URL", "https://example.com/v1");
        var client = WatchTower15Client.FromEnvironment(o =>
        {
            o.MetricsToken = Keys.Metrics('4');
            o.ApiUrl = new Uri("http://localhost:8080/v1");
        });
        Assert.Contains("MetricsToken = wt15ms_…4444", client.ToString(), StringComparison.Ordinal);
        Assert.Equal("http://localhost:8080/v1", client.Core.ApiUrl);
    }

    [Fact]
    public void C2ABadUrlVariableIsRefusedNamingItsOption()
    {
        Environment.SetEnvironmentVariable("WT15_INGEST_URL", "not a url");
        var e = Assert.Throws<ClientConfigurationException>(() => WatchTower15Client.FromEnvironment());
        Assert.Contains("`IngestUrl`", e.Message, StringComparison.Ordinal);
    }

    private static void Clear()
    {
        foreach (var name in Variables)
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }
}
