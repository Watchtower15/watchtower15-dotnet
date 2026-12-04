namespace WatchTower15;

/// <summary>A 404: no such resource, or none the key may see.</summary>
public class NotFoundException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public NotFoundException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public NotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public NotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
