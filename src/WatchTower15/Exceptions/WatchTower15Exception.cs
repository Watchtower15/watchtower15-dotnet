namespace WatchTower15;

/// <summary>The base of everything the SDK throws for a call or a configuration, so one <c>catch</c> covers them.</summary>
public class WatchTower15Exception : Exception
{
    /// <summary>An exception with no message.</summary>
    public WatchTower15Exception()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What went wrong; never a credential, a header value or a body.</param>
    public WatchTower15Exception(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public WatchTower15Exception(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
