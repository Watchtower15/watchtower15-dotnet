using System.Text.Json;
using System.Text.Json.Serialization;
using WatchTower15.Models;

namespace WatchTower15.Ingest;

/// <summary>
/// One custom metric point: a metric named by its key (with a <see cref="MetricType"/>, which makes the metric when it is new) or by its uuid, a value
/// and when it was recorded (D16).
/// </summary>
/// <remarks>
/// At least one of <see cref="Metric"/> and <see cref="MetricUuid"/> is required (the spec's <c>required_one_of</c>); the SDK checks only what PHP's
/// publisher checks: a point needs a <see cref="MetricType"/> (<c>count</c> or <c>level</c>) or a non-empty <see cref="MetricUuid"/>, and a finite
/// <see cref="Value"/>. A null property is left out of the body: a null <see cref="RecordedAt"/> is stamped by the server. A point older than 30 days
/// is a backfill, keyed by its content so sending it again is the same request.
/// </remarks>
public class MetricPoint
{
    /// <summary>The metric's key.</summary>
    [JsonPropertyName("metric")]
    public string? Metric { get; set; }

    /// <summary>An existing metric's uuid, in place of its key.</summary>
    [JsonPropertyName("metric_uuid")]
    public string? MetricUuid { get; set; }

    /// <summary>How the point is read: <see cref="MetricType.Count"/> or <see cref="MetricType.Level"/>; needed when the point names the metric by its key.</summary>
    [JsonPropertyName("metric_type")]
    public MetricType? MetricType { get; set; }

    /// <summary>The value; it must be finite.</summary>
    [JsonPropertyName("value")]
    public double Value { get; set; }

    /// <summary>When the value was recorded, written as epoch milliseconds; null leaves it to the server.</summary>
    [JsonPropertyName("recorded_at")]
    public DateTimeOffset? RecordedAt { get; set; }

    /// <summary>Writes the point's wire form: <c>metric</c>, <c>metric_type</c>, <c>metric_uuid</c>, <c>recorded_at</c> in epoch milliseconds and <c>value</c>.</summary>
    internal void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        if (Metric is not null)
        {
            writer.WriteString("metric", Metric);
        }

        if (MetricType is { } type)
        {
            writer.WriteString("metric_type", type.ToString());
        }

        if (MetricUuid is not null)
        {
            writer.WriteString("metric_uuid", MetricUuid);
        }

        if (RecordedAt is { } at)
        {
            writer.WriteNumber("recorded_at", at.ToUnixTimeMilliseconds());
        }

        writer.WriteNumber("value", Value);
        writer.WriteEndObject();
    }
}
