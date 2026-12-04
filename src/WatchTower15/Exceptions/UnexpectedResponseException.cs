namespace WatchTower15;

/// <summary>An answer of a shape the SDK cannot read: not JSON, an unknown shape, a redirect (its message names only the host it pointed to).</summary>
public class UnexpectedResponseException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public UnexpectedResponseException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What was unexpected.</param>
    public UnexpectedResponseException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What was unexpected.</param>
    /// <param name="innerException">The cause.</param>
    public UnexpectedResponseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The answer's <c>CF-Ray</c>, when an edge answered.</summary>
    public string? CfRay { get; internal set; }

    /// <summary>The answer's <c>Content-Type</c>.</summary>
    public string? ContentType { get; internal set; }
}
