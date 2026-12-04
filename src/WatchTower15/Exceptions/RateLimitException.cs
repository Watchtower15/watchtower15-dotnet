namespace WatchTower15;

/// <summary>A 429: too many requests; <see cref="ApiException.RetryAfter"/> says when to try again. The base of the daily limit and the log volume stop.</summary>
public class RateLimitException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public RateLimitException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public RateLimitException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public RateLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
