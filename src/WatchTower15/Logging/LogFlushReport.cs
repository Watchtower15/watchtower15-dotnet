namespace WatchTower15.Logging;

/// <summary>What one flush of the log provider or the Serilog sink did: the lines sent and the lines not sent, by reason (D19).</summary>
public sealed class LogFlushReport
{
    private static readonly IReadOnlyDictionary<string, int> None = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>A report; the SDK makes one per flush, a test builds one to stand for it.</summary>
    /// <param name="linesSent">The lines the API accepted.</param>
    /// <param name="notSent">The lines not sent, by reason; null for none.</param>
    public LogFlushReport(int linesSent, IReadOnlyDictionary<string, int>? notSent = null)
    {
        LinesSent = linesSent;
        NotSent = notSent ?? None;
    }

    /// <summary>The lines the API accepted.</summary>
    public int LinesSent { get; }

    /// <summary>
    /// The lines not sent, by reason: <c>config</c>, <c>missing_token</c>, <c>invalid_payload</c>, <c>volume_limit</c>, <c>rate_limited</c>,
    /// <c>held</c>, <c>connection</c>, <c>rejected_&lt;status&gt;</c>, <c>internal</c>, <c>overflow</c> (the queue was full) and <c>closed</c> (logged
    /// after <c>CloseAsync</c>); non-zero ones only.
    /// </summary>
    public IReadOnlyDictionary<string, int> NotSent { get; }
}
