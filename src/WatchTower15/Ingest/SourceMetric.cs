using System.Text.Json.Serialization;

namespace WatchTower15.Ingest;

/// <summary>One metric of the token's source (PHP's <c>SourceMetric</c>): each field as the server wrote it, an unknown status kept as its text.</summary>
public sealed class SourceMetric
{
    /// <summary>A metric; the SDK reads one from <c>ListAsync</c>'s answer, a test builds one to stand for it.</summary>
    /// <param name="uuid">The metric's uuid.</param>
    /// <param name="key">The metric's key.</param>
    /// <param name="type"><c>count</c> or <c>level</c>.</param>
    /// <param name="status">The metric's status.</param>
    public SourceMetric(string uuid, string key, string type, string status)
    {
        Uuid = uuid ?? throw new ArgumentNullException(nameof(uuid));
        Key = key ?? throw new ArgumentNullException(nameof(key));
        Type = type ?? throw new ArgumentNullException(nameof(type));
        Status = status ?? throw new ArgumentNullException(nameof(status));
    }

    /// <summary>The metric's uuid.</summary>
    [JsonPropertyName("uuid")]
    public string Uuid { get; }

    /// <summary>The metric's key.</summary>
    [JsonPropertyName("key")]
    public string Key { get; }

    /// <summary><c>count</c> or <c>level</c>, as the server wrote it.</summary>
    [JsonPropertyName("type")]
    public string Type { get; }

    /// <summary>The metric's status, as the server wrote it.</summary>
    [JsonPropertyName("status")]
    public string Status { get; }
}
