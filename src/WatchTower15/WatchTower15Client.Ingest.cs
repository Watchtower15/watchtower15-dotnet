using WatchTower15.Ingest;

namespace WatchTower15;

public partial class WatchTower15Client
{
    private IngestClient? _ingest;

    /// <summary>The ingest publishers: custom metric points and log lines, on their source tokens (D16).</summary>
    public virtual IngestClient Ingest => LazyInitializer.EnsureInitialized(ref _ingest, () => new IngestClient(Core, Pipeline))!;
}
