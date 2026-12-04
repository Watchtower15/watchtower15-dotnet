using System.Globalization;
using System.Text;
using System.Text.Json;
using Serilog.Core;
using Serilog.Events;
using WatchTower15.Ingest;
using WatchTower15.Logging;

namespace WatchTower15.Serilog;

/// <summary>
/// A Serilog 4 batched sink for WatchTower15 log ingest (D21): Serilog's own batching queues the events, and each batch is mapped to lines and handed
/// to the shared <see cref="LogShipper"/>, which bounds the push, keeps the process-wide breaker and reports what it could not send. It never throws,
/// so Serilog's own retry never runs beside the shipper's one retry and breaker. Add it with <c>WriteTo.WatchTower15(…)</c>.
/// </summary>
/// <remarks>
/// A line's <c>message</c> is the rendered message, then, after a space, the event's properties as one JSON object (a scalar by its value, a sequence
/// as an array, a structure and a dictionary as an object), then the exception on a new line; <c>logged_at</c> is the event's timestamp;
/// <c>log_level</c> maps <c>Verbose</c> and <c>Debug</c> to <c>debug</c>, <c>Information</c> to <c>info</c>, <c>Fatal</c> to <c>critical</c> and the
/// others to their namesakes; <c>stream_name</c> is the sink's stream, else the event's <c>SourceContext</c>. Events whose <c>SourceContext</c> is
/// <c>WatchTower15</c> or under it, where the SDK logs, are dropped.
/// </remarks>
public sealed class WatchTower15Sink : IBatchedLogEventSink
{
    private const string SourceContext = "SourceContext";

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly LogShipper _shipper;
    private readonly string? _stream;

    /// <summary>A sink on a client: its log source token, its ingest URL, its clock and its logger factory.</summary>
    /// <param name="client">The client.</param>
    /// <param name="stream">The stream every line belongs to; null for each event's <c>SourceContext</c>.</param>
    public WatchTower15Sink(WatchTower15Client client, string? stream = null)
        : this(new LogShipper(client), stream)
    {
    }

    internal WatchTower15Sink(LogShipper shipper, string? stream)
    {
        _shipper = shipper;
        _stream = stream;
    }

    /// <summary>The last batch's report, for tests and diagnostics.</summary>
    internal LogFlushReport? LastReport { get; private set; }

    /// <summary>Maps the batch to lines and ships them in one push cut into chunks. Never throws.</summary>
    /// <param name="batch">The events, in order.</param>
    /// <returns>A task that completes when the push has ended.</returns>
    public async Task EmitBatchAsync(IReadOnlyCollection<LogEvent> batch)
    {
        try
        {
            var lines = new List<LogLine>(batch?.Count ?? 0);
            foreach (var logEvent in batch ?? Array.Empty<LogEvent>())
            {
                if (Map(logEvent) is { } line)
                {
                    lines.Add(line);
                }
            }

            LastReport = await _shipper.ShipAsync(lines).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nothing reaches Serilog, so it never retries a batch the shipper already counted.
        }
    }

    /// <summary>Nothing to do between batches.</summary>
    /// <returns>A completed task.</returns>
    public Task OnEmptyBatchAsync() => Task.CompletedTask;

    /// <summary>§3.1's map for Serilog.</summary>
    internal static IngestLogLevel Level(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose or LogEventLevel.Debug => IngestLogLevel.Debug,
        LogEventLevel.Information => IngestLogLevel.Info,
        LogEventLevel.Warning => IngestLogLevel.Warning,
        LogEventLevel.Error => IngestLogLevel.Error,
        _ => IngestLogLevel.Critical,
    };

    /// <summary>An event as a line; null for one of the SDK's own categories.</summary>
    internal LogLine? Map(LogEvent? logEvent)
    {
        if (logEvent is null)
        {
            return null;
        }

        string? source = null;
        if (logEvent.Properties.TryGetValue(SourceContext, out var context) && context is ScalarValue { Value: string text })
        {
            source = text;
            if (source == "WatchTower15" || source.StartsWith("WatchTower15.", StringComparison.Ordinal))
            {
                return null;
            }
        }

        var message = new StringBuilder(logEvent.RenderMessage(CultureInfo.InvariantCulture));
        if (logEvent.Properties.Count > 0)
        {
            message.Append(' ').Append(Json(writer =>
            {
                writer.WriteStartObject();
                foreach (var property in logEvent.Properties)
                {
                    writer.WritePropertyName(property.Key);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
            }));
        }

        if (logEvent.Exception is not null)
        {
            message.Append('\n').Append(logEvent.Exception);
        }

        return new LogLine
        {
            Message = message.ToString(),
            LogLevel = Level(logEvent.Level),
            StreamName = _stream ?? source,
            LoggedAt = logEvent.Timestamp,
        };
    }

    /// <summary>A property's value by D19's rule: a scalar by its value, a sequence as an array, a structure and a dictionary as an object.</summary>
    private static void Write(Utf8JsonWriter writer, LogEventPropertyValue? value)
    {
        switch (value)
        {
            case ScalarValue scalar:
                LogShipper.WriteJsonValue(writer, scalar.Value);
                break;
            case SequenceValue sequence:
                writer.WriteStartArray();
                foreach (var element in sequence.Elements)
                {
                    Write(writer, element);
                }

                writer.WriteEndArray();
                break;
            case StructureValue structure:
                writer.WriteStartObject();
                foreach (var property in structure.Properties)
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case DictionaryValue dictionary:
                writer.WriteStartObject();
                foreach (var entry in dictionary.Elements)
                {
                    writer.WritePropertyName(entry.Key.Value is IFormattable formattable
                        ? formattable.ToString(null, CultureInfo.InvariantCulture)
                        : entry.Key.Value?.ToString() ?? "null");
                    Write(writer, entry.Value);
                }

                writer.WriteEndObject();
                break;
            default:
                LogShipper.WriteJsonValue(writer, value?.ToString());
                break;
        }
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
