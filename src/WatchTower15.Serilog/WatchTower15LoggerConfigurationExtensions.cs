using Serilog.Configuration;
using Serilog.Events;
using WatchTower15;
using WatchTower15.Logging;
using WatchTower15.Serilog;

namespace Serilog;

/// <summary><c>WriteTo.WatchTower15(…)</c>: WatchTower15 log ingest as a Serilog sink, with Serilog 4's own batching (D21).</summary>
public static class WatchTower15LoggerConfigurationExtensions
{
    /// <summary>The events in one batch, at most.</summary>
    internal const int DefaultBatchSizeLimit = 1000;

    /// <summary>The events waiting, at most; more are dropped by Serilog.</summary>
    internal const int DefaultQueueLimit = 10_000;

    /// <summary>How long an event waits for its batch, at most.</summary>
    internal static readonly TimeSpan DefaultBufferingTimeLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Sends events to WatchTower15 log ingest on a client's log source token, in batches of up to 1,000 events every 5 seconds with up to 10,000
    /// waiting by default. <c>Log.CloseAndFlush()</c> sends what is waiting.
    /// </summary>
    /// <param name="sinkConfiguration">Serilog's <c>WriteTo</c>.</param>
    /// <param name="client">The client: its log source token, its ingest URL, its clock and its logger factory.</param>
    /// <param name="stream">The stream every line belongs to; null for each event's <c>SourceContext</c>.</param>
    /// <param name="restrictedToMinimumLevel">The least level sent.</param>
    /// <param name="batching">Serilog's batching; null for 1,000 events, 5 seconds and a queue of 10,000.</param>
    /// <returns>The logger configuration, to go on with.</returns>
    public static LoggerConfiguration WatchTower15(
        this LoggerSinkConfiguration sinkConfiguration,
        WatchTower15Client client,
        string? stream = null,
        LogEventLevel restrictedToMinimumLevel = LogEventLevel.Verbose,
        BatchingOptions? batching = null)
    {
        if (sinkConfiguration is null)
        {
            throw new ArgumentNullException(nameof(sinkConfiguration));
        }

        if (client is null)
        {
            throw new ArgumentNullException(nameof(client));
        }

        return sinkConfiguration.Sink(new WatchTower15Sink(client, stream), batching ?? DefaultBatching(), restrictedToMinimumLevel);
    }

    /// <summary>
    /// Sends events to WatchTower15 log ingest on a log source token alone, for <c>Serilog.Settings.Configuration</c>
    /// (<c>"Name": "WatchTower15", "Args": { "logsToken": "…" }</c>). The client is built at the first batch, so a malformed token never stops the
    /// application: its lines are counted <c>config</c>.
    /// </summary>
    /// <param name="sinkConfiguration">Serilog's <c>WriteTo</c>.</param>
    /// <param name="logsToken">The log source token (<c>wt15ls_…</c>).</param>
    /// <param name="ingestUrl">The ingest URL; null for WatchTower15's.</param>
    /// <param name="stream">The stream every line belongs to; null for each event's <c>SourceContext</c>.</param>
    /// <param name="restrictedToMinimumLevel">The least level sent.</param>
    /// <param name="batching">Serilog's batching; null for 1,000 events, 5 seconds and a queue of 10,000.</param>
    /// <returns>The logger configuration, to go on with.</returns>
    public static LoggerConfiguration WatchTower15(
        this LoggerSinkConfiguration sinkConfiguration,
        string logsToken,
        string? ingestUrl = null,
        string? stream = null,
        LogEventLevel restrictedToMinimumLevel = LogEventLevel.Verbose,
        BatchingOptions? batching = null)
    {
        if (sinkConfiguration is null)
        {
            throw new ArgumentNullException(nameof(sinkConfiguration));
        }

        var shipper = new LogShipper(() =>
        {
            Uri? url = null;
            if (!string.IsNullOrWhiteSpace(ingestUrl) && !Uri.TryCreate(ingestUrl!.Trim(), UriKind.Absolute, out url))
            {
                throw new ClientConfigurationException("The sink's `ingestUrl` is not a URL.");
            }

            return new WatchTower15Client(new WatchTower15ClientOptions { LogsToken = logsToken, IngestUrl = url });
        });
        return sinkConfiguration.Sink(new WatchTower15Sink(shipper, stream), batching ?? DefaultBatching(), restrictedToMinimumLevel);
    }

    private static BatchingOptions DefaultBatching() => new()
    {
        BatchSizeLimit = DefaultBatchSizeLimit,
        BufferingTimeLimit = DefaultBufferingTimeLimit,
        QueueLimit = DefaultQueueLimit,
    };
}
