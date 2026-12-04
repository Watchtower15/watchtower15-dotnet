using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WatchTower15.Metrics;
using WatchTower15.Tests.Support;
using Xunit;
using static WatchTower15.Extensions.Hosting.Tests.HostTestSupport;

namespace WatchTower15.Extensions.Hosting.Tests;

/// <summary>§9.5 F1, F3, F7, F8: <c>AddWatchTower15</c>'s options, the section and the variables, the per-credential checks, FailFast and the allow-list (D20).</summary>
public class OptionsTests
{
    /// <summary>A worker host with the section's values, the client's transport the given handler and the clock a fake one (so no loop runs by itself).</summary>
    private static (IHost Host, RecordingHandler Handler, CapturingProvider Logs) Host(
        Dictionary<string, string?> section, Action<WatchTower15Options>? configure = null, string? json = null)
    {
        var handler = new RecordingHandler((request, _) => Answer(request));
        var logs = new CapturingProvider();
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(section.ToDictionary(e => "WatchTower15:" + e.Key, e => e.Value));
        if (json is not null)
        {
            builder.Configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        }

        builder.Logging.AddProvider(logs);
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_798_761_610)));
        builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"), o =>
        {
            o.Transport = handler;
            configure?.Invoke(o);
        });
        return (builder.Build(), handler, logs);
    }

    [Fact]
    public async Task F1TheSectionThenTheVariablesTheSectionWinningAndSingletons()
    {
        using var variables = Environment(
            ("WT15_API_KEY", Keys.ApiKey('b')),
            ("WT15_METRICS_TOKEN", Keys.Metrics('e')),
            ("WT15_INGEST_URL", "https://ingest.example.test"));
        var (host, handler, _) = Host(new Dictionary<string, string?>
        {
            ["ApiKey"] = Keys.ApiKey('a'),
            ["ApiUrl"] = "https://rest.example.test/v1",
            ["MaxRetries"] = "1",
            ["AppInfo"] = "acme-billing/2.1",
            ["Metrics:AllowList:orders.shipped"] = "count",
        });
        using (host)
        {
            var client = host.Services.GetRequiredService<WatchTower15Client>();
            Assert.Same(client, host.Services.GetRequiredService<WatchTower15Client>());
            var aggregator = host.Services.GetRequiredService<WatchTower15Aggregator>();
            Assert.Same(aggregator, host.Services.GetRequiredService<WatchTower15Aggregator>());
            Assert.Contains("MaxRetries = 1", client.ToString(), StringComparison.Ordinal);
            Assert.EndsWith(" acme-billing/2.1", client.UserAgent, StringComparison.Ordinal);

            await client.MeAsync(cancellationToken: Ct);
            var me = handler.Requests[^1];
            Assert.Equal("https://rest.example.test/v1/me", me.Url.ToString());
            Assert.Equal("Bearer " + Keys.ApiKey('a'), me.Header("Authorization"));

            aggregator.Increment("orders.shipped");
            await aggregator.FlushAsync(final: true, Ct);
            var push = handler.Requests[^1];
            Assert.Equal("https://ingest.example.test/api/metric-sources/ingest", push.Url.ToString());
            Assert.Equal("Bearer " + Keys.Metrics('e'), push.Header("Authorization"));
        }
    }

    [Fact]
    public async Task F3AMalformedTokenIsNamedOnceMaskedAndDroppedFailFastRefusesTheStartAndNoMetricsTokenDisablesTheAggregator()
    {
        using var variables = Environment();
        const string malformed = "wt15ls_this-is-not-a-token";
        var values = new Dictionary<string, string?>
        {
            ["MetricsToken"] = Keys.Metrics(),
            ["LogsToken"] = malformed,
            ["IngestUrl"] = "https://ingest.example.test",
            ["Metrics:AllowList:orders.shipped"] = "count",
        };
        var (host, handler, logs) = Host(values);
        using (host)
        {
            await host.StartAsync(Ct);
            var client = host.Services.GetRequiredService<WatchTower15Client>();
            var aggregator = host.Services.GetRequiredService<WatchTower15Aggregator>();
            var errors = logs.Records.Where(r => r.Level == LogLevel.Error).ToArray();
            var error = Assert.Single(errors);
            Assert.Equal("WatchTower15.Hosting", error.Category);
            Assert.Contains("LogsToken", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(malformed, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("this-is-not", client.ToString(), StringComparison.Ordinal);

            aggregator.Increment("orders.shipped");
            Assert.Equal(1, (await aggregator.FlushAsync(final: true, Ct)).BucketsSent);
            Assert.Equal("Bearer " + Keys.Metrics(), handler.Requests[^1].Header("Authorization"));
            await host.StopAsync(Ct);
        }

        var (strict, _, _) = Host(values, o => o.FailFast = true);
        using (strict)
        {
            var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => strict.StartAsync(Ct));
            Assert.Contains("LogsToken", refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(malformed, refused.Message, StringComparison.Ordinal);
        }

        var (noToken, noTokenHandler, _) = Host(new Dictionary<string, string?> { ["Metrics:AllowList:orders.shipped"] = "count" });
        using (noToken)
        {
            var aggregator = noToken.Services.GetRequiredService<WatchTower15Aggregator>();
            Assert.False(aggregator.IsEnabled);
            aggregator.Increment("orders.shipped");
            Assert.Equal("disabled", (await aggregator.FlushAsync(final: true, Ct)).Status);
            Assert.Empty(noTokenHandler.Requests);
        }
    }

    [Fact]
    public async Task F3AnyOtherRefusedValueIsNamedAndLeftAtItsDefault()
    {
        using var variables = Environment();
        var (host, _, logs) = Host(new Dictionary<string, string?>
        {
            ["MetricsToken"] = Keys.Metrics(),
            ["ApiUrl"] = "http://rest.example.test/v1",
            ["MaxRetries"] = "99",
        });
        using (host)
        {
            var client = host.Services.GetRequiredService<WatchTower15Client>();
            Assert.Contains("ApiUrl = https://rest.watchtower15.com/v1", client.ToString(), StringComparison.Ordinal);
            Assert.Contains("MaxRetries = 2", client.ToString(), StringComparison.Ordinal);
            var errors = logs.Records.Where(r => r.Level == LogLevel.Error).Select(r => r.Message).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.Contains(errors, m => m.Contains("`ApiUrl`", StringComparison.Ordinal));
            Assert.Contains(errors, m => m.Contains("`MaxRetries`", StringComparison.Ordinal));
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task F7DeclaredKeysCountAKeyOutsideIsNotAllowedAndNoneDeclaredWarnsOnce()
    {
        using var variables = Environment(("WT15_METRICS_TOKEN", Keys.Metrics()), ("WT15_INGEST_URL", "https://ingest.example.test"));
        var (host, handler, logs) = Host(new Dictionary<string, string?> { ["Metrics:AllowList:orders.shipped"] = "count" });
        using (host)
        {
            var aggregator = host.Services.GetRequiredService<WatchTower15Aggregator>();
            aggregator.Increment("orders.shipped");
            aggregator.Increment("orders.typo");
            var report = await aggregator.FlushAsync(final: true, Ct);
            Assert.Equal(1, report.Errors["not_allowed"]);
            var points = Body(handler.Requests[^1]).GetProperty("points").EnumerateArray().Select(p => p.GetProperty("metric").GetString()).ToArray();
            Assert.Equal("orders.shipped", Assert.Single(points));
            Assert.DoesNotContain(logs.Records, r => r.Category == "WatchTower15.Hosting" && r.Level == LogLevel.Warning);
        }

        var (none, noneHandler, noneLogs) = Host(new Dictionary<string, string?>());
        using (none)
        {
            var aggregator = none.Services.GetRequiredService<WatchTower15Aggregator>();
            aggregator.Increment("orders.shipped");
            aggregator.Gauge("queue.depth", 3);
            var report = await aggregator.FlushAsync(final: true, Ct);
            Assert.Equal(2, report.Errors["not_allowed"]);
            Assert.Empty(noneHandler.Requests);
            var warning = Assert.Single(noneLogs.Records, r => r.Category == "WatchTower15.Hosting" && r.Level == LogLevel.Warning);
            Assert.Contains("WatchTower15:Metrics:AllowList", warning.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task F8TheAllowListFromAppsettingsJsonThroughTheBindingGenerator()
    {
        using var variables = Environment(("WT15_METRICS_TOKEN", Keys.Metrics()), ("WT15_INGEST_URL", "https://ingest.example.test"));
        const string json = "{\"WatchTower15\":{\"Metrics\":{\"AllowList\":{\"orders.shipped\":\"count\",\"queue.depth\":\"level\",\"Bad Key\":\"count\",\"x.y\":\"gauge\"}}}}";
        var (host, handler, logs) = Host(new Dictionary<string, string?>(), json: json);
        using (host)
        {
            await host.StartAsync(Ct);
            var options = host.Services.GetRequiredService<IOptions<WatchTower15Options>>().Value;
            Assert.Equal(4, options.Metrics.AllowList.Count);
            var aggregator = host.Services.GetRequiredService<WatchTower15Aggregator>();
            Assert.Equal(2, aggregator.ConfigProblems.Count);
            Assert.Contains(aggregator.ConfigProblems, p => p.Contains("`Bad Key`", StringComparison.Ordinal));
            Assert.Contains(aggregator.ConfigProblems, p => p.Contains("`x.y`", StringComparison.Ordinal));
            var warning = Assert.Single(logs.Records, r => r.Category == "WatchTower15.Hosting" && r.Level == LogLevel.Warning);
            Assert.Contains("Bad Key", warning.Message, StringComparison.Ordinal);
            Assert.Contains("x.y", warning.Message, StringComparison.Ordinal);

            aggregator.Increment("orders.shipped", 2);
            aggregator.Gauge("queue.depth", 812);
            aggregator.Increment("x.y");
            var report = await aggregator.FlushAsync(final: true, Ct);
            Assert.Equal(1, report.Errors["not_allowed"]);
            var points = Body(handler.Requests[^1]).GetProperty("points").EnumerateArray()
                .ToDictionary(p => p.GetProperty("metric").GetString()!, p => p.GetProperty("metric_type").GetString());
            Assert.Equal("count", points["orders.shipped"]);
            Assert.Equal("level", points["queue.depth"]);
            await host.StopAsync(Ct);
        }
    }
}
