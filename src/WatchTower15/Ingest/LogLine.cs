using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WatchTower15.Ingest;

/// <summary>One log line (D16).</summary>
/// <remarks>
/// <see cref="Message"/> must not be blank. A null property is left out of the body: a null <see cref="LoggedAt"/> is stamped by the server, and a
/// time is written in UTC as <c>yyyy-MM-ddTHH:mm:ss.fffZ</c>. The publisher cuts <see cref="Message"/> and <see cref="RawLine"/> at 65,536 UTF-8
/// bytes on a character boundary and replaces a lone surrogate with U+FFFD.
/// </remarks>
public class LogLine
{
    /// <summary>The line's text.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>The line's level.</summary>
    [JsonPropertyName("log_level")]
    public IngestLogLevel? LogLevel { get; set; }

    /// <summary>The stream the line belongs to.</summary>
    [JsonPropertyName("stream_name")]
    public string? StreamName { get; set; }

    /// <summary>The log source by uuid, when the token's source is not the only one (the spec's alias of the stream).</summary>
    [JsonPropertyName("log_source")]
    public string? LogSource { get; set; }

    /// <summary>The unparsed line, when <see cref="Message"/> is a parsed form of it.</summary>
    [JsonPropertyName("raw_line")]
    public string? RawLine { get; set; }

    /// <summary>When the line was logged, written in UTC as <c>yyyy-MM-ddTHH:mm:ss.fffZ</c>; null leaves it to the server.</summary>
    [JsonPropertyName("logged_at")]
    public DateTimeOffset? LoggedAt { get; set; }

    /// <summary>The form a line's time is written in (PHP's <c>Y-m-d\TH:i:s.v\Z</c>).</summary>
    internal static string FormatTime(DateTimeOffset at)
        => at.UtcDateTime.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes the line's wire form with the given texts in place of <see cref="Message"/> and <see cref="RawLine"/> (the publisher's cut forms):
    /// <c>log_level</c>, <c>log_source</c>, <c>logged_at</c>, <c>message</c>, <c>raw_line</c>, <c>stream_name</c>.
    /// </summary>
    internal void WriteTo(Utf8JsonWriter writer, string message, string? rawLine, string? streamName, string? logSource)
    {
        writer.WriteStartObject();
        if (LogLevel is { } level)
        {
            writer.WriteString("log_level", level.ToString());
        }

        if (logSource is not null)
        {
            writer.WriteString("log_source", logSource);
        }

        if (LoggedAt is { } at)
        {
            writer.WriteString("logged_at", FormatTime(at));
        }

        writer.WriteString("message", message);
        if (rawLine is not null)
        {
            writer.WriteString("raw_line", rawLine);
        }

        if (streamName is not null)
        {
            writer.WriteString("stream_name", streamName);
        }

        writer.WriteEndObject();
    }
}
