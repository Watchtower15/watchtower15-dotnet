using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using WatchTower15.Metrics;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>
/// §9.4 M3, M4, M8, M9, M11-M13: the flush run's frozen keys, SDK 03's status table, the window, the request budget and the deadline, the report and
/// its counters, the warning, <c>FlushAsync(final)</c>, <c>CloseAsync</c> and its kept report, the two disposals and exception containment (D17, D18).
/// </summary>
public class AggregatorFlushTests
{
    private static readonly Regex FrozenKey = new("^wt15agg-[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Ok(RecordedRequest request) => IngestTests.Accepted(request);

    private static HttpResponseMessage Unsent() => throw new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused));

    /// <summary>The chunk JSON a request carried: its body's <c>points</c> array, byte for byte.</summary>
    private static string ChunkJson(RecordedRequest request)
    {
        var body = Encoding.UTF8.GetString(IngestTests.Gunzip(request.Body));
        Assert.StartsWith("{\"points\":", body, StringComparison.Ordinal);
        return body.Substring("{\"points\":".Length, body.Length - "{\"points\":".Length - 1);
    }

    private static string Frozen(WatchTower15Aggregator aggregator, long minute, int index, string chunkJson, string? open = null)
        => "wt15agg-" + IngestWire.Sha256Hex(string.Join("|", IngestWire.Sha256Hex(Keys.Metrics()), IngestWire.Sha256Hex(aggregator.InstanceId), "60",
            minute.ToString(System.Globalization.CultureInfo.InvariantCulture), index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            IngestWire.Sha256Hex(chunkJson)) + (open is null ? string.Empty : "|" + open));

    [Fact]
    public async Task M3TheSameChunkIsResentUnderTheSameKeyAndTwoAggregatorsNeverShareOne()
    {
        var (client, handler, clock) = AggregatorTests.Client((request, n) => n == 0 ? Unsent() : Ok(request));
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        aggregator.Increment("orders.paid");
        clock.Advance(TimeSpan.FromSeconds(65));
        var lost = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal("transport", lost.StopReason);
        Assert.Equal(1, lost.Requests);
        Assert.Equal(0, lost.BucketsSent);
        var resent = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Null(resent.StopReason);
        Assert.Equal(1, resent.BucketsSent);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Header("Idempotency-Key"), handler.Requests[1].Header("Idempotency-Key"));
        Assert.Matches(FrozenKey, handler.Requests[0].Header("Idempotency-Key")!);
        Assert.Equal(ChunkJson(handler.Requests[0]), ChunkJson(handler.Requests[1]));
        Assert.Equal(Frozen(aggregator, AggregatorTests.MinuteZero / 60, 0, ChunkJson(handler.Requests[0])), handler.Requests[0].Header("Idempotency-Key"));
        Assert.DoesNotContain(Keys.Metrics(), string.Join("|", aggregator.InstanceId, handler.Requests[0].Header("Idempotency-Key")), StringComparison.Ordinal);

        var (shared, sharedHandler, sharedClock) = AggregatorTests.Client();
        var a = new WatchTower15Aggregator(shared, new AggregatorOptions { ManualFlush = true });
        var b = new WatchTower15Aggregator(shared, new AggregatorOptions { ManualFlush = true });
        a.Increment("orders.paid");
        b.Increment("orders.paid");
        sharedClock.Advance(TimeSpan.FromSeconds(65));
        await a.FlushAsync(cancellationToken: Ct);
        await b.FlushAsync(cancellationToken: Ct);
        Assert.Equal(ChunkJson(sharedHandler.Requests[0]), ChunkJson(sharedHandler.Requests[1]));
        Assert.NotEqual(sharedHandler.Requests[0].Header("Idempotency-Key"), sharedHandler.Requests[1].Header("Idempotency-Key"));
        Assert.NotEqual(a.InstanceId, b.InstanceId);
        Assert.Matches("^[0-9a-f]{32}$", a.InstanceId);
    }

    public static TheoryData<string, string?, string, bool> StatusTable() => new()
    {
        // The answer, the run's stop reason, the counter, whether the minute is kept for the next run.
        { "401", "auth", "auth", true },
        { "403", "auth", "auth", true },
        { "302", "redirect", "redirect", true },
        { "connection", "transport", "transport", true },
        { "timeout", "transport", "transport", true },
        { "429", "transport", "transport", true },
        { "500", "transport", "transport", true },
        { "503", "transport", "transport", true },
        { "408", "transport", "transport", true },
        { "html", "transport", "transport", true },
        { "400", null, "dropped_rejected", false },
        { "402", null, "dropped_rejected", false },
        { "404", null, "dropped_rejected", false },
        { "413", null, "dropped_rejected", false },
        { "422", null, "dropped_rejected", false },
    };

    [Theory]
    [MemberData(nameof(StatusTable))]
    public async Task M4EachAnswerKeepsAndStopsOrDropsAndGoesOnAsPhpsTable(string answer, string? stop, string counter, bool kept)
    {
        var failing = true;
        var (client, handler, clock) = AggregatorTests.Client((request, _) =>
        {
            if (!failing)
            {
                return Ok(request);
            }

            return answer switch
            {
                "connection" => Unsent(),
                "timeout" => throw new TaskCanceledException("The attempt timed out."),
                "302" => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://elsewhere.example/") } },
                "html" => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>edge</html>", Encoding.UTF8, "text/html") },
                _ => IngestTests.Failure(int.Parse(answer, System.Globalization.CultureInfo.InvariantCulture), "{}"),
            };
        });
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        aggregator.Increment("first.minute");
        clock.Advance(TimeSpan.FromSeconds(60));
        aggregator.Increment("second.minute");
        clock.Advance(TimeSpan.FromSeconds(60));
        var report = await aggregator.FlushAsync(cancellationToken: Ct);

        // A kept minute stops the run at the first; a dropped one lets it go on to the second, dropped too.
        Assert.Equal(stop, report.StopReason);
        Assert.Equal(kept ? 1 : 2, report.Errors[counter]);
        Assert.Equal(kept ? 1 : 2, report.Requests);
        Assert.Equal(kept ? 0 : 2, report.ChunksDropped);
        Assert.Equal(0, report.BucketsSent);

        failing = false;
        var next = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(kept ? 2 : 0, next.BucketsSent);
        Assert.Empty(next.Errors);
    }

    [Fact]
    public async Task M4NoTokenAnEncodingFailureAndAnExceptionInsideTheRun()
    {
        // No metric token: config, nothing sent, the minute kept (AGG-16).
        using var handler = new RecordingHandler((request, _) => Ok(request));
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(AggregatorTests.MinuteZero + 10));
        var tokenless = new WatchTower15Client(new WatchTower15ClientOptions { Transport = handler, TimeProvider = clock });
        var aggregator = new WatchTower15Aggregator(tokenless, new AggregatorOptions { ManualFlush = true, Heartbeat = "app.alive" });
        aggregator.Increment("orders.paid");
        clock.Advance(TimeSpan.FromSeconds(65));
        var config = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal("config", config.StopReason);
        Assert.Equal(0, config.Requests);
        Assert.Equal(0, config.BucketsDropped);
        Assert.Equal(1, config.Errors["config"]);
        Assert.Empty(handler.Requests);

        // The publisher refusing the chunk (an encoding failure): dropped, the run goes on; anything else thrown: internal, kept.
        foreach (var (thrown, stop, counter) in new (Exception, string?, string)[]
        {
            (new InvalidPayloadException("Point 0 cannot be encoded as JSON.") { Index = 0 }, null, "dropped_rejected"),
            (new InvalidOperationException("A bug."), "internal", "internal"),
        })
        {
            var (client, _, time) = AggregatorTests.Client();
            var metrics = Substitute.For<MetricsIngestClient>();
            metrics.PushAsync(Arg.Any<IEnumerable<MetricPoint>>(), Arg.Any<RequestOptions?>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<IngestResult>(thrown));
            var ingest = Substitute.For<IngestClient>();
            ingest.Metrics.Returns(metrics);
            var stub = new StubClient(client, ingest);
            var failing = new WatchTower15Aggregator(stub, new AggregatorOptions { ManualFlush = true });
            failing.Increment("orders.paid");
            time.Advance(TimeSpan.FromSeconds(65));
            var report = await failing.FlushAsync(cancellationToken: Ct);
            Assert.Equal(stop, report.StopReason);
            Assert.Equal(1, report.Errors[counter]);
        }
    }

    [Fact]
    public async Task M8SixtyOneMinutesWithoutAnAnswerDropTheOldestAndTheWindowGoesOldestFirstWithinTheBudget()
    {
        var failing = true;
        var (client, handler, clock) = AggregatorTests.Client((request, _) => failing ? Unsent() : Ok(request));
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        var dropped = 0;
        for (var minute = 0; minute < 62; minute++)
        {
            aggregator.Increment("orders.paid", minute + 1);
            var report = await aggregator.FlushAsync(cancellationToken: Ct);
            dropped += report.BucketsDropped;
            Assert.Equal(minute == 0 ? null : "transport", report.StopReason);
            clock.Advance(TimeSpan.FromSeconds(60));
        }

        failing = false;
        var sent = handler.Requests.Count;
        var success = await aggregator.FlushAsync(cancellationToken: Ct);
        dropped += success.BucketsDropped;
        Assert.Equal(2, dropped);
        Assert.Equal(1, success.Errors["dropped_age"]);
        Assert.Equal("max_requests", success.StopReason);
        Assert.Equal(10, success.Requests);
        Assert.Equal(10, success.BucketsSent);
        var values = handler.Requests.Skip(sent).Select(r => AggregatorTests.Sent(r)["orders.paid"].Value).ToArray();
        Assert.Equal(Enumerable.Range(3, 10).Select(v => (double)v), values);

        // The rest go in the next runs, oldest first, until the window is empty.
        var rest = 0;
        for (var run = 0; run < 5; run++)
        {
            rest += (await aggregator.FlushAsync(cancellationToken: Ct)).BucketsSent;
        }

        Assert.Equal(50, rest);
        var all = handler.Requests.Skip(sent).Select(r => AggregatorTests.Sent(r)["orders.paid"].RecordedAt).ToArray();
        Assert.Equal(all.OrderBy(t => t), all);
        Assert.Equal(60, all.Length);
    }

    [Fact]
    public async Task M8NoRequestStartsAfterTheNinetySecondDeadline()
    {
        Microsoft.Extensions.Time.Testing.FakeTimeProvider? time = null;
        var (client, handler, clock) = AggregatorTests.Client((request, _) =>
        {
            time!.Advance(TimeSpan.FromSeconds(10));
            return Ok(request);
        });
        time = clock;
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true, MaxRequests = 60 });
        for (var minute = 0; minute < 15; minute++)
        {
            aggregator.Increment("orders.paid");
            clock.Advance(TimeSpan.FromSeconds(60));
        }

        var report = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal("max_requests", report.StopReason);
        Assert.Equal(9, report.Requests);
        Assert.Equal(9, handler.Requests.Count);
    }

    [Fact]
    public async Task M9CloseSendsTheOpenMinuteOnceAndKeepsItsReport()
    {
        var (client, handler, _) = AggregatorTests.Client();
        var aggregator = new WatchTower15Aggregator(client);
        aggregator.Increment("orders.paid");
        var closed = await aggregator.CloseAsync(Ct);
        Assert.Equal("flushed", closed.Status);
        Assert.Equal(1, closed.Requests);
        Assert.Equal(1, closed.BucketsSent);
        aggregator.Increment("orders.paid");
        aggregator.Gauge("queue.depth", 1);
        Assert.Same(closed, await aggregator.CloseAsync(Ct));
        Assert.Equal("disabled", (await aggregator.FlushAsync(true, Ct)).Status);
        await aggregator.DisposeAsync();
        aggregator.Dispose();
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task M9DisposeAsyncClosesAndDisposeAloneWithAStalledServerReturnsWithinFiveSeconds()
    {
        var (client, handler, _) = AggregatorTests.Client();
        var disposedAsync = new WatchTower15Aggregator(client);
        disposedAsync.Increment("orders.paid");
        await disposedAsync.DisposeAsync();
        Assert.Single(handler.Requests);
        Assert.Equal(1, (await disposedAsync.CloseAsync(Ct)).Requests);

        var stalled = new TaskCompletionSource<HttpResponseMessage>();
        using var stalledHandler = new RecordingHandler((_, _) => stalled.Task);
        var stalledClient = new WatchTower15Client(new WatchTower15ClientOptions
        {
            MetricsToken = Keys.Metrics(),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = stalledHandler,
        });
        var aggregator = new WatchTower15Aggregator(stalledClient, new AggregatorOptions { Timeout = TimeSpan.FromSeconds(10) });
        aggregator.Increment("orders.paid");
        var watch = Stopwatch.StartNew();
        aggregator.Dispose();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(7), "Dispose blocked for " + watch.Elapsed);
        Assert.Single(stalledHandler.Requests);
        stalled.TrySetCanceled(Ct);
    }

    [Fact]
    public async Task M11OneWarningPerRunWithSomethingToSayNoneForACleanRun()
    {
        var logs = new CapturingLoggerFactory();
        var (client, _, clock) = AggregatorTests.Client((request, n) => n == 0 ? IngestTests.Failure(401, "{}") : Ok(request), logs);
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        aggregator.Increment("orders.paid");
        aggregator.Increment("Bad Key");
        clock.Advance(TimeSpan.FromSeconds(65));
        await aggregator.FlushAsync(cancellationToken: Ct);
        var warning = Assert.Single(logs.Records, r => r.Category == "WatchTower15.Metrics");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("stop reason auth", warning.Message, StringComparison.Ordinal);
        Assert.Contains("auth=1, invalid_key=1", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Keys.Metrics(), warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("orders.paid", warning.Message, StringComparison.Ordinal);

        var clean = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(1, clean.BucketsSent);
        Assert.Single(logs.Records, r => r.Category == "WatchTower15.Metrics");
        Assert.Null((await aggregator.FlushAsync(cancellationToken: Ct)).StopReason);
        Assert.Single(logs.Records, r => r.Category == "WatchTower15.Metrics");
    }

    [Fact]
    public async Task M12FinalFlushesOfTheOpenMinuteGoUnderTheirSendCountAndTheLoopRunsOn()
    {
        var (client, handler, clock) = AggregatorTests.Client();
        var aggregator = new WatchTower15Aggregator(client);
        aggregator.Increment("orders.paid");
        var first = await aggregator.FlushAsync(true, Ct);
        Assert.Equal(1, first.Requests);
        aggregator.Increment("orders.paid");
        var second = await aggregator.FlushAsync(true, Ct);
        Assert.Equal(1, second.Requests);
        var minute = AggregatorTests.MinuteZero / 60;
        Assert.Equal(ChunkJson(handler.Requests[0]), ChunkJson(handler.Requests[1]));
        Assert.Equal(Frozen(aggregator, minute, 0, ChunkJson(handler.Requests[0]), "o0"), handler.Requests[0].Header("Idempotency-Key"));
        Assert.Equal(Frozen(aggregator, minute, 0, ChunkJson(handler.Requests[1]), "o1"), handler.Requests[1].Header("Idempotency-Key"));

        // The loop still runs: a count after the final flushes goes when its minute closes, under the closed minute's key.
        aggregator.Increment("orders.paid", 5);
        clock.Advance(TimeSpan.FromSeconds(55));
        await AggregatorTests.WaitFor(() => handler.Requests.Count == 3);
        Assert.Equal(5d, AggregatorTests.Sent(handler.Requests[2])["orders.paid"].Value);
        Assert.Equal(Frozen(aggregator, minute, 0, ChunkJson(handler.Requests[2])), handler.Requests[2].Header("Idempotency-Key"));
        await aggregator.CloseAsync(Ct);
    }

    [Fact]
    public async Task M13TheTokenProviderThrowingReturningEmptyAndMeetingA401()
    {
        var calls = 0;
        var mode = "throw";
        var handler = new RecordingHandler((request, n) => mode == "401" && n == 0 ? IngestTests.Failure(401, "{}") : Ok(request));
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(AggregatorTests.MinuteZero + 10));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = clock,
            MetricsTokenProvider = _ =>
            {
                calls++;
                return mode switch
                {
                    "throw" => throw new InvalidOperationException("The vault is down."),
                    "empty" => new ValueTask<string>(string.Empty),
                    _ => new ValueTask<string>(Keys.Metrics()),
                };
            },
        });
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { ManualFlush = true });
        aggregator.Increment("orders.paid");
        clock.Advance(TimeSpan.FromSeconds(65));
        Assert.Equal("internal", (await aggregator.FlushAsync(cancellationToken: Ct)).StopReason);
        mode = "empty";
        Assert.Equal("config", (await aggregator.FlushAsync(cancellationToken: Ct)).StopReason);
        Assert.Empty(handler.Requests);

        mode = "401";
        Assert.Equal("auth", (await aggregator.FlushAsync(cancellationToken: Ct)).StopReason);
        var before = calls;
        var sent = await aggregator.FlushAsync(cancellationToken: Ct);
        Assert.Equal(1, sent.BucketsSent);
        Assert.True(calls > before, "the memo was not forgotten after the 401");
        Assert.Equal(2, handler.Requests.Count);
        handler.Dispose();
    }

    /// <summary>A real client (its core and clock) whose ingest publishers are substitutes.</summary>
    private sealed class StubClient : WatchTower15Client
    {
        private readonly IngestClient _ingest;

        internal StubClient(WatchTower15Client real, IngestClient ingest)
            : base(new WatchTower15ClientOptions { MetricsToken = Keys.Metrics(), TimeProvider = real.Core.Time })
        {
            _ingest = ingest;
        }

        public override IngestClient Ingest => _ingest;
    }
}
