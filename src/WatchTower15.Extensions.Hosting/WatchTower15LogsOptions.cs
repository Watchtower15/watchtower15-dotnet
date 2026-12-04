namespace WatchTower15.Extensions.Hosting;

/// <summary>The log provider's options in a host (D20); <c>builder.Logging.AddWatchTower15(…)</c>'s own action wins over them.</summary>
public sealed class WatchTower15LogsOptions
{
    /// <summary>The stream every line belongs to; null for the logger's category.</summary>
    public string? Stream { get; set; }

    /// <summary>How many lines wait to be sent; null for 10,000.</summary>
    public int? QueueCapacity { get; set; }

    /// <summary>How often queued lines are sent; null for 5 seconds.</summary>
    public TimeSpan? FlushInterval { get; set; }

    /// <summary>Whether a line carries the scopes it was logged in.</summary>
    public bool? IncludeScopes { get; set; }
}
