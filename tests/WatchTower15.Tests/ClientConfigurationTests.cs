using Microsoft.Extensions.Time.Testing;
using WatchTower15.Internal;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C1, C4, C6, and the metric token provider (D6); C2 is <see cref="EnvironmentTests"/>.</summary>
public class ClientConfigurationTests
{
    [Fact]
    public async Task C1NoCredentialBuildsAndEachCallNamesTheOptionAndItsVariable()
    {
        var client = new WatchTower15Client(new WatchTower15ClientOptions());
        Assert.Equal("https://rest.watchtower15.com/v1", client.Core.ApiUrl);
        Assert.Equal("https://api.watchtower15.com", client.Core.IngestUrl);
        foreach (var (kind, option, variable, wire) in new[]
        {
            (CredentialKind.ApiKey, "ApiKey", "WT15_API_KEY", "api_key"),
            (CredentialKind.MetricsToken, "MetricsToken", "WT15_METRICS_TOKEN", "metrics_token"),
            (CredentialKind.LogsToken, "LogsToken", "WT15_LOGS_TOKEN", "logs_token"),
        })
        {
            Assert.False(client.Core.Has(kind));
            var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Core.CredentialAsync(kind, TestContext.Current.CancellationToken).AsTask());
            Assert.Contains("`" + option + "`", e.Message, StringComparison.Ordinal);
            Assert.Contains(variable, e.Message, StringComparison.Ordinal);
            Assert.Contains(wire, e.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task C1ThePublicCallsNameTheMissingApiKeyAndSendNothing()
    {
        using var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions { Transport = handler });
        var me = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.MeAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("`ApiKey`", me.Message, StringComparison.Ordinal);
        Assert.Contains("WT15_API_KEY", me.Message, StringComparison.Ordinal);
        var list = await Assert.ThrowsAsync<ClientConfigurationException>(async () =>
        {
            await foreach (var unused in client.Servers.ListAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
            }
        });
        Assert.Contains("WT15_API_KEY", list.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task C1ThePublicMetricCallsNameTheMissingMetricsTokenAndSendNothing()
    {
        using var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), Transport = handler });
        var point = new WatchTower15.Ingest.MetricPoint { Metric = "orders.count", MetricType = WatchTower15.Models.MetricType.Count, Value = 1 };
        var push = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Ingest.Metrics.PushAsync(new[] { point }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("`MetricsToken`", push.Message, StringComparison.Ordinal);
        Assert.Contains("WT15_METRICS_TOKEN", push.Message, StringComparison.Ordinal);
        var list = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Ingest.Metrics.ListAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("WT15_METRICS_TOKEN", list.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task C1ThePublicLogPushNamesTheMissingLogsTokenAndSendsNothing()
    {
        using var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), MetricsToken = Keys.Metrics(), Transport = handler });
        var push = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Ingest.Logs.PushAsync(
            new[] { new WatchTower15.Ingest.LogLine { Message = "hello" } }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("`LogsToken`", push.Message, StringComparison.Ordinal);
        Assert.Contains("WT15_LOGS_TOKEN", push.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    public static TheoryData<string, string?> Urls() => new()
    {
        { "http://127.0.0.1:48009", "http://127.0.0.1:48009" },
        { "http://localhost", "http://localhost" },
        { "http://[::1]:8080", "http://[::1]:8080" },
        { "https://example.com/v1/", "https://example.com/v1" },
        { "http://example.com", null },
        { "https://user:pw@example.com", null },
        { "https://example.com/v1?x=1", null },
        { "https://example.com/v1#f", null },
        { "not a url", null },
        { "ftp://localhost/v1", null },
    };

    [Theory]
    [MemberData(nameof(Urls))]
    public void C4BaseUrls(string url, string? expected)
    {
        var uri = new Uri(url, UriKind.RelativeOrAbsolute);
        if (expected is null)
        {
            var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(new WatchTower15ClientOptions { ApiUrl = uri }));
            Assert.Contains("`ApiUrl`", e.Message, StringComparison.Ordinal);
            var f = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(new WatchTower15ClientOptions { IngestUrl = uri }));
            Assert.Contains("`IngestUrl`", f.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("pw", e.Message, StringComparison.Ordinal);
            return;
        }

        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiUrl = uri, IngestUrl = uri });
        Assert.Equal(expected, client.Core.ApiUrl);
        Assert.Equal(expected, client.Core.IngestUrl);
    }

    public static TheoryData<string, Action<WatchTower15ClientOptions>> BadBounds() => new()
    {
        { "`Timeout`", o => o.Timeout = TimeSpan.Zero },
        { "`Timeout`", o => o.Timeout = TimeSpan.FromSeconds(301) },
        { "`ConnectTimeout`", o => o.ConnectTimeout = TimeSpan.Zero },
        { "`ConnectTimeout`", o => (o.Timeout, o.ConnectTimeout) = (TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6)) },
        { "`MaxRetries`", o => o.MaxRetries = -1 },
        { "`MaxRetries`", o => o.MaxRetries = 11 },
        { "`AppInfo`", o => o.AppInfo = "acme billing" },
        { "`AppInfo`", o => o.AppInfo = "acme" },
    };

    [Theory]
    [MemberData(nameof(BadBounds))]
    public void C6OutOfBoundsOptionsAreRefusedNamingEach(string option, Action<WatchTower15ClientOptions> set)
    {
        var options = new WatchTower15ClientOptions();
        set(options);
        var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(options));
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void C6TheBoundsThemselvesAndAGoodAppInfoAreAccepted()
    {
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            Timeout = TimeSpan.FromSeconds(300),
            ConnectTimeout = TimeSpan.FromSeconds(300),
            MaxRetries = 10,
            AppInfo = "acme-billing/2.1",
        });
        Assert.Equal(10, client.Core.MaxRetries);
        Assert.Equal("acme-billing/2.1", client.Core.AppInfo);
        _ = new WatchTower15Client(new WatchTower15ClientOptions { MaxRetries = 0 });
    }

    public static TheoryData<string, RequestOptions, bool> BadRequestOptions() => new()
    {
        { "`Timeout`", new RequestOptions { Timeout = TimeSpan.Zero }, true },
        { "`Timeout`", new RequestOptions { Timeout = TimeSpan.FromSeconds(301) }, true },
        { "`MaxRetries`", new RequestOptions { MaxRetries = -1 }, true },
        { "`MaxRetries`", new RequestOptions { MaxRetries = 11 }, true },
        { "`MaxRetryWait`", new RequestOptions { MaxRetryWait = TimeSpan.FromSeconds(-1) }, true },
        { "`IdempotencyKey`", new RequestOptions { IdempotencyKey = new string('k', 256) }, true },
        { "`IdempotencyKey`", new RequestOptions { IdempotencyKey = "a b" }, true },
        { "`IdempotencyKey`", new RequestOptions { IdempotencyKey = string.Empty }, true },
        { "`IdempotencyKey`", new RequestOptions { IdempotencyKey = "key-1" }, false },
    };

    [Theory]
    [MemberData(nameof(BadRequestOptions))]
    public void C6PerCallOptionsOutOfBoundsAndAKeyOnAReadAreRefusedNamingEach(string option, RequestOptions options, bool takesKey)
    {
        var core = new WatchTower15Client(Keys.ApiKey()).Core;
        var e = Assert.Throws<ClientConfigurationException>(() => CallSettings.Resolve(core, options, takesKey));
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
        if (!takesKey)
        {
            Assert.Contains("only taken by a write", e.Message, StringComparison.Ordinal);
        }

        // Every SDK's refusal names the option by its neutral name too (conformance REQ-05).
        if (option == "`IdempotencyKey`")
        {
            Assert.Contains("(idempotency_key)", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void C6PerCallOptionsOverTheClients()
    {
        var core = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), Timeout = TimeSpan.FromSeconds(9), MaxRetries = 4 }).Core;
        var defaults = CallSettings.Resolve(core, null, takesKey: false);
        Assert.Equal(TimeSpan.FromSeconds(9), defaults.Timeout);
        Assert.Equal(4, defaults.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(60), defaults.MaxRetryWait);
        Assert.Null(defaults.IdempotencyKey);
        var given = CallSettings.Resolve(core, new RequestOptions { Timeout = TimeSpan.FromSeconds(1), MaxRetries = 0, MaxRetryWait = TimeSpan.Zero, IdempotencyKey = "k-1" }, takesKey: true);
        Assert.Equal(TimeSpan.FromSeconds(1), given.Timeout);
        Assert.Equal(0, given.MaxRetries);
        Assert.Equal(TimeSpan.Zero, given.MaxRetryWait);
        Assert.Equal("k-1", given.IdempotencyKey);
    }

    [Fact]
    public async Task TheMetricTokenProviderIsResolvedOnlyWhenSendingAndKeptThreeHundredSeconds()
    {
        var calls = 0;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-04T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            TimeProvider = clock,
            MetricsTokenProvider = _ =>
            {
                calls++;
                return new ValueTask<string>(" " + Keys.Metrics((char)('0' + calls)) + "\n");
            },
        });
        Assert.Equal(0, calls);
        Assert.True(client.Core.Has(CredentialKind.MetricsToken));
        Assert.Contains("MetricsToken = provider, unresolved", client.ToString(), StringComparison.Ordinal);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(Keys.Metrics('1'), await client.Core.CredentialAsync(CredentialKind.MetricsToken, ct));
        clock.Advance(TimeSpan.FromSeconds(300));
        Assert.Equal(Keys.Metrics('1'), await client.Core.CredentialAsync(CredentialKind.MetricsToken, ct));
        Assert.Equal(1, calls);
        Assert.Contains("MetricsToken = wt15ms_…1111", client.ToString(), StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(Keys.Metrics('2'), await client.Core.CredentialAsync(CredentialKind.MetricsToken, ct));
        client.Core.ForgetMetricsToken();
        Assert.Equal(Keys.Metrics('3'), await client.Core.CredentialAsync(CredentialKind.MetricsToken, ct));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task AProviderTokenThatIsNotAMetricTokenIsRefusedMasked()
    {
        var token = Keys.Logs();
        var client = new WatchTower15Client(new WatchTower15ClientOptions { MetricsTokenProvider = _ => new ValueTask<string>(token) });
        var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Core.CredentialAsync(CredentialKind.MetricsToken, TestContext.Current.CancellationToken).AsTask());
        Assert.Contains("`MetricsTokenProvider`", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(token, e.Message, StringComparison.Ordinal);
        var empty = new WatchTower15Client(new WatchTower15ClientOptions { MetricsTokenProvider = _ => new ValueTask<string>(" ") });
        await Assert.ThrowsAsync<ClientConfigurationException>(() => empty.Core.CredentialAsync(CredentialKind.MetricsToken, TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public void TheClientsClockIsTheOptionsTimeProvider()
    {
        var clock = new FakeTimeProvider();
        Assert.Same(clock, new WatchTower15Client(new WatchTower15ClientOptions { TimeProvider = clock }).Core.Time);
        Assert.Same(TimeProvider.System, new WatchTower15Client(new WatchTower15ClientOptions()).Core.Time);
    }
}
