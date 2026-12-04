namespace WatchTower15;

/// <summary>A 429 <c>daily_limit_reached</c> on the REST API: the key's daily allowance is spent.</summary>
public class DailyLimitException : RateLimitException
{
    /// <summary>An exception with no message.</summary>
    public DailyLimitException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public DailyLimitException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public DailyLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
