namespace WatchTower15;

/// <summary>
/// No answer: a name, connect or TLS failure, the SDK's own timeout, a cut connection, or an answer above 16 MiB. The caller's own cancellation is
/// never this: it surfaces as <see cref="OperationCanceledException"/>, unchanged (D4).
/// </summary>
public class ApiConnectionException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public ApiConnectionException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What failed.</param>
    public ApiConnectionException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public ApiConnectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// False only when the request was surely never written (a name, connect or TLS failure); true otherwise, a timeout included, since .NET cannot
    /// tell whether it was. A write that is not idempotent is retried only when this is false.
    /// </summary>
    public bool WasSent { get; internal set; } = true;

    /// <summary>True when the answer was larger than 16 MiB and was not read.</summary>
    public bool IsResponseTooLarge { get; internal set; }
}
