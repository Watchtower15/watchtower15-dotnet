namespace WatchTower15;

/// <summary>A 5xx other than 503: the server failed.</summary>
public class ServerException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public ServerException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public ServerException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public ServerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
