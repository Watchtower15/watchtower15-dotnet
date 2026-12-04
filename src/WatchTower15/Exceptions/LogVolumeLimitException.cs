namespace WatchTower15;

/// <summary>An ingest 429 <c>log_volume_limit_reached</c>: log ingest is stopped until <see cref="ResumesAt"/>.</summary>
public class LogVolumeLimitException : RateLimitException
{
    /// <summary>An exception with no message.</summary>
    public LogVolumeLimitException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public LogVolumeLimitException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public LogVolumeLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>When log ingest resumes (the problem's <c>data.resumes_at</c>), in UTC.</summary>
    public DateTimeOffset? ResumesAt { get; internal set; }
}
