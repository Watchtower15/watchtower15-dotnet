namespace WatchTower15;

/// <summary>A 422 <c>limit_reached</c> or <c>held_limit_reached</c>: the plan's limit; <see cref="Limit"/> and <see cref="Used"/> when the problem states them.</summary>
public class LimitReachedException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public LimitReachedException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public LimitReachedException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public LimitReachedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The plan's limit, when the problem states it.</summary>
    public long? Limit { get; internal set; }

    /// <summary>How much of the limit is used, when the problem states it.</summary>
    public long? Used { get; internal set; }
}
