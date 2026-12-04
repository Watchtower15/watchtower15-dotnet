using Microsoft.Extensions.Logging;

namespace WatchTower15;

/// <summary>What a <see cref="WatchTower15Client"/> is built from: the three credentials, the two URLs, the bounds and the hooks.</summary>
/// <remarks><see cref="ToString"/> masks every credential.</remarks>
public sealed class WatchTower15ClientOptions
{
    /// <summary>The API key (<c>wt15ak_…</c>), for the REST API; variable <c>WT15_API_KEY</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The metrics token (<c>wt15ms_…</c>), for metric ingest; variable <c>WT15_METRICS_TOKEN</c>.</summary>
    public string? MetricsToken { get; set; }

    /// <summary>The logs token (<c>wt15ls_…</c>), for log ingest; variable <c>WT15_LOGS_TOKEN</c>.</summary>
    public string? LogsToken { get; set; }

    /// <summary>The REST API's base URL; variable <c>WT15_API_URL</c>. <c>http</c> is allowed for loopback hosts only.</summary>
    public Uri? ApiUrl { get; set; }

    /// <summary>The ingest base URL; variable <c>WT15_INGEST_URL</c>. <c>http</c> is allowed for loopback hosts only.</summary>
    public Uri? IngestUrl { get; set; }

    /// <summary>Each attempt's timeout, 15 seconds by default.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The connect timeout, 2 seconds by default.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The retries after the first attempt, 2 by default.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>A handler of the caller's, never disposed by the client; one that follows redirects is refused.</summary>
    public HttpMessageHandler? Transport { get; set; }

    /// <summary>Where the SDK's own logs go (categories under <c>WatchTower15</c>); none by default.</summary>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>The application's name and version, added to the <c>User-Agent</c> (<c>acme-billing/2.1</c>).</summary>
    public string? AppInfo { get; set; }

    /// <summary>The clock every wait and every reading of the time goes through, the attempt timeout excepted.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Resolves the metrics token only when sending; kept 300 seconds once valid, forgotten on an authentication failure.</summary>
    public Func<CancellationToken, ValueTask<string>>? MetricsTokenProvider { get; set; }

    /// <summary>The options with every credential masked.</summary>
    /// <returns>A description that never holds a credential.</returns>
    public override string ToString() => throw new NotImplementedException();
}
