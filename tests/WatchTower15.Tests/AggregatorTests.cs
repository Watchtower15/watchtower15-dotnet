using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using WatchTower15.Metrics;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>
/// §9.4 M1, M2, M5-M7, M10, M14, M15: the aggregator's buckets, the loop on the client's <see cref="TimeProvider"/>, <c>ManualFlush</c>,
/// <c>Increment</c>, <c>Gauge</c>, the key rule, the allow-list and <c>ConfigProblems</c>, the heartbeat and <c>Enabled</c> (D17, D18).
/// </summary>
public class AggregatorTests
{
    /// <summary>2027-01-01T00:00:00Z, a minute's start.</summary>
    internal const long MinuteZero = 1_798_761_600;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A client on a clock that moves only when a test moves it, 10 seconds into minute zero; answers from <paramref name="answer"/>.</summary>
    internal static (WatchTower15Client Client, RecordingHandler Handler, FakeTimeProvider Clock) Client(
        Func<RecordedRequest, int, HttpResponseMessage>? answer = null, CapturingLoggerFactory? logs = null)
    {
        var handler = new RecordingHandler(answer ?? ((request, _) => IngestTests.Accepted(request)));
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(MinuteZero + 10));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            MetricsToken = Keys.Metrics(),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = clock,
            LoggerFactory = logs,
        });
        return (client, handler, clock);
    }

    /// <summary>The points one request sent, by key: (value, recorded_at, metric_type).</summary>
    internal static Dictionary<string, (double Value, long RecordedAt, string Type)> Sent(RecordedRequest request)
        => JsonDocument.Parse(IngestTests.Gunzip(request.Body)).RootElement.GetProperty("points").EnumerateArray().ToDictionary(
            p => p.GetProperty("metric").GetString()!,
            p => (p.GetProperty("value").GetDouble(), p.GetProperty("recorded_at").GetInt64(), p.GetProperty("metric_type").GetString()!));

    /// <summary>Waits, in real time, for the loop's run to send; the loop runs away from the clock's thread.</summary>
    internal static async Task WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the loop did not send in time");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task M1IncrementsFrom64TasksSumAndTheLastGaugeWins()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(
            () =>
            {
                for (var i = 0; i < 1000; i++)
                {
                    aggregator.Increment("orders.paid");
                }
            },
            Ct)));
        aggregator.Gauge("queue.depth", 3);
        aggregator.Gauge("queue.depth", 7);
        clock.Advance(TimeSpan.FromSeconds(65));
        var report = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal("flushed", report.Status);
        Assert.Equal(1, report.BucketsSent);
        var points = Sent(Assert.Single(handler.Requests));
        Assert.Equal(2, points.Count);
        Assert.Equal((64_000d, MinuteZero * 1000, "count"), points["orders.paid"]);
        Assert.Equal((7d, MinuteZero * 1000, "level"), points["queue.depth"]);
    }

    [Fact]
    public async Task M2TheLoopSendsAClosedMinuteOnceAtSecondFiveOfTheNextOnTheClientsClock()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client);
        Assert.True(aggregator.Looping);
        aggregator.Increment("orders.paid");
        aggregator.Increment("orders.paid", 2);
        clock.Advance(TimeSpan.FromSeconds(54));
        await Task.Delay(100, Ct);
        Assert.Empty(handler.Requests);

        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitFor(() => handler.Requests.Count == 1);
        Assert.Equal((3d, MinuteZero * 1000, "count"), Sent(handler.Requests[0])["orders.paid"]);

        clock.Advance(TimeSpan.FromSeconds(50));
        await Task.Delay(100, Ct);
        Assert.Single(handler.Requests);
        await aggregator.CloseAsync(Ct);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task M5TheAllowListRefusesWhatItDoesNotHoldAndNamesItsBadEntries()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions
        {
            ManualFlush = true,
            Heartbeat = "app alive",
            AllowList = new Dictionary<string, MetricType>
            {
                ["orders.paid"] = MetricType.Count,
                ["queue.depth"] = MetricType.Level,
                ["Bad Entry!"] = MetricType.Count,
                ["odd.type"] = new MetricType("gauge"),
            },
        });
        Assert.Equal(
            "allow-list entry `Bad Entry!` has an invalid key and is disabled\n"
            + "allow-list entry `odd.type` has a type that is not count or level and is disabled\n"
            + "the heartbeat key `app alive` is invalid and the heartbeat is disabled",
            string.Join("\n", aggregator.ConfigProblems));
        aggregator.Increment("other.key");
        aggregator.Gauge("orders.paid", 1);
        aggregator.Increment("queue.depth");
        aggregator.Increment("odd.type");
        aggregator.Increment("orders.paid");
        aggregator.Gauge("queue.depth", 4);
        clock.Advance(TimeSpan.FromSeconds(65));
        var report = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(4, report.Errors["not_allowed"]);
        Assert.Equal(1, report.BucketsSent);
        Assert.False(report.HeartbeatAdded);
        Assert.Equal(aggregator.ConfigProblems, report.ConfigProblems);
        var points = Sent(Assert.Single(handler.Requests));
        Assert.Equal("orders.paid,queue.depth", string.Join(",", points.Keys));
        Assert.Equal("count", points["orders.paid"].Type);
        Assert.Equal("level", points["queue.depth"].Type);
    }

    [Fact]
    public async Task M6InvalidKeysANegativeCountAndANonFiniteGaugeAreCountedNeverThrown()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        foreach (var key in new[] { "Bad Key", new string('k', 101), string.Empty, ".dot", "é", null! })
        {
            aggregator.Increment(key);
        }

        aggregator.Gauge("bad key", 1);
        aggregator.Increment("orders.paid", -1);
        aggregator.Increment("orders.paid", 0);
        aggregator.Gauge("queue.depth", double.NaN);
        aggregator.Gauge("queue.depth", double.PositiveInfinity);
        aggregator.Increment(new string('k', 100));
        clock.Advance(TimeSpan.FromSeconds(65));
        var report = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(7, report.Errors["invalid_key"]);
        Assert.Equal(1, report.Errors["negative_count"]);
        Assert.Equal(2, report.Errors["invalid_value"]);
        Assert.Equal(1, report.Requests);
        Assert.Equal(new string('k', 100), Assert.Single(Sent(Assert.Single(handler.Requests)).Keys));

        // The counters were read: the next run starts from zero.
        Assert.Empty((await aggregator.FlushAsync(cancellationToken: Ct)).Errors);
    }

    [Fact]
    public async Task M7TheHeartbeatIsCountedInEveryRunAndSentWhenItsMinuteCloses()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true, Heartbeat = "app.alive" });
        var first = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.True(first.HeartbeatAdded);
        Assert.Equal(0, first.Requests);
        for (var run = 1; run <= 3; run++)
        {
            // Ten seconds into the next minute: the last one closed, its one heartbeat sent; this run counts the next.
            clock.Advance(TimeSpan.FromSeconds(60));
            var report = await aggregator.FlushAsync(cancellationToken: Ct);
            Assert.Equal(1, report.Requests);
            Assert.Equal((1d, (MinuteZero + ((run - 1) * 60)) * 1000, "count"), Sent(handler.Requests[^1])["app.alive"]);
        }

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task M10ADisabledAggregatorStoresAndSendsNothing()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { Enabled = false, Heartbeat = "app.alive" });
        Assert.False(aggregator.IsEnabled);
        Assert.False(aggregator.Looping);
        aggregator.Increment("orders.paid");
        aggregator.Gauge("queue.depth", 1);
        clock.Advance(TimeSpan.FromSeconds(65));
        var report = await aggregator.FlushAsync(true, Ct);
        Assert.Equal("disabled", report.Status);
        Assert.Equal(0, report.Requests);
        Assert.Equal("disabled", (await aggregator.CloseAsync(Ct)).Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task M14AKeyIncrementedAndGaugedInOneMinuteSendsItsCount()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        aggregator.Increment("mixed.key");
        aggregator.Gauge("mixed.key", 5);
        clock.Advance(TimeSpan.FromSeconds(65));
        var report = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(1, report.BucketsSent);
        Assert.Equal(1, report.Errors["type_conflict"]);
        Assert.Equal((1d, MinuteZero * 1000, "count"), Sent(Assert.Single(handler.Requests))["mixed.key"]);
    }

    [Fact]
    public async Task M15ManualFlushStartsNoTaskFlushSendsTheClosedMinutesAndCloseTheOpenOne()
    {
        var (client, handler, clock) = Client();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        Assert.False(aggregator.Looping);
        aggregator.Increment("orders.paid");
        clock.Advance(TimeSpan.FromSeconds(60));
        aggregator.Increment("orders.paid", 2);
        clock.Advance(TimeSpan.FromSeconds(60));
        aggregator.Increment("orders.paid", 3);
        clock.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(100, Ct);
        Assert.Empty(handler.Requests);

        var flushed = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(2, flushed.Requests);
        Assert.Equal(2, flushed.BucketsSent);
        Assert.Equal(1d, Sent(handler.Requests[0])["orders.paid"].Value);
        Assert.Equal(2d, Sent(handler.Requests[1])["orders.paid"].Value);

        var closed = await aggregator.CloseAsync(Ct);
        Assert.Equal(1, closed.Requests);
        Assert.Equal((3d, (MinuteZero + 120) * 1000, "count"), Sent(handler.Requests[2])["orders.paid"]);

        aggregator.Increment("orders.paid");
        Assert.Equal("disabled", (await aggregator.FlushAsync(true, Ct)).Status);
        Assert.Equal(3, handler.Requests.Count);
    }
}
