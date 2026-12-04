using System.Text.Json;

namespace WatchTower15;

/// <summary>An answer the SDK does not take as a success: its status, code, detail, request id and headers (D10).</summary>
public class ApiException : WatchTower15Exception
{
    /// <summary>An exception with no message.</summary>
    public ApiException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public ApiException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public ApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The HTTP status; 0 when no answer came.</summary>
    public int Status { get; internal set; }

    /// <summary>The problem's <c>code</c>.</summary>
    public string? ErrorCode { get; internal set; }

    /// <summary>The problem's <c>detail</c>.</summary>
    public string? Detail { get; internal set; }

    /// <summary>The answer's request id.</summary>
    public string? RequestId { get; internal set; }

    /// <summary>The problem body, as received.</summary>
    public JsonElement? Problem { get; internal set; }

    /// <summary>The answer's headers.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Headers { get; internal set; }

    /// <summary>The wait the answer asked for (<c>Retry-After</c>).</summary>
    public TimeSpan? RetryAfter { get; internal set; }

    /// <summary>The operation called.</summary>
    public string? Operation { get; internal set; }

    /// <summary>What a multi-chunk push sent before it failed.</summary>
    public object? PartialResult { get; internal set; }
}
