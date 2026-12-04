using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using WatchTower15.Logging;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.4 L1-L3, L6-L8, L12, L13: the logger provider, its line, D19's value rule, the queue, the task, the category guard and closing (D19).</summary>
public class LoggerProviderTests
{
    private static readonly Action<ILogger, int, Exception?> OrderShipped =
        LoggerMessage.Define<int>(LogLevel.Information, new EventId(1, "Shipped"), "Order {Order} shipped");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WatchTower15LoggerProvider Provider(WatchTower15Client client, WatchTower15LoggerOptions? options = null, LogBreaker? breaker = null)
        => new(() => client, options ?? new WatchTower15LoggerOptions { ManualFlush = true }, client.Core.Time, breaker ?? new LogBreaker());

    private static (WatchTower15Client Client, RecordingHandler Handler, FakeTimeProvider Clock) PlainClockClient(
        Func<RecordedRequest, int, Task<HttpResponseMessage>>? answer = null, TimeProvider? time = null)
    {
        var handler = new RecordingHandler(answer ?? ((request, _) => Task.FromResult(IngestTests.Accepted(request))));
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            LogsToken = Keys.Logs(),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = time ?? clock,
        });
        return (client, handler, clock);
    }

    private static JsonElement[] AllSent(RecordingHandler handler) => handler.Requests.SelectMany(LogShipperTests.SentLines).ToArray();

    private static void Log(ILogger logger, LogLevel level, string message, IReadOnlyList<KeyValuePair<string, object?>>? pairs = null, Exception? exception = null)
    {
        var state = pairs ?? Array.Empty<KeyValuePair<string, object?>>();
        logger.Log(level, default, state, exception, (_, _) => message);
    }

    [Fact]
    public async Task L1EachLevelByTheMapAndNoneIsNotEnabled()
    {
        var (client, handler, _, _) = LogShipperTests.Client();
        var provider = Provider(client);
        var logger = provider.CreateLogger("app.orders");
        foreach (var level in new[] { LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical, LogLevel.None })
        {
            Log(logger, level, "at " + level);
        }

        Assert.False(logger.IsEnabled(LogLevel.None));
        Assert.True(logger.IsEnabled(LogLevel.Trace));
        Assert.Equal(6, provider.QueuedLines);
        var report = await provider.FlushAsync(Ct);
        Assert.Equal(6, report.LinesSent);
        var sent = LogShipperTests.SentLines(Assert.Single(handler.Requests));
        Assert.Equal("debug,debug,info,warning,error,critical", string.Join(",", sent.Select(l => l.GetProperty("log_level").GetString())));
        Assert.Equal("at Trace", sent[0].GetProperty("message").GetString());
        Assert.Equal("2027-01-01T00:00:00.000Z", sent[0].GetProperty("logged_at").GetString());
    }

    [Fact]
    public async Task L2TheMessageItsPairsScopesTheExceptionAndTheTransform()
    {
        var (client, handler, _, _) = LogShipperTests.Client();
        var provider = Provider(client, new WatchTower15LoggerOptions
        {
            ManualFlush = true,
            IncludeScopes = true,
            Transform = line => line.Message!.Contains("drop me", StringComparison.Ordinal)
                ? null
                : new LogLine { Message = line.Message.Replace("hunter2", "***", StringComparison.Ordinal), LogLevel = line.LogLevel, StreamName = line.StreamName },
        });
        var logger = provider.CreateLogger("app.orders");
        OrderShipped(logger, 1042, null);
        using (logger.BeginScope(new Dictionary<string, object?> { ["RequestId"] = "r-1" }))
        using (logger.BeginScope("checkout"))
        {
            Log(logger, LogLevel.Information, "scoped");
        }

        var failure = new InvalidOperationException("broken");
        Log(logger, LogLevel.Error, "failed", exception: failure);
        Log(logger, LogLevel.Information, "password hunter2");
        Log(logger, LogLevel.Information, "drop me");

        await provider.FlushAsync(Ct);
        var sent = AllSent(handler).Select(l => l.GetProperty("message").GetString()).ToArray();
        Assert.Equal(4, sent.Length);
        Assert.Equal("Order 1042 shipped {\"Order\":1042}", sent[0]);
        Assert.Equal("scoped [{\"RequestId\":\"r-1\"},\"checkout\"]", sent[1]);
        Assert.Equal("failed\n" + failure, sent[2]);
        Assert.Equal("password ***", sent[3]);
    }

    [Fact]
    public async Task L2ValuesAreWrittenByD19sRuleWithNoReflection()
    {
        var (client, handler, _, _) = LogShipperTests.Client();
        var provider = Provider(client);
        var guid = new Guid("0b8f0f0e-6a43-4c55-9d2a-6a2e4b3f1c01");
        using var element = JsonDocument.Parse("{\"a\":[1,true]}");
        var pairs = new List<KeyValuePair<string, object?>>
        {
            new("s", "text"),
            new("l", 42L),
            new("i", 7),
            new("d", double.NaN),
            new("inf", double.PositiveInfinity),
            new("f", 1.5),
            new("m", 2.25m),
            new("b", true),
            new("n", null),
            new("at", new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero)),
            new("g", guid),
            new("bytes", new byte[] { 1, 2, 3 }),
            new("j", element.RootElement.Clone()),
            new("o", new Uri("https://example.test/x")),
            new("{OriginalFormat}", "values"),
        };
        Log(provider.CreateLogger("app"), LogLevel.Information, "values", pairs);
        await provider.FlushAsync(Ct);
        Assert.Equal(
            "values {\"s\":\"text\",\"l\":42,\"i\":7,\"d\":\"NaN\",\"inf\":\"Infinity\",\"f\":1.5,\"m\":2.25,\"b\":true,\"n\":null,"
            + "\"at\":\"2026-12-04T10:00:00.0000000+00:00\",\"g\":\"0b8f0f0e-6a43-4c55-9d2a-6a2e4b3f1c01\",\"bytes\":\"AQID\",\"j\":{\"a\":[1,true]},"
            + "\"o\":\"https://example.test/x\"}",
            LogShipperTests.SentLines(Assert.Single(handler.Requests))[0].GetProperty("message").GetString());
    }

    [Fact]
    public async Task L3AThousandLinesSendAtOnceTenWaitForTheIntervalAndAFullQueueOverflows()
    {
        var (client, handler, clock) = PlainClockClient();
        await using var provider = Provider(client, new WatchTower15LoggerOptions());
        Assert.True(provider.Looping);
        var logger = provider.CreateLogger("app");
        for (var i = 0; i < 1000; i++)
        {
            Log(logger, LogLevel.Information, "line " + i);
        }

        await AggregatorTests.WaitFor(() => handler.Requests.Count == 1);
        Assert.Equal(1000, LogShipperTests.SentLines(handler.Requests[0]).Length);

        // The loop's next interval starts after that push; ten lines wait for it.
        await AggregatorTests.WaitFor(() => provider.QueuedLines == 0);
        for (var i = 0; i < 10; i++)
        {
            Log(logger, LogLevel.Information, "small " + i);
        }

        await Task.Delay(100, Ct);
        Assert.Single(handler.Requests);
        for (var waited = 0; handler.Requests.Count == 1 && waited < 200; waited++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, Ct);
        }

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(10, LogShipperTests.SentLines(handler.Requests[1]).Length);

        var (manualClient, manualHandler, _, _) = LogShipperTests.Client();
        var manual = Provider(manualClient, new WatchTower15LoggerOptions { ManualFlush = true, QueueCapacity = 10_000 });
        var manualLogger = manual.CreateLogger("app");
        for (var i = 0; i < 10_001; i++)
        {
            Log(manualLogger, LogLevel.Information, "line " + i);
        }

        var report = await manual.FlushAsync(Ct);
        Assert.Equal(10_000, report.LinesSent);
        Assert.Equal("overflow=1", string.Join(",", report.NotSent.Select(e => e.Key + "=" + e.Value)));
        Assert.Equal(10, manualHandler.Requests.Count);
    }

    [Fact]
    public async Task L3TheIntervalIsClampedAndTheQueueDefaults()
    {
        var (client, _, _, _) = LogShipperTests.Client();
        Assert.Equal(TimeSpan.FromSeconds(1), Provider(client, new WatchTower15LoggerOptions { ManualFlush = true, FlushInterval = TimeSpan.FromMilliseconds(10) }).Interval);
        Assert.Equal(TimeSpan.FromSeconds(60), Provider(client, new WatchTower15LoggerOptions { ManualFlush = true, FlushInterval = TimeSpan.FromHours(1) }).Interval);
        Assert.Equal(TimeSpan.FromSeconds(5), Provider(client).Interval);
        Assert.Equal(10_000, Provider(client, new WatchTower15LoggerOptions { ManualFlush = true, QueueCapacity = 0 }).QueueCapacity);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task L6ALoggerFactoryRoutedBackIntoTheProviderDropsTheSdksOwnRecords()
    {
        var handler = new RecordingHandler((request, n) => n switch
        {
            0 => IngestTests.Failure(503, "{\"code\":\"unavailable\"}"),
            1 => IngestTests.Accepted(request),
            _ => IngestTests.Failure(400, "{\"code\":\"invalid\"}"),
        });
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            LogsToken = Keys.Logs(),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = new RecordingClock(),
            LoggerFactory = factory,
        });
        var provider = Provider(client);
        factory.AddProvider(provider);
        var logger = factory.CreateLogger("app.orders");

        Log(logger, LogLevel.Information, "hello");
        Assert.Equal(1, (await provider.FlushAsync(Ct)).LinesSent);
        Log(logger, LogLevel.Information, "two");
        Assert.Equal(1, (await provider.FlushAsync(Ct)).NotSent["rejected_400"]);
        await provider.FlushAsync(Ct);

        // The retry (WatchTower15.Http) and the report (WatchTower15.Logs) reached the provider through the factory and were dropped.
        Assert.Equal(0, provider.QueuedLines);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("hello,hello,two", string.Join(",", handler.Requests.SelectMany(LogShipperTests.SentLines).Select(l => l.GetProperty("message").GetString())));
        foreach (var own in new[] { "WatchTower15", "WatchTower15.Http", "WatchTower15.Logs", "WatchTower15.Metrics" })
        {
            Assert.False(provider.CreateLogger(own).IsEnabled(LogLevel.Critical));
        }

        Assert.True(provider.CreateLogger("WatchTower15Shop.Orders").IsEnabled(LogLevel.Information));
    }

    [Fact]
    public async Task L7TheStreamIsTheOptionElseTheCategoryAndAnInvalidOneIsLeftOut()
    {
        var (client, handler, _, _) = LogShipperTests.Client();
        var categories = Provider(client);
        Log(categories.CreateLogger("Program<Worker>"), LogLevel.Information, "angle");
        Log(categories.CreateLogger("app.billing"), LogLevel.Information, "category");
        Log(categories.CreateLogger(string.Empty), LogLevel.Information, "empty");
        await categories.FlushAsync(Ct);
        var optioned = Provider(client, new WatchTower15LoggerOptions { ManualFlush = true, Stream = "checkout" });
        Log(optioned.CreateLogger("app.billing"), LogLevel.Information, "option");
        await optioned.FlushAsync(Ct);

        var sent = AllSent(handler);
        Assert.False(sent[0].TryGetProperty("stream_name", out _));
        Assert.Equal("app.billing", sent[1].GetProperty("stream_name").GetString());
        Assert.False(sent[2].TryGetProperty("stream_name", out _));
        Assert.Equal("checkout", sent[3].GetProperty("stream_name").GetString());
    }

    [Fact]
    public async Task L8CloseSendsWhatIsQueuedALaterRecordIsDroppedAndCounted()
    {
        var (client, handler, clock) = PlainClockClient();
        var provider = Provider(client, new WatchTower15LoggerOptions());
        var logger = provider.CreateLogger("app");
        Log(logger, LogLevel.Warning, "queued one");
        Log(logger, LogLevel.Warning, "queued two");
        var closed = await provider.CloseAsync(Ct);
        Assert.Equal(2, closed.LinesSent);
        Assert.Single(handler.Requests);

        Log(logger, LogLevel.Warning, "after");
        clock.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(50, Ct);
        Assert.Single(handler.Requests);
        var later = await provider.FlushAsync(Ct);
        Assert.Equal(0, later.LinesSent);
        Assert.Equal(1, later.NotSent["closed"]);

        provider.Dispose();
        await provider.DisposeAsync();
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void L8DisposeWithAStalledServerReturnsWithinFiveSeconds()
    {
        var (client, handler, _) = PlainClockClient(
            async (_, _) =>
            {
                await Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken);
                return null!;
            },
            TimeProvider.System);
        var provider = Provider(client, new WatchTower15LoggerOptions { ManualFlush = true });
        Log(provider.CreateLogger("app"), LogLevel.Error, "stalled");
        var watch = Stopwatch.StartNew();
        provider.Dispose();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6.5), $"Dispose took {watch.Elapsed}");
        Assert.NotEmpty(handler.Requests);
    }

    [Fact]
    public async Task L12FlushAfterAFailureReportsTheLinesSentAndNotSentByReason()
    {
        var (client, _, _, _) = LogShipperTests.Client((request, n) => Task.FromResult(n == 1
            ? IngestTests.Failure(422, "{\"code\":\"invalid\"}")
            : IngestTests.Accepted(request)));
        var provider = Provider(client);
        var logger = provider.CreateLogger("app");
        for (var i = 0; i < 2500; i++)
        {
            Log(logger, LogLevel.Information, "line " + i);
        }

        var failed = await provider.FlushAsync(Ct);
        Assert.Equal(1000, failed.LinesSent);
        Assert.Equal("rejected_422=1500", string.Join(",", failed.NotSent.Select(e => e.Key + "=" + e.Value)));

        Log(logger, LogLevel.Information, "next");
        var next = await provider.FlushAsync(Ct);
        Assert.Equal(1, next.LinesSent);
        Assert.Empty(next.NotSent);
    }

    [Fact]
    public async Task L13ManualFlushSendsNothingUntilFlushAsyncThenThreeChunksUnderThreeKeys()
    {
        var (client, handler, clock) = PlainClockClient();
        var provider = Provider(client, new WatchTower15LoggerOptions { ManualFlush = true, QueueCapacity = 3000 });
        Assert.False(provider.Looping);
        var logger = provider.CreateLogger("app");
        for (var i = 0; i < 2500; i++)
        {
            Log(logger, LogLevel.Information, "line " + i);
        }

        for (var minute = 0; minute < 10; minute++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        await Task.Delay(50, Ct);
        Assert.Empty(handler.Requests);
        var report = await provider.FlushAsync(Ct);
        Assert.Equal(2500, report.LinesSent);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(3, handler.Requests.Select(r => r.Header("Idempotency-Key")).Distinct().Count());
        Assert.Equal("1000,1000,500", string.Join(",", handler.Requests.Select(r => LogShipperTests.SentLines(r).Length)));
    }
}
