using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using WatchTower15.Ingest;

namespace WatchTower15.Logging;

/// <summary>
/// D19's value rule, with <see cref="Utf8JsonWriter"/> and no reflection (Review 1, I12), shared by the provider and the Serilog sink: a log record's
/// values as JSON, and the level map of §3.1.
/// </summary>
internal static class LogValues
{
    /// <summary>The pair a log state carries its message template under, never written.</summary>
    internal const string OriginalFormat = "{OriginalFormat}";

    /// <summary>Non-ASCII left as it is, as the line is sent.</summary>
    internal static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Writes one value: a <see cref="string"/> as a string; the integral and floating-point types and <see cref="decimal"/> as numbers, a non-finite
    /// <see cref="double"/> or <see cref="float"/> as its string; a <see cref="bool"/> as a boolean; null as null; <see cref="DateTimeOffset"/> and
    /// <see cref="DateTime"/> as ISO 8601 (<c>O</c>); a <see cref="byte"/> array as base64; a <see cref="JsonElement"/> as itself; anything else as its
    /// <c>ToString()</c>, invariant when it is <see cref="IFormattable"/>.
    /// </summary>
    internal static void Write(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case int n:
                writer.WriteNumberValue(n);
                break;
            case long n:
                writer.WriteNumberValue(n);
                break;
            case short n:
                writer.WriteNumberValue(n);
                break;
            case sbyte n:
                writer.WriteNumberValue(n);
                break;
            case byte n:
                writer.WriteNumberValue(n);
                break;
            case uint n:
                writer.WriteNumberValue(n);
                break;
            case ulong n:
                writer.WriteNumberValue(n);
                break;
            case ushort n:
                writer.WriteNumberValue(n);
                break;
            case double n:
                if (double.IsNaN(n) || double.IsInfinity(n))
                {
                    writer.WriteStringValue(n.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    writer.WriteNumberValue(n);
                }

                break;
            case float n:
                if (float.IsNaN(n) || float.IsInfinity(n))
                {
                    writer.WriteStringValue(n.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    writer.WriteNumberValue(n);
                }

                break;
            case decimal n:
                writer.WriteNumberValue(n);
                break;
            case DateTimeOffset at:
                writer.WriteStringValue(at.ToString("O", CultureInfo.InvariantCulture));
                break;
            case DateTime at:
                writer.WriteStringValue(at.ToString("O", CultureInfo.InvariantCulture));
                break;
            case byte[] bytes:
                writer.WriteBase64StringValue(bytes);
                break;
            case JsonElement element:
                if (element.ValueKind == JsonValueKind.Undefined)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    element.WriteTo(writer);
                }

                break;
            case IFormattable formattable:
                writer.WriteStringValue(formattable.ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    /// <summary>Writes the pairs as one object, <c>{OriginalFormat}</c> left out; answers false, writing nothing, when none is left.</summary>
    internal static bool WritePairs(Utf8JsonWriter writer, IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        var started = false;
        foreach (var pair in pairs)
        {
            if (pair.Key == OriginalFormat)
            {
                continue;
            }

            if (!started)
            {
                writer.WriteStartObject();
                started = true;
            }

            writer.WritePropertyName(pair.Key ?? string.Empty);
            Write(writer, pair.Value);
        }

        if (started)
        {
            writer.WriteEndObject();
        }

        return started;
    }

    /// <summary>§3.1's map: <c>Trace</c> and <c>Debug</c> to <c>debug</c>, <c>Information</c> to <c>info</c>, then the namesakes.</summary>
    internal static IngestLogLevel Level(Microsoft.Extensions.Logging.LogLevel level) => level switch
    {
        Microsoft.Extensions.Logging.LogLevel.Trace or Microsoft.Extensions.Logging.LogLevel.Debug => IngestLogLevel.Debug,
        Microsoft.Extensions.Logging.LogLevel.Information => IngestLogLevel.Info,
        Microsoft.Extensions.Logging.LogLevel.Warning => IngestLogLevel.Warning,
        Microsoft.Extensions.Logging.LogLevel.Error => IngestLogLevel.Error,
        _ => IngestLogLevel.Critical,
    };

    /// <summary>Whether a category is the SDK's own (<c>WatchTower15</c> or under it), whose records are never sent (D19).</summary>
    internal static bool IsOwn(string? category)
        => category is not null && (category == "WatchTower15" || category.StartsWith("WatchTower15.", StringComparison.Ordinal));
}
