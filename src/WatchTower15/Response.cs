namespace WatchTower15;

/// <summary>An answer with no data (a 204): its status and headers.</summary>
public class Response
{
    /// <summary>An answer read from <paramref name="info"/>.</summary>
    /// <param name="info">The answer's status, headers, request id, rate limit and body.</param>
    protected internal Response(ResponseInfo info)
    {
        Info = info ?? throw new ArgumentNullException(nameof(info));
    }

    /// <summary>The answer's status, headers, request id, rate limit and body.</summary>
    public ResponseInfo Info { get; }

    /// <summary>Builds an answer holding <paramref name="value"/>, for tests.</summary>
    /// <typeparam name="T">The data's type.</typeparam>
    /// <param name="value">The data.</param>
    /// <param name="info">The answer's facts; a 200 with no header when null.</param>
    /// <returns>The answer.</returns>
    public static Response<T> FromValue<T>(T value, ResponseInfo? info = null)
        => new(value, info ?? new ResponseInfo(200, new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase), null, string.Empty, false, null, ReadOnlyMemory<byte>.Empty));
}

/// <summary>An answer's data, converting to it, with the answer's facts in <see cref="Response.Info"/>.</summary>
/// <typeparam name="T">The data's type.</typeparam>
public sealed class Response<T> : Response
{
    internal Response(T value, ResponseInfo info)
        : base(info)
    {
        Value = value;
    }

    /// <summary>The answer's data.</summary>
    public T Value { get; }

    /// <summary>The answer's data.</summary>
    /// <param name="response">The answer.</param>
    public static implicit operator T(Response<T> response) => response is null ? throw new ArgumentNullException(nameof(response)) : response.Value;

    /// <summary>The answer's data.</summary>
    /// <returns>The data.</returns>
    public T ToValue() => Value;
}

/// <summary>What an answer said beside its data.</summary>
public sealed class ResponseInfo
{
    internal ResponseInfo(int status, IReadOnlyDictionary<string, IReadOnlyList<string>> headers, string? requestId, string operation, bool replayed,
        RateLimitState? rateLimit, ReadOnlyMemory<byte> body)
    {
        Status = status;
        Headers = headers;
        RequestId = requestId;
        Operation = operation;
        Replayed = replayed;
        RateLimit = rateLimit;
        Body = body;
    }

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>The answer's headers, by name, case-insensitive.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

    /// <summary>The answer's request id, from its body or its <c>X-Request-Id</c>.</summary>
    public string? RequestId { get; }

    /// <summary>The operation called (<c>public.servers.list</c>, <c>ingest.metrics.push</c>).</summary>
    public string Operation { get; }

    /// <summary>True when a write's answer was replayed for its <c>Idempotency-Key</c>.</summary>
    public bool Replayed { get; }

    /// <summary>The rate limit the answer stated, when it did.</summary>
    public RateLimitState? RateLimit { get; }

    /// <summary>The answer's body, decoded.</summary>
    public ReadOnlyMemory<byte> Body { get; }
}

/// <summary>An answer's <c>X-RateLimit-*</c> headers.</summary>
public sealed class RateLimitState
{
    internal RateLimitState(long? limit, long? remaining, DateTimeOffset? resetAt)
    {
        Limit = limit;
        Remaining = remaining;
        ResetAt = resetAt;
    }

    /// <summary>The requests the window allows.</summary>
    public long? Limit { get; }

    /// <summary>The requests left in the window.</summary>
    public long? Remaining { get; }

    /// <summary>When the window starts again.</summary>
    public DateTimeOffset? ResetAt { get; }
}
