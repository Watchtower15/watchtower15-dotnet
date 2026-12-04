using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using WatchTower15.Ingest;
using WatchTower15.Logging;
using WatchTower15.Metrics;
using WatchTower15.Models;
using WatchTower15.Testing;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.4 T1-T4 (D22): FakeClient, FakeTransport and FakeAggregator; the log breaker's public reset. One class, so its tests run one at a time
/// (the fakes share one logs token and the breaker is per process).</summary>
public class FakeTests
{
    private const string MeAnswer = "{\"data\":{\"key\":{\"uuid\":\"k-1\",\"name\":\"ci\",\"last_four\":\"abcd\",\"scopes\":[\"servers:read\"],\"created_at\":1798761600000,"
        + "\"expires_at\":1830297600000},\"organisation\":{\"uuid\":\"o-1\",\"name\":\"Acme\"},\"user\":{\"uuid\":\"u-1\",\"name\":\"Ada\",\"email\":\"ada@example.test\",\"roles\":[]}}}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T1AnIngestPushIsAnsweredTheQueuedViewIsTheAnswerAnUnqueuedViewThrowsNamingIt()
    {
        var (client, transport) = FakeClient.Create();
        var pushed = await client.Ingest.Metrics.PushAsync([new MetricPoint { Metric = "orders.shipped", MetricType = MetricType.Count, Value = 2 }], cancellationToken: Ct);
        Assert.True(pushed.Accepted);
        Assert.Equal(1, pushed.Count);
        Assert.All(pushed.Rejected.Values, v => Assert.Equal(0L, v));
        var lines = await client.Ingest.Logs.PushAsync([new LogLine { Message = "one" }, new LogLine { Message = "two" }], cancellationToken: Ct);
        Assert.Equal(2, lines.Count);

        transport.Queue("public.me.view", 200, MeAnswer);
        var me = await client.MeAsync(cancellationToken: Ct);
        Assert.Equal("Ada", me.Value.User.Name);
        Assert.Equal("Acme", me.Value.Organisation.Name);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => client.MeAsync(cancellationToken: Ct));
        Assert.Contains("public.me.view", e.Message, StringComparison.Ordinal);
        var list = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in client.Servers.ListAsync(cancellationToken: Ct))
            {
            }
        });
        Assert.Contains("public.servers.list", list.Message, StringComparison.Ordinal);

        transport.AssertCalled("public.me.view", times: 2);
        transport.AssertCalled(MetricsOperation, times: 1);
        transport.AssertNotCalled("public.servers.view");
        Assert.Equal(
            "ingest.metrics.push ingest.logs.push public.me.view public.me.view public.servers.list",
            string.Join(" ", transport.Calls.Select(c => c.Operation)));
        var wrong = Assert.Throws<InvalidOperationException>(() => transport.AssertCalled("public.me.view", times: 1));
        Assert.Contains("called 2 time(s)", wrong.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => transport.AssertNotCalled());
        Assert.Throws<InvalidOperationException>(() => transport.AssertNothingPushed());
    }

    [Fact]
    public async Task T1AQueuedErrorIsMappedAQueuedFailureIsAConnectionErrorAndAnswersComeInOrder()
    {
        var (client, transport) = FakeClient.Create(o => o.MaxRetries = 0);
        transport.Queue("public.me.view", 404, "{\"type\":\"https://docs.watchtower15.com/errors/not_found\",\"title\":\"Not found\",\"status\":404,\"code\":\"not_found\",\"detail\":\"No.\",\"request_id\":\"req-404\"}",
            [new KeyValuePair<string, string>("X-Request-Id", "req-404")]);
        transport.Queue("public.me.view", new HttpRequestException("refused"));
        transport.Queue("public.me.view", 200, MeAnswer);
        var notFound = await Assert.ThrowsAsync<NotFoundException>(() => client.MeAsync(cancellationToken: Ct));
        Assert.Equal("req-404", notFound.RequestId);
        await Assert.ThrowsAsync<ApiConnectionException>(() => client.MeAsync(cancellationToken: Ct));
        Assert.Equal("Ada", (await client.MeAsync(cancellationToken: Ct)).Value.User.Name);

        transport.Queue("request:GET /servers/{server_uuid}", 200, "{\"data\":{\"uuid\":\"s-1\"}}");
        var raw = await client.RequestAsync(HttpMethod.Get, "/servers/{server_uuid}", new JsonObject { ["server_uuid"] = "s-1" }, cancellationToken: Ct);
        Assert.Equal("s-1", raw.Value.GetProperty("data").GetProperty("uuid").GetString());
        transport.AssertCalled("request:GET /servers/{server_uuid}", times: 1);
    }

    [Fact]
    public async Task T2RecordedRequestsMaskTheCredentialAndGunzipTheBody()
    {
        var (client, transport) = FakeClient.Create();
        await client.Ingest.Logs.PushAsync([new LogLine { Message = "hello", StreamName = "app" }], cancellationToken: Ct);
        transport.Queue("public.me.view", 200, MeAnswer);
        await client.MeAsync(cancellationToken: Ct);

        var push = transport.Calls[0].Request;
        Assert.Equal("POST", push.Method);
        Assert.EndsWith("/api/log-sources/ingest", push.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("Bearer wt15ls_…0000", push.Header("authorization"));
        Assert.DoesNotContain(FakeClient.LogsToken, string.Join(" ", push.Headers.Values), StringComparison.Ordinal);
        Assert.StartsWith("{", push.Body, StringComparison.Ordinal);
        Assert.Equal("hello", push.Json!.Value.GetProperty("lines")[0].GetProperty("message").GetString());
        Assert.Equal("application/json", push.Header("Content-Type"));

        var me = transport.Calls[1].Request;
        Assert.Equal("GET", me.Method);
        Assert.Null(me.Body);
        Assert.Null(me.Json);
        Assert.StartsWith("Bearer wt15ak_…", me.Header("Authorization"), StringComparison.Ordinal);
        Assert.DoesNotContain(FakeClient.ApiKey, string.Join(" ", me.Headers.Values), StringComparison.Ordinal);
        Assert.StartsWith("watchtower15-dotnet/", me.Header("User-Agent"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3AnAggregatorAndAProviderOnTheFakeAreHeldInPushedPointsAndPushedLines()
    {
        LogBreakers.Reset();
        var (client, transport) = FakeClient.Create();
        transport.AssertNothingPushed();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions
        {
            AllowList = new Dictionary<string, MetricType> { ["orders.shipped"] = MetricType.Count, ["queue.depth"] = MetricType.Level },
            ManualFlush = true,
        });
        aggregator.Increment("orders.shipped", 3);
        aggregator.Gauge("queue.depth", 7);
        var provider = new WatchTower15LoggerProvider(client, new WatchTower15LoggerOptions { ManualFlush = true });
        provider.CreateLogger("app.orders").Log(LogLevel.Warning, default, "shipped late", null, (s, _) => s);

        var metrics = await aggregator.CloseAsync(Ct);
        var logs = await provider.CloseAsync(Ct);
        Assert.Equal(2, metrics.Points);
        Assert.Equal(1, logs.LinesSent);
        var points = transport.PushedPoints.ToDictionary(p => p.GetProperty("metric").GetString()!, p => p.GetProperty("value").GetDouble());
        Assert.Equal(3, points["orders.shipped"]);
        Assert.Equal(7, points["queue.depth"]);
        var line = Assert.Single(transport.PushedLines);
        Assert.Equal("shipped late", line.GetProperty("message").GetString());
        Assert.Equal("warning", line.GetProperty("log_level").GetString());
        Assert.Equal("app.orders", line.GetProperty("stream_name").GetString());
    }

    [Fact]
    public async Task T4FakeAggregatorRecordsAndAsserts()
    {
        var fake = new FakeAggregator();
        fake.AssertNothingRecorded();
        Assert.True(fake.IsEnabled);
        fake.Increment("orders.shipped");
        fake.Increment("orders.shipped", 4);
        fake.Gauge("queue.depth", 3);
        fake.Gauge("queue.depth", 9.5);
        Assert.Equal(5, fake.Increments["orders.shipped"]);
        Assert.Equal(9.5, fake.Gauges["queue.depth"]);
        fake.AssertIncremented("orders.shipped");
        fake.AssertIncremented("orders.shipped", 5);
        fake.AssertGaugeSet("queue.depth", 9.5);
        fake.AssertNotIncremented("orders.lost");
        var by = Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("orders.shipped", 2));
        Assert.Equal("Expected orders.shipped to be incremented by 2; it was by 5.", by.Message);
        Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("orders.lost"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertGaugeSet("queue.depth", 3));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotIncremented("orders.shipped"));
        var nothing = Assert.Throws<InvalidOperationException>(() => fake.AssertNothingRecorded());
        Assert.Contains("orders.shipped", nothing.Message, StringComparison.Ordinal);
        Assert.Equal("flushed", (await fake.FlushAsync(final: true, Ct)).Status);
        Assert.Equal("flushed", (await fake.CloseAsync(Ct)).Status);
        await fake.DisposeAsync();
        WatchTower15Aggregator typed = fake;
        typed.Increment("through.base");
        fake.AssertIncremented("through.base", 1);
    }

    [Fact]
    public async Task LogBreakersResetForgetsAHoldOnTheFakesToken()
    {
        LogBreakers.Reset();
        var (client, transport) = FakeClient.Create(o => o.MaxRetries = 0);
        transport.Queue("ingest.logs.push", 503, "{\"status\":\"failure\",\"status_code\":503,\"data\":{},\"message\":\"down\"}");
        transport.Queue("ingest.logs.push", 503, "{\"status\":\"failure\",\"status_code\":503,\"data\":{},\"message\":\"down\"}");
        var shipper = new LogShipper(client);
        var held = await shipper.ShipAsync([new LogLine { Message = "first" }], Ct);
        Assert.Equal(0, held.LinesSent);
        var during = await shipper.ShipAsync([new LogLine { Message = "second" }], Ct);
        Assert.True(during.NotSent.ContainsKey("held"), string.Join(",", during.NotSent.Keys));
        LogBreakers.Reset();
        var transport2Count = transport.Calls.Count;
        var after = await new LogShipper(FakeClient.Create().Client).ShipAsync([new LogLine { Message = "third" }], Ct);
        Assert.Equal(1, after.LinesSent);
        Assert.Equal(transport2Count, transport.Calls.Count);
    }

    private const string MetricsOperation = "ingest.metrics.push";
}
