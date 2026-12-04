namespace WatchTower15;

/// <summary>One call's own bounds and idempotency key.</summary>
public sealed class RequestOptions
{
    /// <summary>This call's attempt timeout, in place of the client's.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>This call's retries, in place of the client's.</summary>
    public int? MaxRetries { get; set; }

    /// <summary>The longest wait a retry takes, 60 seconds by default; a longer one is not taken.</summary>
    public TimeSpan? MaxRetryWait { get; set; }

    /// <summary>The <c>Idempotency-Key</c> of a write or a push, else one is made per call; refused on a read.</summary>
    public string? IdempotencyKey { get; set; }
}
