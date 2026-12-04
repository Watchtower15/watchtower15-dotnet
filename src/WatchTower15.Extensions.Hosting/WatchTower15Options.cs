using System.Diagnostics.CodeAnalysis;

namespace WatchTower15.Extensions.Hosting;

/// <summary>
/// WatchTower15 in a host (D20), bound from configuration (<c>services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"))</c>): the
/// client's values, the aggregator's (<see cref="Metrics"/>), the log provider's (<see cref="Logs"/>) and <see cref="FailFast"/>. A credential or URL
/// the section leaves empty falls back to its <c>WT15_*</c> variable.
/// </summary>
/// <remarks>
/// A telemetry mistake never takes the application down: a malformed credential is named once at <c>Error</c> (masked) and dropped, so what needs it
/// behaves as if it were missing; any other value the client refuses is named once and left at its default. <see cref="FailFast"/> turns each of them
/// into an <c>OptionsValidationException</c> at start, for staging and CI.
/// </remarks>
public sealed class WatchTower15Options
{
    /// <summary>The API key (<c>wt15ak_…</c>); else <c>WT15_API_KEY</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The metric source token (<c>wt15ms_…</c>); else <c>WT15_METRICS_TOKEN</c>. Without one the aggregator is built disabled.</summary>
    public string? MetricsToken { get; set; }

    /// <summary>The log source token (<c>wt15ls_…</c>); else <c>WT15_LOGS_TOKEN</c>.</summary>
    public string? LogsToken { get; set; }

    /// <summary>The REST API's base URL; else <c>WT15_API_URL</c>, else WatchTower15's.</summary>
    public string? ApiUrl { get; set; }

    /// <summary>The ingest base URL; else <c>WT15_INGEST_URL</c>, else WatchTower15's.</summary>
    public string? IngestUrl { get; set; }

    /// <summary>Each attempt's timeout; null for the client's 15 seconds.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>The connect timeout; null for the client's 2 seconds.</summary>
    public TimeSpan? ConnectTimeout { get; set; }

    /// <summary>The retries after the first attempt; null for the client's 2.</summary>
    public int? MaxRetries { get; set; }

    /// <summary>The application's name and version for the <c>User-Agent</c> (<c>acme-billing/2.1</c>).</summary>
    public string? AppInfo { get; set; }

    /// <summary>The aggregator's declared keys, heartbeat and bounds.</summary>
    public WatchTower15MetricsOptions Metrics { get; set; } = new();

    /// <summary>The log provider's stream, queue, interval and scopes.</summary>
    public WatchTower15LogsOptions Logs { get; set; } = new();

    /// <summary>Turns a malformed credential or a refused value into an <c>OptionsValidationException</c> at start; false by default.</summary>
    public bool FailFast { get; set; }

    /// <summary>The client's handler, for tests: a field, so the binder never reads it.</summary>
    [SuppressMessage("Style", "IDE1006", Justification = "A field, not a property, so the configuration binding generator never binds it.")]
    internal HttpMessageHandler? Transport;
}
