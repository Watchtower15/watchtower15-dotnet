using System.Text.Json.Serialization;

namespace WatchTower15.Ingest;

/// <summary>The organisation's metric allowance, as a metric source's listing gives it.</summary>
public sealed class MetricSourceLimits
{
    /// <summary>An allowance; the SDK reads one from <c>ListAsync</c>'s answer, a test builds one to stand for it.</summary>
    /// <param name="maxMetrics">The most metrics the organisation may have.</param>
    /// <param name="used">How many it has.</param>
    public MetricSourceLimits(long? maxMetrics, long? used)
    {
        MaxMetrics = maxMetrics;
        Used = used;
    }

    /// <summary>The most metrics the organisation may have; null when the answer gave no integer.</summary>
    [JsonPropertyName("max_metrics")]
    public long? MaxMetrics { get; }

    /// <summary>How many metrics it has; null when the answer gave no integer.</summary>
    [JsonPropertyName("used")]
    public long? Used { get; }
}
