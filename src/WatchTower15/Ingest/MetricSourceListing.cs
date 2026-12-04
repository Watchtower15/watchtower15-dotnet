using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WatchTower15.Ingest;

/// <summary>The metric token's source: its metrics, their status and the organisation's metric allowance (D16, PHP's <c>MetricSourceListing</c>).</summary>
public sealed class MetricSourceListing
{
    /// <summary>A listing; the SDK reads one from <c>ListAsync</c>'s answer, a test builds one to stand for it.</summary>
    /// <param name="metrics">The source's metrics.</param>
    /// <param name="limits">The allowance, when the answer gave it.</param>
    public MetricSourceListing(IReadOnlyList<SourceMetric> metrics, MetricSourceLimits? limits)
    {
        Metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        Limits = limits;
    }

    /// <summary>The source's metrics.</summary>
    [JsonPropertyName("metrics")]
    public IReadOnlyList<SourceMetric> Metrics { get; }

    /// <summary>The organisation's metric allowance; null when the answer gave none.</summary>
    [JsonPropertyName("limits")]
    public MetricSourceLimits? Limits { get; }

    /// <summary>The answer's <c>data</c>, as received; null for a listing built by hand.</summary>
    public JsonElement? RawJson { get; private set; }

    /// <summary>The answer the listing was read from (its <c>Date</c> gives <c>CheckAsync</c> the clock's skew); null for one a test built.</summary>
    internal ResponseInfo? Info { get; set; }

    /// <summary>The listing in an answer's <c>data</c> (PHP's <c>fromData</c>): an item that is not an object skipped, a text field read as its text.</summary>
    internal static MetricSourceListing Read(JsonElement data)
    {
        var metrics = new List<SourceMetric>();
        if (data.TryGetProperty("metrics", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    metrics.Add(new SourceMetric(Text(item, "uuid"), Text(item, "key"), Text(item, "type"), Text(item, "status")));
                }
            }
        }

        MetricSourceLimits? limits = null;
        if (data.TryGetProperty("limits", out var given) && given.ValueKind == JsonValueKind.Object)
        {
            limits = new MetricSourceLimits(Integer(given, "max_metrics"), Integer(given, "used"));
        }

        return new MetricSourceListing(metrics, limits) { RawJson = data.Clone() };
    }

    private static string Text(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            return string.Empty;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty,
        };
    }

    private static long? Integer(JsonElement item, string name)
        => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n : null;

    /// <inheritdoc/>
    public override string ToString()
        => string.Format(CultureInfo.InvariantCulture, "MetricSourceListing {{ Metrics = {0}, MaxMetrics = {1}, Used = {2} }}", Metrics.Count,
            Limits?.MaxMetrics?.ToString(CultureInfo.InvariantCulture) ?? "null", Limits?.Used?.ToString(CultureInfo.InvariantCulture) ?? "null");
}
