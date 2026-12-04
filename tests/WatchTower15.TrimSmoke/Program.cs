// The trimmed publish's smoke (D27, P3): published with PublishTrimmed, the trim analysis' warnings as errors, then run offline (the recipe's
// recipe:trim cell, --network none). It touches every part of the three packages' trimmed surface that holds reflection risk: the source-generated
// JSON (an answer and a page decoded, a model built by the factory), the ingest publishers' hand-written wire form, the aggregator, the logger
// provider, and Hosting's AddWatchTower15 (the configuration binding generator) with Logging.AddWatchTower15, started and stopped. Nothing leaves the
// process: the client's transport is a local handler, and the host is given no ingest credential, so its stop sends nothing.
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WatchTower15;
using WatchTower15.Ingest;
using WatchTower15.Logging;
using WatchTower15.Metrics;
using WatchTower15.Models;
using WatchTower15.Tests.Support;

var failures = new List<string>();
void Check(bool ok, string what)
{
    if (!ok)
    {
        failures.Add(what);
    }
}

using var handler = new SmokeHandler();
var client = new WatchTower15Client(new WatchTower15ClientOptions
{
    ApiKey = Keys.ApiKey(),
    MetricsToken = Keys.Metrics(),
    LogsToken = Keys.Logs(),
    ApiUrl = new Uri("https://rest.smoke.test/v1"),
    IngestUrl = new Uri("https://ingest.smoke.test"),
    Transport = handler,
});

// The REST API: one answer and one page, through the source-generated context.
var me = await client.MeAsync().ConfigureAwait(false);
Check(me.Value.User.Name == "Smoke" && me.Value.Organisation.Name == "Smoke Org", "MeAsync decoded the answer");
var servers = new List<ServersListItem>();
await foreach (var server in client.Servers.ListAsync().ConfigureAwait(false))
{
    servers.Add(server);
}

Check(servers.Count == 2 && servers[1].Name == "web-2", "Servers.ListAsync read both items");

// The ingest publishers' wire forms.
var pushed = await client.Ingest.Metrics.PushAsync([new MetricPoint { Metric = "smoke.count", MetricType = MetricType.Count, Value = 1 }]).ConfigureAwait(false);
Check(pushed.Accepted && pushed.Count == 1, "Ingest.Metrics.PushAsync");
var shipped = await client.Ingest.Logs.PushAsync([new LogLine { Message = "smoke line" }]).ConfigureAwait(false);
Check(shipped.Accepted && shipped.Count == 1, "Ingest.Logs.PushAsync");

// The aggregator and the logger provider on the same client, flushed by hand.
await using (var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions
{
    AllowList = new Dictionary<string, MetricType> { ["smoke.count"] = MetricType.Count },
    ManualFlush = true,
}))
{
    aggregator.Increment("smoke.count");
    var report = await aggregator.FlushAsync(final: true).ConfigureAwait(false);
    Check(report.Points == 1 && report.Errors.Count == 0, "the aggregator's final flush: " + report.Status);
}

await using (var provider = new WatchTower15LoggerProvider(client, new WatchTower15LoggerOptions { ManualFlush = true, IncludeScopes = true }))
{
    var logger = provider.CreateLogger("Smoke");
    using (logger.BeginScope(new Dictionary<string, object?> { ["order"] = 42 }))
    {
        SmokeLog.Shipped(logger, 3, DateTimeOffset.UnixEpoch);
    }

    var report = await provider.FlushAsync().ConfigureAwait(false);
    Check(report.LinesSent == 1 && report.NotSent.Count == 0, "the logger provider's flush");
}

// The model factory and a value read back through the JSON context.
var view = WatchTower15ModelFactory.MeViewUser(name: "Factory");
Check(view.Name == "Factory", "WatchTower15ModelFactory");

// Hosting: options bound by the configuration binding generator, the provider registered, the host started and stopped with no ingest credential.
var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["WatchTower15:ApiKey"] = Keys.ApiKey('d'),
    ["WatchTower15:ApiUrl"] = "https://rest.smoke.test/v1",
    ["WatchTower15:Metrics:AllowList:orders.shipped"] = "count",
    ["WatchTower15:Logs:Stream"] = "smoke",
});
builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"));
builder.Logging.AddWatchTower15();
using (var host = builder.Build())
{
    await host.StartAsync().ConfigureAwait(false);
    var hosted = host.Services.GetRequiredService<WatchTower15Client>();
    Check(hosted.ToString().Contains("rest.smoke.test", StringComparison.Ordinal), "AddWatchTower15 bound the section: " + hosted);
    Check(!host.Services.GetRequiredService<WatchTower15Aggregator>().IsEnabled, "the hosted aggregator is disabled with no metric token");
    SmokeLog.NoToken(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Smoke.Host"));
    await host.StopAsync().ConfigureAwait(false);
}

Check(handler.Sent == 7, "the requests sent: " + handler.Sent);
foreach (var failure in failures)
{
    Console.Error.WriteLine("trim smoke: FAILED " + failure);
}

Console.WriteLine(failures.Count == 0 ? "trim smoke: ok (" + SdkInfo.Version + ")" : "trim smoke: " + failures.Count + " failed");
return failures.Count == 0 ? 0 : 1;

/// <summary>The smoke's log lines, through the logging source generator.</summary>
internal static partial class SmokeLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Shipped {Count} orders at {When}")]
    internal static partial void Shipped(ILogger logger, int count, DateTimeOffset when);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "A line with no logs token")]
    internal static partial void NoToken(ILogger logger);
}

/// <summary>Answers the smoke's seven requests from memory: /v1/me, two pages of /v1/servers, and each ingest push with its count.</summary>
internal sealed class SmokeHandler : HttpMessageHandler
{
    private int _sent;

    internal int Sent => _sent;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sent);
        var path = request.RequestUri!.AbsolutePath;
        var query = request.RequestUri.Query;
        string body;
        if (path == "/v1/me")
        {
            body = """{"data":{"key":{"created_at":1795161600000,"expires_at":1795161600000,"last_four":"abcd","name":"k","scopes":["servers.view"],"uuid":"k-1"},"organisation":{"name":"Smoke Org","uuid":"o-1"},"user":{"account_type":"person","email":"s@example.test","name":"Smoke","uuid":"u-1"}}}""";
        }
        else if (path == "/v1/servers")
        {
            var second = query.Contains("cursor=c2", StringComparison.Ordinal);
            body = second
                ? """{"data":[{"uuid":"s-2","name":"web-2","active":true,"tags":[]}],"next_cursor":null}"""
                : """{"data":[{"uuid":"s-1","name":"web-1","active":true,"tags":[{"name":"prod","uuid":"t-1"}]}],"next_cursor":"c2"}""";
        }
        else if (path.EndsWith("/ingest", StringComparison.Ordinal))
        {
            var gzipped = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var input = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress);
            using var document = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken).ConfigureAwait(false);
            body = document.RootElement.TryGetProperty("points", out var points)
                ? "{\"status\":\"success\",\"data\":{\"accepted\":true,\"points\":" + points.GetArrayLength() + ",\"batch_id\":\"b-1\",\"rejected\":{}}}"
                : "{\"status\":\"success\",\"data\":{\"accepted\":true,\"lines\":" + document.RootElement.GetProperty("lines").GetArrayLength() + ",\"batch_id\":\"b-2\"}}";
            return Answer(HttpStatusCode.Accepted, body);
        }
        else
        {
            return Answer(HttpStatusCode.NotFound, """{"message":"not in the smoke","error_code":"not_found"}""");
        }

        return Answer(HttpStatusCode.OK, body);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
