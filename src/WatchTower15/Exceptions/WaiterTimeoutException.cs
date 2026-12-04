using WatchTower15.Models;

namespace WatchTower15;

/// <summary>A scan still <c>queued</c> or <c>running</c> when <c>WaitUntilFinishedAsync</c>'s timeout passed: <see cref="Scan"/> is the last poll's.</summary>
public class WaiterTimeoutException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public WaiterTimeoutException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the wait saw last.</param>
    public WaiterTimeoutException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the wait saw last.</param>
    /// <param name="innerException">The cause.</param>
    public WaiterTimeoutException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The scan as the last poll answered it.</summary>
    public ScansView? Scan { get; internal set; }
}
