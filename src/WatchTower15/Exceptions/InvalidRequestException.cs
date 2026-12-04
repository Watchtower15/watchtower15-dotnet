namespace WatchTower15;

/// <summary>A 400, or a 422 other than a limit: the request was refused; <see cref="Errors"/> holds the problem's errors by field.</summary>
public class InvalidRequestException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public InvalidRequestException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public InvalidRequestException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public InvalidRequestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The problem's <c>errors</c>, by field name: each field's messages; empty when the problem has none.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Errors { get; internal set; } = new Dictionary<string, IReadOnlyList<string>>();
}
