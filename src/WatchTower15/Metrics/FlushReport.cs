namespace WatchTower15.Metrics;

/// <summary>What one aggregator flush did (PHP's <c>FlushReport</c>): a value for a log line, a health check and a test to assert.</summary>
public sealed class FlushReport
{
    private static readonly IReadOnlyDictionary<string, long> None = new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>A report; the aggregator makes one per flush, a test builds one to stand for it.</summary>
    /// <param name="status"><c>flushed</c>, <c>locked</c> or <c>disabled</c>.</param>
    /// <param name="bucketsSent">The buckets sent.</param>
    /// <param name="bucketsEmpty">The buckets found empty.</param>
    /// <param name="bucketsDropped">The buckets dropped as too old.</param>
    /// <param name="chunksDropped">The chunks refused or not encodable, dropped rather than sent again.</param>
    /// <param name="requests">The requests made.</param>
    /// <param name="points">The points the server counted.</param>
    /// <param name="rejected">The reasons the server reported, summed, non-zero only.</param>
    /// <param name="stopReason">Why the run stopped early, or null.</param>
    /// <param name="errors">The error counters this run read.</param>
    /// <param name="configProblems">The allow-list entries and heartbeat key refused.</param>
    /// <param name="heartbeatAdded">Whether the run counted the heartbeat.</param>
    public FlushReport(
        string status,
        int bucketsSent = 0,
        int bucketsEmpty = 0,
        int bucketsDropped = 0,
        int chunksDropped = 0,
        int requests = 0,
        long points = 0,
        IReadOnlyDictionary<string, long>? rejected = null,
        string? stopReason = null,
        IReadOnlyDictionary<string, long>? errors = null,
        IReadOnlyList<string>? configProblems = null,
        bool heartbeatAdded = false)
    {
        Status = status ?? throw new ArgumentNullException(nameof(status));
        BucketsSent = bucketsSent;
        BucketsEmpty = bucketsEmpty;
        BucketsDropped = bucketsDropped;
        ChunksDropped = chunksDropped;
        Requests = requests;
        Points = points;
        Rejected = rejected ?? None;
        StopReason = stopReason;
        Errors = errors ?? None;
        ConfigProblems = configProblems ?? Array.Empty<string>();
        HeartbeatAdded = heartbeatAdded;
    }

    /// <summary><c>flushed</c>; <c>locked</c> when another run was in flight; <c>disabled</c> when the aggregator is off or closed.</summary>
    public string Status { get; }

    /// <summary>The buckets the run sent.</summary>
    public int BucketsSent { get; }

    /// <summary>The buckets the run found empty.</summary>
    public int BucketsEmpty { get; }

    /// <summary>The buckets the run dropped as older than <see cref="AggregatorOptions.MaxBuckets"/>.</summary>
    public int BucketsDropped { get; }

    /// <summary>The chunks the API refused (a 4xx other than 401, 403 and 408) or the SDK could not encode, dropped rather than sent again.</summary>
    public int ChunksDropped { get; }

    /// <summary>The requests the run made.</summary>
    public int Requests { get; }

    /// <summary>The points the API counted.</summary>
    public long Points { get; }

    /// <summary>The rejection reasons the API reported, summed, non-zero ones only.</summary>
    public IReadOnlyDictionary<string, long> Rejected { get; }

    /// <summary>
    /// Why the run stopped early: <c>auth</c>, <c>config</c>, <c>redirect</c>, <c>transport</c>, <c>internal</c> or <c>max_requests</c>; null when it
    /// did not. The buckets not sent are kept for the next run.
    /// </summary>
    public string? StopReason { get; }

    /// <summary>
    /// The error counters this run read and reset: <c>invalid_key</c>, <c>negative_count</c>, <c>invalid_value</c>, <c>not_allowed</c>,
    /// <c>type_conflict</c>, <c>late_write</c>, <c>dropped_age</c>, <c>dropped_rejected</c>, <c>auth</c>, <c>config</c>, <c>redirect</c>,
    /// <c>transport</c> and <c>internal</c>; non-zero ones only.
    /// </summary>
    public IReadOnlyDictionary<string, long> Errors { get; }

    /// <summary>The allow-list entries and the heartbeat key the aggregator refused, and why.</summary>
    public IReadOnlyList<string> ConfigProblems { get; }

    /// <summary>Whether the run counted the heartbeat.</summary>
    public bool HeartbeatAdded { get; }
}
