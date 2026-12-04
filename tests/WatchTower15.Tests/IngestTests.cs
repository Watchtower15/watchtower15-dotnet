using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WatchTower15.Ingest;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.4 I1-I6: the metric publisher's chunks, gzip, keys, the caller key's rule, refusals, <c>IngestResult</c>, <c>PartialResult</c> and the listing (D16).</summary>
public class IngestTests
{
    private static readonly Regex OwnKey = new("^wt15dotnet-[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static (WatchTower15Client Client, RecordingHandler Handler, RecordingClock Clock) Client(Func<RecordedRequest, int, HttpResponseMessage>? answer = null)
    {
        var handler = new RecordingHandler(answer ?? ((request, _) => Accepted(request)));
        var clock = new RecordingClock();
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            MetricsToken = Keys.Metrics(),
            LogsToken = Keys.Logs(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = clock,
        });
        return (client, handler, clock);
    }

    /// <summary>Ingest's success: the count of what the chunk held, a batch id and (for metrics) the reasons.</summary>
    internal static HttpResponseMessage Accepted(RecordedRequest request, string? rejected = null)
    {
        using var body = JsonDocument.Parse(Gunzip(request.Body));
        var (field, count) = body.RootElement.TryGetProperty("points", out var points)
            ? ("points", points.GetArrayLength())
            : ("lines", body.RootElement.GetProperty("lines").GetArrayLength());
        var reasons = field == "points" ? $",\"rejected\":{rejected ?? "{\"too_old\":0}"}" : string.Empty;
        return RecordingHandler.Json(202, $"{{\"status\":\"success\",\"data\":{{\"accepted\":true,\"{field}\":{count},\"batch_id\":\"b-{count}\"{reasons}}}}}");
    }

    /// <summary>Ingest's house envelope of a failure (PHP's <c>MockTransport::envelope</c>).</summary>
    internal static HttpResponseMessage Failure(int status, string data, string errors = "")
        => RecordingHandler.Json(status, $"{{\"status\":\"failure\",\"status_code\":{status},\"data\":{data},\"request_id\":\"req-1\",\"message\":\"No.\"{errors}}}");

    internal static byte[] Gunzip(byte[] body)
    {
        using var input = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static MetricPoint Point(int i, DateTimeOffset? at = null)
        => new() { Metric = "load.test", MetricType = MetricType.Level, Value = i, RecordedAt = at };

    private static MetricPoint[] Points(int count, DateTimeOffset? at = null) => Enumerable.Range(0, count).Select(i => Point(i, at)).ToArray();

    [Fact]
    public async Task I1ThreeChunksOfAtMostAThousandAndTheRefusalsBeforeAnythingIsSent()
    {
        var (client, handler, _) = Client();
        var result = await client.Ingest.Metrics.PushAsync(Points(2500), cancellationToken: Ct);
        Assert.Equal(3, result.Chunks);
        Assert.Equal(2500, result.Sent);
        Assert.Equal(2500, result.Count);
        Assert.True(result.Accepted);
        Assert.Equal("b-1000,b-1000,b-500", string.Join(",", result.BatchIds));
        Assert.Equal("1000,1000,500", string.Join(",", handler.Requests.Select(r => JsonDocument.Parse(Gunzip(r.Body)).RootElement.GetProperty("points").GetArrayLength())));
        Assert.Equal("0,1000,2000", string.Join(",", handler.Requests.Select(r => JsonDocument.Parse(Gunzip(r.Body)).RootElement.GetProperty("points")[0].GetProperty("value").GetDouble())));

        var sent = handler.Requests.Count;
        var big = Points(3);
        big[1].Metric = new string('k', 1_000_000);
        var tooBig = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Metrics.PushAsync(big, cancellationToken: Ct));
        Assert.Equal(1, tooBig.Index);
        Assert.Contains("Item 1", tooBig.Message, StringComparison.Ordinal);

        var untyped = Points(3);
        untyped[2].MetricType = null;
        var noType = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Metrics.PushAsync(untyped, cancellationToken: Ct));
        Assert.Equal(2, noType.Index);
        Assert.Contains("Point 2", noType.Message, StringComparison.Ordinal);

        var nan = Points(2);
        nan[0].Value = double.NaN;
        var notFinite = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Metrics.PushAsync(nan, cancellationToken: Ct));
        Assert.Equal(0, notFinite.Index);

        var other = Points(1);
        other[0].MetricType = new MetricType("gauge");
        Assert.Equal(0, (await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Metrics.PushAsync(other, cancellationToken: Ct))).Index);
        Assert.Equal(sent, handler.Requests.Count);

        // A point named by its uuid needs no type.
        await client.Ingest.Metrics.PushAsync(new[] { new MetricPoint { MetricUuid = "m-1", Value = 1 } }, cancellationToken: Ct);
        Assert.Equal(sent + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task I2KeysByNonceByContentAndTheCallersKeyWithItsRule()
    {
        var (client, handler, clock) = Client();
        var recent = Points(3, clock.GetUtcNow().AddMinutes(-1));
        var first = await client.Ingest.Metrics.PushAsync(recent, cancellationToken: Ct);
        var second = await client.Ingest.Metrics.PushAsync(recent, cancellationToken: Ct);
        Assert.NotEqual(first.IdempotencyKeys[0], second.IdempotencyKeys[0]);

        var old = Points(3, clock.GetUtcNow().AddDays(-40));
        var backfill1 = await client.Ingest.Metrics.PushAsync(old, cancellationToken: Ct);
        var backfill2 = await client.Ingest.Metrics.PushAsync(old, cancellationToken: Ct);
        Assert.Equal(backfill1.IdempotencyKeys[0], backfill2.IdempotencyKeys[0]);
        Assert.All(new[] { first, second, backfill1, backfill2 }.SelectMany(r => r.IdempotencyKeys), key => Assert.Matches(OwnKey, key));
        Assert.All(handler.Requests, sent => Assert.Matches(OwnKey, sent.Header("Idempotency-Key")!));

        var one = await client.Ingest.Metrics.PushAsync(Points(10), new RequestOptions { IdempotencyKey = "import/one" }, Ct);
        Assert.Equal("import/one", Assert.Single(one.IdempotencyKeys));
        Assert.Equal("import/one", handler.Requests[^1].Header("Idempotency-Key"));
        var many = await client.Ingest.Metrics.PushAsync(Points(2500), new RequestOptions { IdempotencyKey = "import/many" }, Ct);
        Assert.Equal("import/many/0,import/many/1,import/many/2", string.Join(",", many.IdempotencyKeys));
        Assert.Equal("import/many/0,import/many/1,import/many/2", string.Join(",", handler.Requests.Skip(handler.Requests.Count - 3).Select(r => r.Header("Idempotency-Key"))));

        var sent = handler.Requests.Count;
        foreach (var bad in new[] { new string('k', 101), "has space", string.Empty })
        {
            var e = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Metrics.PushAsync(Points(1), new RequestOptions { IdempotencyKey = bad }, Ct));
            Assert.Equal(-1, e.Index);
            Assert.Contains("idempotency key", e.Message, StringComparison.Ordinal);
        }

        // 100 characters is the most the rule takes, and 255 would be D12's: the ingest rule is the narrower one.
        await client.Ingest.Metrics.PushAsync(Points(1), new RequestOptions { IdempotencyKey = new string('k', 100) }, Ct);
        Assert.Equal(sent + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task I3AChunkIsGzippedWithNoContentEncodingInInputOrderAndNonAsciiUnescaped()
    {
        var (client, handler, _) = Client();
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_540_123);
        await client.Ingest.Metrics.PushAsync(
            new[]
            {
                new MetricPoint { Metric = "zeta.é", MetricType = MetricType.Count, Value = 2, RecordedAt = at },
                new MetricPoint { Metric = "alpha.日本", MetricType = MetricType.Level, Value = 2.5 },
                new MetricPoint { MetricUuid = "m-1", Value = -1 },
            },
            cancellationToken: Ct);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://ingest.example.test/api/metric-sources/ingest", sent.Url.ToString());
        Assert.Equal(0x1f, sent.Body[0]);
        Assert.Equal(0x8b, sent.Body[1]);
        Assert.Null(sent.Header("Content-Encoding"));
        Assert.Equal("application/json", sent.Header("Content-Type"));
        Assert.Equal("Bearer " + Keys.Metrics(), sent.Header("Authorization"));
        var json = Encoding.UTF8.GetString(Gunzip(sent.Body));
        Assert.Equal(
            "{\"points\":[{\"metric\":\"zeta.é\",\"metric_type\":\"count\",\"recorded_at\":1798761540123,\"value\":2},"
            + "{\"metric\":\"alpha.日本\",\"metric_type\":\"level\",\"value\":2.5},{\"metric_uuid\":\"m-1\",\"value\":-1}]}",
            json);
    }

    [Fact]
    public async Task I4AFailingSecondChunkThrowsWithThePartialResultAndTheThirdIsNeverSent()
    {
        var (client, handler, _) = Client((request, n) => n == 1
            ? Failure(422, "{\"code\":\"validation_failed\"}", ",\"errors\":{\"points\":[\"bad\"]}")
            : Accepted(request));
        var e = await Assert.ThrowsAsync<InvalidRequestException>(() => client.Ingest.Metrics.PushAsync(Points(2500), cancellationToken: Ct));
        Assert.Equal(422, e.Status);
        Assert.Equal("ingest.metrics.push", e.Operation);
        var partial = Assert.IsType<IngestResult>(e.PartialResult);
        Assert.Equal(1, partial.Chunks);
        Assert.Equal(1000, partial.Sent);
        Assert.Equal(1000, partial.Count);
        Assert.Single(partial.IdempotencyKeys);
        Assert.Equal(2, handler.Requests.Count);

        // A first chunk that fails carries no partial result: nothing was sent before it.
        var (first, _, _) = Client((_, _) => Failure(422, "{}"));
        var none = await Assert.ThrowsAsync<InvalidRequestException>(() => first.Ingest.Metrics.PushAsync(Points(2), cancellationToken: Ct));
        Assert.Null(none.PartialResult);
    }

    [Fact]
    public async Task I5AnEmptyMetricPushSendsNothingAndAnswersEveryReasonAtZero()
    {
        var (client, handler, _) = Client();
        var result = await client.Ingest.Metrics.PushAsync(Array.Empty<MetricPoint>(), cancellationToken: Ct);
        Assert.Equal("metrics", result.Kind);
        Assert.False(result.Accepted);
        Assert.Equal(0, result.Count);
        Assert.Equal(0, result.Chunks);
        Assert.Empty(result.IdempotencyKeys);
        Assert.Equal(15, result.Rejected.Count);
        Assert.All(result.Rejected.Values, n => Assert.Equal(0, n));
        Assert.Equal(0, result.Rejected[RejectionReason.TooOld]);
        Assert.Equal(0, result.RejectedTotal);
        Assert.Empty(handler.Requests);

        // An empty push needs no token either.
        var bare = new WatchTower15Client(new WatchTower15ClientOptions { Transport = handler });
        Assert.Equal(0, (await bare.Ingest.Metrics.PushAsync(new List<MetricPoint>(), cancellationToken: Ct)).Chunks);
    }

    [Fact]
    public async Task I5TheReasonsAreSummedOverTheChunksAnUnknownOneKept()
    {
        var (client, _, _) = Client((request, n) => Accepted(request, n == 0 ? "{\"ambiguous_identifier\":1,\"brand_new_reason\":2}" : "{\"ambiguous_identifier\":1}"));
        var result = await client.Ingest.Metrics.PushAsync(Points(2500), cancellationToken: Ct);
        Assert.Equal(3, result.Rejected[RejectionReason.AmbiguousIdentifier]);
        Assert.Equal(2, result.Rejected["brand_new_reason"]);
        Assert.Equal(0, result.Rejected[RejectionReason.OverMetricCap]);
        Assert.Equal(16, result.Rejected.Count);
        Assert.Equal(5, result.RejectedTotal);
        Assert.Equal(3, result.Raw.Count);
        Assert.Equal(1000, result.Raw[0].GetProperty("points").GetInt32());
    }

    [Fact]
    public async Task I5TheResultCarriesTheLastChunksAnswerAndAPartialOneTheLastAnswered()
    {
        // Conformance META-01 (row 10.2): api.last_response after a push reads the push's own answer, not the call before it.
        HttpResponseMessage Answer(int n, int status) => RecordingHandler.Json(status,
            $"{{\"status\":\"success\",\"data\":{{\"accepted\":true,\"points\":1000,\"batch_id\":\"b-{n}\",\"rejected\":{{}}}},\"request_id\":\"req-{n}\"}}",
            ("X-RateLimit-Limit", "60"), ("X-RateLimit-Remaining", (59 - n).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var (client, _, _) = Client((_, n) => Answer(n, n == 2 ? 200 : 202));
        var result = await client.Ingest.Metrics.PushAsync(Points(2500), cancellationToken: Ct);
        Assert.NotNull(result.Info);
        Assert.Equal(200, result.Info.Status);
        Assert.Equal("req-2", result.Info.RequestId);
        Assert.Equal("ingest.metrics.push", result.Info.Operation);
        Assert.Equal(57, result.Info.RateLimit?.Remaining);

        var (failing, _, _) = Client((_, n) => n == 0 ? Answer(n, 202) : Failure(422, "{}"));
        var e = await Assert.ThrowsAsync<InvalidRequestException>(() => failing.Ingest.Metrics.PushAsync(Points(2500), cancellationToken: Ct));
        Assert.Equal("req-0", Assert.IsType<IngestResult>(e.PartialResult).Info?.RequestId);

        // An empty push sends nothing, so it has no answer; a result a test builds has none either.
        Assert.Null((await client.Ingest.Logs.PushAsync(Array.Empty<LogLine>(), cancellationToken: Ct)).Info);
        Assert.Null(new IngestResult("logs", true, 1, 1, new Dictionary<RejectionReason, long>(), ["b"], ["k"], 1, []).Info);
    }

    [Fact]
    public async Task I6ListAnswersTheMetricsAndTheLimits()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200,
            "{\"status\":\"success\",\"data\":{\"metrics\":[{\"uuid\":\"m-1\",\"key\":\"orders.count\",\"type\":\"count\",\"status\":\"quarantined\"},7],"
            + "\"limits\":{\"max_metrics\":50,\"used\":3}}}"));
        var listing = await client.Ingest.Metrics.ListAsync(cancellationToken: Ct);
        var metric = Assert.Single(listing.Metrics);
        Assert.Equal("m-1", metric.Uuid);
        Assert.Equal("orders.count", metric.Key);
        Assert.Equal("count", metric.Type);
        Assert.Equal("quarantined", metric.Status);
        Assert.Equal(50, listing.Limits!.MaxMetrics);
        Assert.Equal(3, listing.Limits.Used);
        Assert.Equal(7, listing.RawJson!.Value.GetProperty("metrics")[1].GetInt32());
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("https://ingest.example.test/api/metric-sources/ingest", sent.Url.ToString());
        Assert.Equal("Bearer " + Keys.Metrics(), sent.Header("Authorization"));

        // A read takes no key; an answer with no data object is not a listing.
        await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Ingest.Metrics.ListAsync(new RequestOptions { IdempotencyKey = "k" }, Ct));
        var (odd, _, _) = Client((_, _) => RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":[]}"));
        var e = await Assert.ThrowsAsync<UnexpectedResponseException>(() => odd.Ingest.Metrics.ListAsync(cancellationToken: Ct));
        Assert.Equal("ingest.metrics.list", e.Operation);
    }
}
