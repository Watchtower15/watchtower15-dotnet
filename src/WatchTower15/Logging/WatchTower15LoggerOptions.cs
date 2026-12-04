using WatchTower15.Ingest;

namespace WatchTower15.Logging;

/// <summary>How <see cref="WatchTower15LoggerProvider"/> maps, queues and sends log records (D19).</summary>
public sealed class WatchTower15LoggerOptions
{
    /// <summary>The queue's default capacity.</summary>
    internal const int DefaultQueueCapacity = 10_000;

    /// <summary>
    /// The stream every line belongs to; null for the logger's category. A name that does not match <c>^[A-Za-z0-9._/@:+-]{1,255}$</c> is left out of
    /// the line.
    /// </summary>
    public string? Stream { get; set; }

    /// <summary>Whether a line carries the scopes it was logged in, after its state's pairs; false by default.</summary>
    public bool IncludeScopes { get; set; }

    /// <summary>How many lines wait to be sent: 10,000 by default (zero or negative). A line that finds the queue full is dropped and counted <c>overflow</c>.</summary>
    public int QueueCapacity { get; set; } = DefaultQueueCapacity;

    /// <summary>How often queued lines are sent: 5 seconds by default, from 1 to 60 seconds. 1,000 lines or 5,000,000 bytes queued send at once.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Changes a line before it is queued, to redact it; returning null drops it.</summary>
    public Func<LogLine, LogLine?>? Transform { get; set; }

    /// <summary>
    /// Starts no sender task: lines wait in the queue, up to <see cref="QueueCapacity"/>, for <c>FlushAsync</c> or <c>CloseAsync</c>, which send them in
    /// one push cut into chunks (AWS Lambda and Azure Functions, where a frozen task sends nothing; tests).
    /// </summary>
    public bool ManualFlush { get; set; }
}
