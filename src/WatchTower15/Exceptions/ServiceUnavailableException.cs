namespace WatchTower15;

/// <summary>A 503: the service is unavailable for now.</summary>
public class ServiceUnavailableException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public ServiceUnavailableException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public ServiceUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public ServiceUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
