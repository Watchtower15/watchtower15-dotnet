using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;
using WatchTower15.Logging;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Serilog.Tests;

/// <summary>§9.4 L9-L11: the Serilog sink, both <c>WriteTo</c> overloads, the mapping and its property rule (D21), at Serilog's floor 4.0.0.</summary>
public class SinkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A client on its own log token (each test another, so the process-wide breaker of one never holds another) whose transport answers by function.
    /// </summary>
    private static (WatchTower15Client Client, RecordingHandler Handler) Client(char token, Func<RecordedRequest, int, HttpResponseMessage>? answer = null)
    {
        var handler = new RecordingHandler(answer ?? ((request, _) => Accepted(request)));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            LogsToken = Keys.Logs(token),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = new RecordingClock(),
        });
        return (client, handler);
    }

    private static byte[] Gunzip(byte[] body)
    {
        using var input = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static JsonElement[] Lines(RecordedRequest request)
        => JsonDocument.Parse(Gunzip(request.Body)).RootElement.GetProperty("lines").EnumerateArray().ToArray();

    private static HttpResponseMessage Accepted(RecordedRequest request)
        => RecordingHandler.Json(202, $"{{\"status\":\"success\",\"data\":{{\"accepted\":true,\"lines\":{Lines(request).Length},\"batch_id\":\"b\"}}}}");

    private static HttpResponseMessage Failure(int status)
        => RecordingHandler.Json(status, $"{{\"status\":\"failure\",\"status_code\":{status},\"data\":{{\"code\":\"unavailable\"}},\"message\":\"No.\"}}");

    private static LogEvent Event(LogEventLevel level, string template, params LogEventProperty[] properties)
        => new(new DateTimeOffset(2026, 12, 4, 10, 0, 0, 7, TimeSpan.FromHours(1)), level, null, new MessageTemplateParser().Parse(template), properties);

    [Fact]
    public async Task L9EachLevelByTheMapThePropertiesAsJsonAndTheStream()
    {
        var (client, handler) = Client('1');
        var sink = new WatchTower15Sink(client);
        var source = new LogEventProperty("SourceContext", new ScalarValue("app.orders"));
        var events = new[] { LogEventLevel.Verbose, LogEventLevel.Debug, LogEventLevel.Information, LogEventLevel.Warning, LogEventLevel.Error, LogEventLevel.Fatal }
            .Select(level => Event(level, "at " + level, source)).ToList();
        events.Add(Event(
            LogEventLevel.Information,
            "Order {Order} shipped",
            source,
            new LogEventProperty("Order", new ScalarValue(1042)),
            new LogEventProperty("Ratio", new ScalarValue(double.NaN)),
            new LogEventProperty("Tags", new SequenceValue(new[] { new ScalarValue("a"), new ScalarValue(2) })),
            new LogEventProperty("Item", new StructureValue(new[] { new LogEventProperty("Sku", new ScalarValue("x-1")), new LogEventProperty("Qty", new ScalarValue(2)) }, "Item")),
            new LogEventProperty("Totals", new DictionaryValue(new[] { new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue(7), new ScalarValue(true)) }))));
        events.Add(new LogEvent(DateTimeOffset.UnixEpoch, LogEventLevel.Error, new InvalidOperationException("broken"), new MessageTemplateParser().Parse("failed"), Array.Empty<LogEventProperty>()));

        await sink.EmitBatchAsync(events);
        Assert.Equal(8, sink.LastReport!.LinesSent);
        var sent = Lines(Assert.Single(handler.Requests));
        Assert.Equal("debug,debug,info,warning,error,critical,info,error", string.Join(",", sent.Select(l => l.GetProperty("log_level").GetString())));
        Assert.Equal("at Verbose {\"SourceContext\":\"app.orders\"}", sent[0].GetProperty("message").GetString());
        Assert.Equal("app.orders", sent[0].GetProperty("stream_name").GetString());
        Assert.Equal("2026-12-04T09:00:00.007Z", sent[0].GetProperty("logged_at").GetString());
        Assert.Equal(
            "Order 1042 shipped {\"SourceContext\":\"app.orders\",\"Order\":1042,\"Ratio\":\"NaN\",\"Tags\":[\"a\",2],\"Item\":{\"Sku\":\"x-1\",\"Qty\":2},\"Totals\":{\"7\":true}}",
            sent[6].GetProperty("message").GetString());
        Assert.StartsWith("failed\nSystem.InvalidOperationException: broken", sent[7].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.False(sent[7].TryGetProperty("stream_name", out _));

        // The sink's stream wins over SourceContext.
        var streamed = new WatchTower15Sink(client, "checkout");
        await streamed.EmitBatchAsync(new[] { Event(LogEventLevel.Information, "x", source) });
        Assert.Equal("checkout", Lines(handler.Requests[1])[0].GetProperty("stream_name").GetString());
    }

    [Fact]
    public void L9WriteToTheClientOverloadSendsOnDispose()
    {
        var (client, handler) = Client('2');
        using (var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.WatchTower15(client, stream: "checkout").CreateLogger())
        {
            logger.ForContext("SourceContext", "app.orders").Information("Order {Order} shipped", 1042);
            logger.Verbose("quiet");
        }

        var sent = handler.Requests.SelectMany(Lines).ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal("Order 1042 shipped {\"Order\":1042,\"SourceContext\":\"app.orders\"}", sent[0].GetProperty("message").GetString());
        Assert.Equal("checkout", sent[0].GetProperty("stream_name").GetString());
        Assert.Equal("debug", sent[1].GetProperty("log_level").GetString());
    }

    [Fact]
    public async Task L10AFailingServerThrowsNothingIsCountedByReasonAndSerilogSendsNoRetryOfItsOwn()
    {
        var (client, handler) = Client('3', (_, _) => Failure(500));
        var sink = new WatchTower15Sink(client);
        await sink.EmitBatchAsync(new[] { Event(LogEventLevel.Error, "one"), Event(LogEventLevel.Error, "two") });
        Assert.Equal(0, sink.LastReport!.LinesSent);
        Assert.Equal(2, sink.LastReport.NotSent["rejected_500"]);
        Assert.Equal(2, handler.Requests.Count);

        var (failing, failingHandler) = Client('4', (_, _) => Failure(503));
        using (var logger = new LoggerConfiguration().WriteTo.WatchTower15(failing).CreateLogger())
        {
            logger.Error("lost");
        }

        // The shipper's one retry, then nothing: the sink never threw, so Serilog's batching never retried the batch.
        await Task.Delay(200, Ct);
        Assert.Equal(2, failingHandler.Requests.Count);
    }

    [Fact]
    public async Task L11TheTokenOverloadThroughSettingsConfigurationTheSdksOwnEventsDroppedAndCloseAndFlush()
    {
        var bodies = new List<byte[]>();
        await using var server = new LocalServer(async (request, stream, ct) =>
        {
            lock (bodies)
            {
                bodies.Add(request.Body);
            }

            await LocalServer.JsonAsync(stream, 202, "{\"status\":\"success\",\"data\":{\"accepted\":true,\"lines\":1,\"batch_id\":\"b\"}}", ct);
        });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Serilog:Using:0"] = "WatchTower15.Serilog",
            ["Serilog:MinimumLevel"] = "Debug",
            ["Serilog:WriteTo:0:Name"] = "WatchTower15",
            ["Serilog:WriteTo:0:Args:logsToken"] = Keys.Logs('5'),
            ["Serilog:WriteTo:0:Args:ingestUrl"] = server.Url.ToString(),
            ["Serilog:WriteTo:0:Args:stream"] = "configured",
        }).Build();

        Log.Logger = new LoggerConfiguration().ReadFrom.Configuration(configuration).CreateLogger();
        Log.Information("from settings");
        Log.ForContext("SourceContext", "WatchTower15.Http").Warning("the SDK's own");
        Log.ForContext("SourceContext", "WatchTower15").Warning("the SDK's own");
        Log.CloseAndFlush();

        var sent = bodies.SelectMany(b => JsonDocument.Parse(Gunzip(b)).RootElement.GetProperty("lines").EnumerateArray()).ToArray();
        var line = Assert.Single(sent);
        Assert.Equal("from settings", line.GetProperty("message").GetString());
        Assert.Equal("configured", line.GetProperty("stream_name").GetString());
    }

    [Fact]
    public async Task L11AMalformedTokenNeverThrowsItsLinesAreCountedConfig()
    {
        var shipper = new LogShipper(() => new WatchTower15Client(new WatchTower15ClientOptions { LogsToken = "wt15ls_not-a-token" }));
        var sink = new WatchTower15Sink(shipper, null);
        await sink.EmitBatchAsync(new[] { Event(LogEventLevel.Information, "lost") });
        Assert.Equal(1, sink.LastReport!.NotSent["config"]);

        using var logger = new LoggerConfiguration().WriteTo.WatchTower15("wt15ls_not-a-token", "not a url").CreateLogger();
        logger.Information("never thrown");
    }
}
