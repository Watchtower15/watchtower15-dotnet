namespace WatchTower15.Extensions.Hosting;

/// <summary>The aggregator's options in a host (D20): only declared keys count.</summary>
public sealed class WatchTower15MetricsOptions
{
    /// <summary>
    /// The metric keys the application may count, each to <c>count</c> or <c>level</c> (<c>"orders.shipped": "count"</c>). Required in a host, so a
    /// typo never creates a billable metric: a key not here counts <c>not_allowed</c>, and with none declared every key does. A bad entry (an invalid
    /// key, another type) is named in the aggregator's <c>ConfigProblems</c> and once at <c>Warning</c>; the good ones work.
    /// </summary>
    public Dictionary<string, string> AllowList { get; } = new(StringComparer.Ordinal);

    /// <summary>A count key sent every minute, whether or not anything was counted.</summary>
    public string? Heartbeat { get; set; }

    /// <summary>The minutes kept while ingest does not answer; null for 60.</summary>
    public int? MaxBuckets { get; set; }

    /// <summary>The requests one flush makes, at most; null for 10.</summary>
    public int? MaxRequests { get; set; }
}
