using System.Text.Json;

namespace WatchTower15.Internal;

/// <summary>The IR's <c>house</c> block (<see cref="House.HouseJson"/>), read once: the defaults and caps every SDK shares, so the runtime reads one table.</summary>
internal static class HouseData
{
    private static readonly Lazy<ClientDefaults> LazyClient = new(ReadClient);

    private static readonly Lazy<RetryDefaults> LazyRetry = new(ReadRetry);

    private static readonly Lazy<IngestCaps> LazyCaps = new(ReadCaps);

    /// <summary>The client's defaults and bounds (SDK 02 D2).</summary>
    internal static ClientDefaults Client => LazyClient.Value;

    /// <summary>The retry waits (SDK 02 D10).</summary>
    internal static RetryDefaults Retry => LazyRetry.Value;

    /// <summary>The ingest caps: chunk items and bytes, the text cut, the backfill age (SDK 02 D15, D17, D18).</summary>
    internal static IngestCaps Caps => LazyCaps.Value;

    private static IngestCaps ReadCaps()
    {
        using var document = JsonDocument.Parse(House.HouseJson);
        var caps = document.RootElement.GetProperty("caps");
        return new IngestCaps(
            caps.GetProperty("metrics").GetProperty("max_items").GetInt32(),
            caps.GetProperty("metrics").GetProperty("max_bytes").GetInt32(),
            caps.GetProperty("logs").GetProperty("max_items").GetInt32(),
            caps.GetProperty("logs").GetProperty("max_bytes").GetInt32(),
            caps.GetProperty("message_bytes").GetInt32(),
            TimeSpan.FromDays(caps.GetProperty("backfill_age_days").GetDouble()));
    }

    private static RetryDefaults ReadRetry()
    {
        using var document = JsonDocument.Parse(House.HouseJson);
        var retry = document.RootElement.GetProperty("retry");
        return new RetryDefaults(
            TimeSpan.FromMilliseconds(retry.GetProperty("backoff_base_ms").GetDouble()),
            TimeSpan.FromMilliseconds(retry.GetProperty("backoff_cap_ms").GetDouble()),
            TimeSpan.FromSeconds(retry.GetProperty("ingest_429_wait_s").GetDouble()),
            TimeSpan.FromSeconds(retry.GetProperty("max_retry_wait_s").GetDouble()));
    }

    private static ClientDefaults ReadClient()
    {
        using var document = JsonDocument.Parse(House.HouseJson);
        var client = document.RootElement.GetProperty("client");
        var bounds = client.GetProperty("bounds");
        return new ClientDefaults(
            client.GetProperty("api_url").GetString()!,
            client.GetProperty("ingest_url").GetString()!,
            TimeSpan.FromSeconds(bounds.GetProperty("timeout_s").GetProperty("max").GetDouble()),
            bounds.GetProperty("max_retries").GetProperty("min").GetInt32(),
            bounds.GetProperty("max_retries").GetProperty("max").GetInt32());
    }

    /// <summary>The client's default URLs and the bounds of its options.</summary>
    internal sealed class ClientDefaults
    {
        internal ClientDefaults(string apiUrl, string ingestUrl, TimeSpan timeoutMax, int maxRetriesMin, int maxRetriesMax)
        {
            ApiUrl = apiUrl;
            IngestUrl = ingestUrl;
            TimeoutMax = timeoutMax;
            MaxRetriesMin = maxRetriesMin;
            MaxRetriesMax = maxRetriesMax;
        }

        internal string ApiUrl { get; }

        internal string IngestUrl { get; }

        internal TimeSpan TimeoutMax { get; }

        internal int MaxRetriesMin { get; }

        internal int MaxRetriesMax { get; }
    }

    /// <summary>The backoff's base and cap, the ingest 429's wait with no <c>Retry-After</c>, and the longest wait a retry takes.</summary>
    internal sealed class RetryDefaults
    {
        internal RetryDefaults(TimeSpan backoffBase, TimeSpan backoffCap, TimeSpan ingestThrottleWait, TimeSpan maxRetryWait)
        {
            BackoffBase = backoffBase;
            BackoffCap = backoffCap;
            IngestThrottleWait = ingestThrottleWait;
            MaxRetryWait = maxRetryWait;
        }

        internal TimeSpan BackoffBase { get; }

        internal TimeSpan BackoffCap { get; }

        internal TimeSpan IngestThrottleWait { get; }

        internal TimeSpan MaxRetryWait { get; }
    }

    /// <summary>The caps of one ingest request and of a log line's text, and the age from which a metric point is a backfill.</summary>
    internal sealed class IngestCaps
    {
        internal IngestCaps(int metricsMaxItems, int metricsMaxBytes, int logsMaxItems, int logsMaxBytes, int messageBytes, TimeSpan backfillAge)
        {
            MetricsMaxItems = metricsMaxItems;
            MetricsMaxBytes = metricsMaxBytes;
            LogsMaxItems = logsMaxItems;
            LogsMaxBytes = logsMaxBytes;
            MessageBytes = messageBytes;
            BackfillAge = backfillAge;
        }

        internal int MetricsMaxItems { get; }

        internal int MetricsMaxBytes { get; }

        internal int LogsMaxItems { get; }

        internal int LogsMaxBytes { get; }

        /// <summary>Where a log line's <c>message</c> and <c>raw_line</c> are cut, in UTF-8 bytes.</summary>
        internal int MessageBytes { get; }

        internal TimeSpan BackfillAge { get; }
    }
}
