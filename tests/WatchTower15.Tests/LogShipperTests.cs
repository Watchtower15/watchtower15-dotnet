using System.Text.Json;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using WatchTower15.Logging;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.4 L4, L5: the log shipper's bounds, PHP's reasons table, the process-wide breaker, the probe and the one report (D19).</summary>
public class LogShipperTests
{
    private const long Now = 1_798_761_600_000;

    private static readonly string[] OneBatch = { "b" };

    private static readonly string[] OneKey = { "k" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A client on the log source token (none when <paramref name="logsToken"/> is false) whose transport answers by function, on a recording clock.</summary>
    internal static (WatchTower15Client Client, RecordingHandler Handler, RecordingClock Clock, CapturingLoggerFactory Logs) Client(
        Func<RecordedRequest, int, Task<HttpResponseMessage>>? answer = null, bool logsToken = true)
    {
        var handler = new RecordingHandler(answer ?? ((request, _) => Task.FromResult(IngestTests.Accepted(request))));
        var clock = new RecordingClock();
        var logs = new CapturingLoggerFactory();
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            LogsToken = logsToken ? Keys.Logs() : null,
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = clock,
            LoggerFactory = logs,
        });
        return (client, handler, clock, logs);
    }

    internal static LogLine[] Lines(int count, string prefix = "line") => Enumerable.Range(0, count).Select(i => new LogLine { Message = prefix + " " + i }).ToArray();

    internal static JsonElement[] SentLines(RecordedRequest request)
        => JsonDocument.Parse(IngestTests.Gunzip(request.Body)).RootElement.GetProperty("lines").EnumerateArray().ToArray();

    private static LogShipper Shipper(WatchTower15Client client, LogBreaker? breaker = null) => new(() => client, breaker ?? new LogBreaker());

    private static (string Category, Microsoft.Extensions.Logging.LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Pairs)[] Reports(
        CapturingLoggerFactory logs) => logs.Entries.Where(e => e.Category == "WatchTower15.Logs").ToArray();

    public static TheoryData<string, string, long?, bool> ReasonsTable() => new()
    {
        // case, reason, the stop or hold it opens (ms; null for none), whether it is standing (reported at most hourly)
        { "stop", "volume_limit", 120_000, false },
        { "stop-no-time", "volume_limit", 3_600_000, false },
        { "throttle", "rate_limited", 30_000, false },
        { "throttle-no-wait", "rate_limited", 60_000, false },
        { "connection", "connection", 60_000, false },
        { "403", "rejected_403", 60_000, false },
        { "5xx", "rejected_503", 60_000, false },
        { "3xx", "rejected_302", null, true },
        { "404", "rejected_404", null, true },
        { "422", "rejected_422", null, false },
    };

    private static HttpResponseMessage Failing(string failure) => failure switch
    {
        "stop" => IngestTests.Failure(429, $"{{\"code\":\"log_volume_limit_reached\",\"resumes_at\":{Now + 120_000}}}"),
        "stop-no-time" => IngestTests.Failure(429, "{\"code\":\"log_volume_limit_reached\"}"),
        "throttle" => RecordingHandler.Json(429, "{\"status\":\"failure\",\"data\":{\"code\":\"rate_limited\"},\"message\":\"Slow.\"}", ("Retry-After", "30")),
        "throttle-no-wait" => IngestTests.Failure(429, "{\"code\":\"rate_limited\"}"),
        "connection" => throw new HttpRequestException("refused", new System.Net.Sockets.SocketException(111)),
        "403" => IngestTests.Failure(403, "{\"code\":\"forbidden\"}"),
        "5xx" => IngestTests.Failure(503, "{\"code\":\"unavailable\"}"),
        "3xx" => RecordingHandler.Json(302, "{}", ("Location", "https://elsewhere.example.test/")),
        "404" => IngestTests.Failure(404, "{\"code\":\"not_found\"}"),
        _ => IngestTests.Failure(422, "{\"code\":\"idempotency_key_reused\"}"),
    };

    [Theory]
    [MemberData(nameof(ReasonsTable))]
    public async Task L4PhpsReasonsTableTheStopOrHoldAndOneReport(string failure, string reason, long? holdMs, bool standing)
    {
        var failing = true;
        var (client, handler, clock, logs) = Client((request, _) =>
            Task.FromResult(failing ? Failing(failure) : IngestTests.Accepted(request)));
        var shipper = Shipper(client);

        var report = await shipper.ShipAsync(Lines(3), Ct);

        // The hold runs from the failure, after any retry's wait (the recording clock moves by each).
        var failedAt = clock.GetUtcNow().ToUnixTimeMilliseconds();
        Assert.Equal(0, report.LinesSent);
        Assert.Equal($"{reason}=3", string.Join(",", report.NotSent.Select(e => e.Key + "=" + e.Value)));
        var first = Assert.Single(Reports(logs));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, first.Level);
        Assert.True(first.Pairs["wt15_report"] is true);
        Assert.Equal(3, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(first.Pairs["wt15_lines"])[reason]);
        Assert.StartsWith("WatchTower15 logs: lines not sent: " + reason + " 3", first.Message, StringComparison.Ordinal);
        if (holdMs is { } hold)
        {
            Assert.Equal(LogLine.FormatTime(DateTimeOffset.FromUnixTimeMilliseconds(failedAt + hold)), first.Pairs["wt15_until"]);
        }
        else
        {
            Assert.False(first.Pairs.ContainsKey("wt15_until"));
        }

        // The stop or the hold: the next flush sends nothing until it ends.
        var requests = handler.Requests.Count;
        var again = await shipper.ShipAsync(Lines(2), Ct);
        if (holdMs is not null)
        {
            var waiting = reason == "volume_limit" ? "volume_limit" : "held";
            Assert.Equal($"{waiting}=2", string.Join(",", again.NotSent.Select(e => e.Key + "=" + e.Value)));
            Assert.Equal(requests, handler.Requests.Count);
            Assert.Equal(2, Reports(logs).Length);
            clock.Advance(TimeSpan.FromMilliseconds(holdMs.Value + 1));
            failing = false;
            var after = await shipper.ShipAsync(Lines(2), Ct);
            Assert.Equal(2, after.LinesSent);
            Assert.Empty(after.NotSent);
        }
        else
        {
            Assert.True(handler.Requests.Count > requests);
            Assert.Equal(2, again.NotSent[reason]);

            // A standing condition is reported at most hourly; any other each flush.
            Assert.Equal(standing ? 1 : 2, Reports(logs).Length);
            if (standing)
            {
                clock.Advance(TimeSpan.FromHours(1));
                await shipper.ShipAsync(Lines(1), Ct);
                Assert.Equal(2, Reports(logs).Length);
            }
        }
    }

    [Fact]
    public async Task L4AnExceptionThePublisherThrowsIsInternalAndNothingIsThrown()
    {
        var (real, _, _, logs) = Client();
        var publisher = Substitute.For<LogsIngestClient>();
        publisher.PushAsync(Arg.Any<IEnumerable<LogLine>>(), Arg.Any<RequestOptions?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));
        var ingest = Substitute.For<IngestClient>();
        ingest.Logs.Returns(publisher);
        var client = new StubClient(real, ingest, logs);

        var report = await Shipper(client).ShipAsync(Lines(4), Ct);
        Assert.Equal(0, report.LinesSent);
        Assert.Equal(4, report.NotSent["internal"]);
        Assert.Single(Reports(logs));
    }

    [Fact]
    public async Task L4APushIsBoundedAtThreeSecondsOneRetryAndATwoSecondWaitWithNoCallerKey()
    {
        var (real, _, _, logs) = Client();
        RequestOptions? seen = null;
        var publisher = Substitute.For<LogsIngestClient>();
        publisher.PushAsync(Arg.Any<IEnumerable<LogLine>>(), Arg.Do<RequestOptions?>(o => seen = o), Arg.Any<CancellationToken>())
            .Returns(new IngestResult("logs", true, 1, 1, new Dictionary<RejectionReason, long>(), OneBatch, OneKey, 1, Array.Empty<JsonElement>()));
        var ingest = Substitute.For<IngestClient>();
        ingest.Logs.Returns(publisher);

        var report = await Shipper(new StubClient(real, ingest, logs)).ShipAsync(Lines(1), Ct);
        Assert.Equal(1, report.LinesSent);
        Assert.NotNull(seen);
        Assert.Equal(TimeSpan.FromSeconds(3), seen!.Timeout);
        Assert.Equal(1, seen.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(2), seen.MaxRetryWait);
        Assert.Null(seen.IdempotencyKey);
    }

    [Fact]
    public async Task L4AThrottleWithinTwoSecondsIsRetriedAndSentAndA5xxOnlyAfterItsOneRetry()
    {
        var (client, handler, clock, _) = Client((request, n) => Task.FromResult(n == 0
            ? RecordingHandler.Json(429, "{\"status\":\"failure\",\"data\":{\"code\":\"rate_limited\"},\"message\":\"Slow.\"}", ("Retry-After", "2"))
            : IngestTests.Accepted(request)));
        var report = await Shipper(client).ShipAsync(Lines(1), Ct);
        Assert.Equal(1, report.LinesSent);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Header("Idempotency-Key"), handler.Requests[1].Header("Idempotency-Key"));
        Assert.Contains(TimeSpan.FromSeconds(2), clock.Waits);

        var (failing, failingHandler, _, _) = Client((_, _) => Task.FromResult(IngestTests.Failure(503, "{\"code\":\"unavailable\"}")));
        var failed = await Shipper(failing).ShipAsync(Lines(1), Ct);
        Assert.Equal(1, failed.NotSent["rejected_503"]);
        Assert.Equal(2, failingHandler.Requests.Count);
    }

    [Fact]
    public async Task L4NoTokenAConfigurationErrorABlankMessageAndTheStreamRule()
    {
        var (none, noneHandler, clock, logs) = Client(logsToken: false);
        var shipper = Shipper(none);
        var first = await shipper.ShipAsync(Lines(2), Ct);
        Assert.Equal(2, first.NotSent["missing_token"]);
        Assert.Empty(noneHandler.Requests);
        for (var i = 0; i < 9; i++)
        {
            await shipper.ShipAsync(Lines(1), Ct);
        }

        Assert.Single(Reports(logs));
        clock.Advance(TimeSpan.FromHours(1));
        await shipper.ShipAsync(Lines(1), Ct);
        Assert.Equal(2, Reports(logs).Length);

        var refused = new LogShipper(() => throw new ClientConfigurationException("`LogsToken` is malformed."), new LogBreaker());
        var config = await refused.ShipAsync(Lines(3), Ct);
        Assert.Equal(3, config.NotSent["config"]);
        Assert.Equal(0, config.LinesSent);

        var (client, handler, _, _) = Client();
        var lines = new[]
        {
            new LogLine { Message = "first", StreamName = "app.billing" },
            new LogLine { Message = "  " },
            new LogLine { Message = "third", StreamName = "my app" },
            new LogLine { Message = "fourth", StreamName = new string('s', 256) },
        };
        var report = await Shipper(client).ShipAsync(lines, Ct);
        Assert.Equal(3, report.LinesSent);
        Assert.Equal("invalid_payload=1", string.Join(",", report.NotSent.Select(e => e.Key + "=" + e.Value)));
        var sent = SentLines(Assert.Single(handler.Requests));
        Assert.Equal("app.billing", sent[0].GetProperty("stream_name").GetString());
        Assert.False(sent[1].TryGetProperty("stream_name", out _));
        Assert.False(sent[2].TryGetProperty("stream_name", out _));
        Assert.Equal("my app", lines[2].StreamName);

        Assert.Equal(0, (await Shipper(client).ShipAsync(Array.Empty<LogLine>(), Ct)).LinesSent);
        Assert.Equal(0, (await Shipper(client).ShipAsync(null, Ct)).LinesSent);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task L4LinesDroppedBeforeTheShipperJoinTheCountsAndTheReportButNotTheLinesSent()
    {
        var (client, _, _, logs) = Client();
        var report = await Shipper(client).ShipAsync(Lines(5), new Dictionary<string, int> { ["overflow"] = 2 }, Ct);
        Assert.Equal(5, report.LinesSent);
        Assert.Equal("overflow=2", string.Join(",", report.NotSent.Select(e => e.Key + "=" + e.Value)));
        Assert.Contains("overflow 2", Assert.Single(Reports(logs)).Message, StringComparison.Ordinal);

        var onlyPending = await Shipper(client).ShipAsync(null, new Dictionary<string, int> { ["closed"] = 1 }, Ct);
        Assert.Equal(0, onlyPending.LinesSent);
        Assert.Equal(1, onlyPending.NotSent["closed"]);
    }

    [Fact]
    public async Task L4TheBreakerIsPerTokenAndSharedByEveryShipperOnIt()
    {
        var breaker = new LogBreaker();
        var (client, handler, _, _) = Client((_, _) => Task.FromResult(IngestTests.Failure(403, "{\"code\":\"forbidden\"}")));
        Assert.Equal(1, (await Shipper(client, breaker).ShipAsync(Lines(1), Ct)).NotSent["rejected_403"]);

        // Another shipper on the same token waits; one on another token sends.
        var (same, sameHandler, _, _) = Client();
        Assert.Equal(1, (await Shipper(same, breaker).ShipAsync(Lines(1), Ct)).NotSent["held"]);
        Assert.Empty(sameHandler.Requests);
        var other = new WatchTower15Client(new WatchTower15ClientOptions
        {
            LogsToken = Keys.Logs('d'),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = sameHandler,
            TimeProvider = new RecordingClock(),
        });
        Assert.Equal(1, (await Shipper(other, breaker).ShipAsync(Lines(1), Ct)).LinesSent);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task L5WhenTheStopEndsOneFlushProbesAndTheOtherWaits()
    {
        var breaker = new LogBreaker();
        var stage = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (client, handler, clock, _) = Client(async (request, _) =>
        {
            switch (Volatile.Read(ref stage))
            {
                case 0:
                    return IngestTests.Failure(429, $"{{\"code\":\"log_volume_limit_reached\",\"resumes_at\":{Now + 60_000}}}");
                case 1:
                    await gate.Task;
                    return IngestTests.Accepted(request);
                default:
                    return IngestTests.Accepted(request);
            }
        });
        var a = Shipper(client, breaker);
        var b = Shipper(client, breaker);
        Assert.Equal(1, (await a.ShipAsync(Lines(1), Ct)).NotSent["volume_limit"]);
        Assert.Equal(1, (await b.ShipAsync(Lines(1), Ct)).NotSent["volume_limit"]);

        clock.Advance(TimeSpan.FromSeconds(61));
        Volatile.Write(ref stage, 1);
        var probe = a.ShipAsync(Lines(2, "probe"), Ct);
        while (handler.Requests.Count < 2)
        {
            await Task.Delay(10, Ct);
        }

        var waits = await b.ShipAsync(Lines(3, "waits"), Ct);
        Assert.Equal(3, waits.NotSent["volume_limit"]);
        Assert.Equal(2, handler.Requests.Count);

        gate.SetResult(true);
        Assert.Equal(2, (await probe).LinesSent);
        Volatile.Write(ref stage, 2);
        Assert.Equal(3, (await b.ShipAsync(Lines(3), Ct)).LinesSent);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task L5AProbeThatFailsOpensANewHold()
    {
        var breaker = new LogBreaker();
        var (client, handler, clock, _) = Client((_, _) => Task.FromResult(IngestTests.Failure(403, "{\"code\":\"forbidden\"}")));
        var shipper = Shipper(client, breaker);
        await shipper.ShipAsync(Lines(1), Ct);
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, (await shipper.ShipAsync(Lines(1), Ct)).NotSent["rejected_403"]);
        Assert.Equal(1, (await shipper.ShipAsync(Lines(1), Ct)).NotSent["held"]);
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>A client whose ingest publishers are substitutes, on a real client's clock and a capturing logger factory.</summary>
    private sealed class StubClient : WatchTower15Client
    {
        private readonly IngestClient _ingest;

        internal StubClient(WatchTower15Client real, IngestClient ingest, CapturingLoggerFactory logs)
            : base(new WatchTower15ClientOptions { LogsToken = Keys.Logs(), TimeProvider = real.Core.Time, LoggerFactory = logs })
        {
            _ingest = ingest;
        }

        public override IngestClient Ingest => _ingest;
    }
}
