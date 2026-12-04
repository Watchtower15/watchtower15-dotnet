using WatchTower15.Ingest;
using WatchTower15.Metrics;
using WatchTower15.Models;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>
/// §3.6 V8, V11: metric ingest against the backend as shipped (the owner's answer of 2026-11-02): a new key is created awaiting approval and stores
/// nothing, so a push of it is refused <c>metric_awaiting_approval</c>. Every first push of a key goes through the busy helper.
/// </summary>
public class LiveMetricsTests
{
    [Fact]
    public async Task V8MetricsArePushedTwiceUnderOneKeyAndListed()
    {
        var client = Client();
        var points = new[]
        {
            new MetricPoint { Metric = "sdk.it.dotnet.push", MetricType = MetricType.Count, Value = 3 },
            new MetricPoint { Metric = "sdk.it.dotnet.level", MetricType = MetricType.Level, Value = 812 },
        };
        var key = new RequestOptions { IdempotencyKey = "sdk-it-dotnet-metrics-" + Run };
        Task<IngestResult> Push() => client.Ingest.Metrics.PushAsync(points, key, Ct);

        var first = await BusyAsync("V8", Push);
        var second = await Push();

        Skipped(first, 2, withBatch: true);
        Skipped(second, 2, withBatch: false);
        var listed = await ListedAsync(client);
        foreach (var name in new[] { "sdk.it.dotnet.push", "sdk.it.dotnet.level" })
        {
            Assert.True(listed.TryGetValue(name, out var status) && status.Length > 0, $"the listing does not hold {name} with a status");
        }
    }

    [Fact]
    public async Task V11AnAggregatorOnTheMetricsTokenClosesWithAFinalReportAndItsKeyIsListed()
    {
        var client = Client();
        var registered = await BusyAsync("V11", () => client.Ingest.Metrics.PushAsync(
            new[]
            {
                new MetricPoint { Metric = "sdk.it.dotnet.agg", MetricType = MetricType.Count, Value = 1 },
                new MetricPoint { Metric = "sdk.it.dotnet.heartbeat", MetricType = MetricType.Count, Value = 1 },
            },
            new RequestOptions { IdempotencyKey = "sdk-it-dotnet-register-" + Run },
            Ct));
        StoredOrAwaiting(registered);

        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions { Heartbeat = "sdk.it.dotnet.heartbeat", ManualFlush = true });
        aggregator.Increment("sdk.it.dotnet.agg", 2);
        var report = await aggregator.CloseAsync(Ct);

        Final(report);
        Assert.True((await ListedAsync(client)).ContainsKey("sdk.it.dotnet.agg"), "the listing does not hold sdk.it.dotnet.agg");
    }

    /// <summary>A push the backend kept nothing of: every point refused awaiting approval, no other reason.</summary>
    private static void Skipped(IngestResult result, int sent, bool withBatch)
    {
        Assert.False(result.Accepted);
        Assert.Equal(0, result.Count);
        Assert.Equal(sent, result.Sent);
        Assert.Equal(sent, result.Rejected.TryGetValue(RejectionReason.MetricAwaitingApproval, out var awaiting) ? awaiting : 0);
        Assert.Equal(sent, result.RejectedTotal);
        if (withBatch)
        {
            Assert.NotEmpty(result.BatchIds);
        }
    }

    /// <summary>Each point counted or refused <c>metric_awaiting_approval</c>, no other reason.</summary>
    internal static void StoredOrAwaiting(IngestResult result)
    {
        var other = result.Rejected.Where(p => p.Key != RejectionReason.MetricAwaitingApproval && p.Value > 0).ToList();
        Assert.True(other.Count == 0, "refused for another reason: " + Describe(result.Rejected));
        Assert.Equal(result.Sent, result.Count + result.RejectedTotal);
    }

    /// <summary>SDK 12's V11 reading of a final <see cref="FlushReport"/>: flushed, a bucket sent, no stop, no refusal but awaiting approval.</summary>
    internal static void Final(FlushReport report)
    {
        Assert.Equal("flushed", report.Status);
        Assert.True(report.BucketsSent >= 1, $"buckets sent {report.BucketsSent}");
        Assert.Null(report.StopReason);
        var other = report.Rejected.Where(p => p.Key != "metric_awaiting_approval" && p.Value > 0).ToList();
        Assert.True(other.Count == 0, "rejected for another reason: " + Describe(report.Rejected));
    }

    /// <summary>The source's metric keys and their statuses.</summary>
    internal static async Task<Dictionary<string, string>> ListedAsync(WatchTower15Client client)
        => (await client.Ingest.Metrics.ListAsync(cancellationToken: Ct)).Metrics.ToDictionary(m => m.Key, m => m.Status, StringComparer.Ordinal);
}
