namespace WatchTower15;

/// <summary>A 402: the organisation's plan or invoice stops the call.</summary>
public class PaymentRequiredException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public PaymentRequiredException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public PaymentRequiredException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public PaymentRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
