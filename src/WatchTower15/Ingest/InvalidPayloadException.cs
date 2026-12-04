namespace WatchTower15.Ingest;

/// <summary>
/// An ingest push refused before anything is sent: an item that cannot be sent (its <see cref="Index"/>), or a caller's key out of bounds
/// (<see cref="Index"/> −1).
/// </summary>
public class InvalidPayloadException : WatchTower15Exception
{
    /// <summary>An exception with no message.</summary>
    public InvalidPayloadException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What was refused, naming the item's index or the key.</param>
    public InvalidPayloadException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What was refused.</param>
    /// <param name="innerException">The cause.</param>
    public InvalidPayloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The index of the item refused; −1 when the refusal is not an item's (a caller's key).</summary>
    public int Index { get; internal set; } = -1;
}
