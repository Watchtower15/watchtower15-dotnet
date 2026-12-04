namespace WatchTower15;

/// <summary>A 403 on the REST API: the key lacks the scope or the resource is not the organisation's.</summary>
public class PermissionException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public PermissionException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public PermissionException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public PermissionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
