using WatchTower15.Internal;

namespace WatchTower15.Ingest;

/// <summary>
/// The ingest publishers (D16): <see cref="Metrics"/> pushes custom metric points and lists the token's source, <see cref="Logs"/> pushes log lines.
/// They take a source token, not the API key, and send to the ingest URL. Every member is virtual and the protected constructor serves mocking (D22).
/// </summary>
public class IngestClient
{
    /// <summary>For mocking: a substitute answers its own members.</summary>
    protected IngestClient()
    {
        Metrics = null!;
        Logs = null!;
    }

    internal IngestClient(ClientCore core, HttpPipeline pipeline)
    {
        Metrics = new MetricsIngestClient(core, pipeline);
        Logs = new LogsIngestClient(core, pipeline);
    }

    /// <summary>Custom metric points: <c>PushAsync</c> and <c>ListAsync</c>, on the metric source token.</summary>
    public virtual MetricsIngestClient Metrics { get; }

    /// <summary>Log lines: <c>PushAsync</c>, on the log source token.</summary>
    public virtual LogsIngestClient Logs { get; }
}
