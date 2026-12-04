namespace WatchTower15;

/// <summary>A 413: the body was too large (on ingest the SDK chunks, so this means a bug).</summary>
public class PayloadTooLargeException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public PayloadTooLargeException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public PayloadTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public PayloadTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
