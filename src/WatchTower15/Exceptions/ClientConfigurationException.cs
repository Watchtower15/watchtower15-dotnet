namespace WatchTower15;

/// <summary>A configuration or an argument the SDK refuses before anything is sent, naming it (a credential masked).</summary>
public class ClientConfigurationException : WatchTower15Exception
{
    /// <summary>An exception with no message.</summary>
    public ClientConfigurationException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What was refused, naming the option or argument.</param>
    public ClientConfigurationException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What was refused.</param>
    /// <param name="innerException">The cause.</param>
    public ClientConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
