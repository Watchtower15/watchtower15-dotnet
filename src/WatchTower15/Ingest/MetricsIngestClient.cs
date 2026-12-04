using System.Globalization;
using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15.Ingest;

/// <summary>
/// Pushes custom metric points and lists the token's source (<c>client.Ingest.Metrics</c>, D16), on the metric source token
/// (<see cref="WatchTower15ClientOptions.MetricsToken"/> or its provider). Every member is virtual and the protected constructor serves mocking (D22).
/// </summary>
public class MetricsIngestClient
{
    internal const string PushOperation = "ingest.metrics.push";

    internal const string ListOperation = "ingest.metrics.list";

    internal const string Path = "/api/metric-sources/ingest";

    private readonly ClientCore _core;
    private readonly HttpPipeline _pipeline;

    /// <summary>For mocking: a substitute answers its own members.</summary>
    protected MetricsIngestClient()
    {
        _core = null!;
        _pipeline = null!;
    }

    internal MetricsIngestClient(ClientCore core, HttpPipeline pipeline)
    {
        _core = core;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Sends the points in chunks of at most 1,000 points and 1,000,000 bytes of <c>{"points":[…]}</c>, each gzipped and keyed, in order, retried as
    /// idempotent writes. An empty push sends nothing and answers the empty result.
    /// </summary>
    /// <remarks>
    /// Refused before anything is sent, as <see cref="InvalidPayloadException"/> naming the point's index: a point with neither a
    /// <see cref="MetricPoint.MetricType"/> nor a non-empty <see cref="MetricPoint.MetricUuid"/>, with a type other than <c>count</c> or <c>level</c>,
    /// with a value that is not finite, or over the cap of one request alone; and with <see cref="InvalidPayloadException.Index"/> −1, a caller's
    /// <see cref="RequestOptions.IdempotencyKey"/> that is not 1 to 100 printable ASCII characters with no space. A caller's key is used as given for
    /// one chunk and as <c>&lt;key&gt;/&lt;index&gt;</c> for several; else each chunk's key is <c>wt15dotnet-</c> + 64 hex, made from the chunk's
    /// content alone when it holds a point older than 30 days (so sending it again is the same request) and from a nonce of this call otherwise. A
    /// chunk that fails throws its exception with <see cref="ApiException.PartialResult"/> holding the chunks before it; the chunks after it are not
    /// sent.
    /// </remarks>
    /// <param name="points">The points, in order.</param>
    /// <param name="requestOptions">This call's timeout, retries and idempotency key.</param>
    /// <param name="cancellationToken">Cancels the call; its cancellation surfaces unchanged.</param>
    /// <returns>What was sent and what the server accepted, summed over the chunks.</returns>
    public virtual async Task<IngestResult> PushAsync(IEnumerable<MetricPoint> points, RequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (points is null)
        {
            throw new ArgumentNullException(nameof(points));
        }

        var list = points as IReadOnlyList<MetricPoint> ?? points.ToArray();
        if (list.Count == 0)
        {
            return IngestResult.Empty("metrics");
        }

        await _core.CredentialAsync(CredentialKind.MetricsToken, cancellationToken).ConfigureAwait(false);
        var caps = HouseData.Caps;
        var cutoff = _core.Time.GetUtcNow() - caps.BackfillAge;
        var items = new byte[list.Count][];
        var backfill = new bool[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            var point = list[i];
            items[i] = Encode(i, point);
            backfill[i] = point.RecordedAt is { } at && at < cutoff;
        }

        ChunkPusher.CheckCallerKey(requestOptions);
        var plan = new PushPlan("metrics", "points", PushOperation, Path, CredentialKind.MetricsToken, caps.MetricsMaxItems, caps.MetricsMaxBytes);
        return await ChunkPusher.PushAsync(_core, _pipeline, plan, items, backfill, requestOptions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The token's source: its metrics, their status and the organisation's metric allowance, read with a <c>GET</c> on the ingest URL.</summary>
    /// <param name="requestOptions">This call's timeout and retries; an idempotency key is refused on this read.</param>
    /// <param name="cancellationToken">Cancels the call; its cancellation surfaces unchanged.</param>
    /// <returns>The listing.</returns>
    public virtual async Task<MetricSourceListing> ListAsync(RequestOptions? requestOptions = null, CancellationToken cancellationToken = default)
    {
        var request = new PipelineRequest(ListOperation, ApiKind.Ingest, HttpMethod.Get, _core.IngestUrl + Path, CredentialKind.MetricsToken, RetryPolicy.Read);
        var info = await _pipeline.SendAsync(request, requestOptions, cancellationToken).ConfigureAwait(false);
        var listing = MetricSourceListing.Read(ChunkPusher.Data(ListOperation, info));
        listing.Info = info;
        return listing;
    }

    /// <summary>A point's wire form, after PHP's checks (<c>MetricsPublisher.php:62-74</c>), each refusal naming its index.</summary>
    internal static byte[] Encode(int index, MetricPoint? point)
    {
        var at = index.ToString(CultureInfo.InvariantCulture);
        if (point is null)
        {
            throw ChunkPusher.Refused(index, $"Point {at} is null.");
        }

        if (point.MetricType is null && string.IsNullOrEmpty(point.MetricUuid))
        {
            throw ChunkPusher.Refused(index, $"Point {at} needs a `MetricType` (count or level), or a `MetricUuid`.");
        }

        if (point.MetricType is { } type && type != MetricType.Count && type != MetricType.Level)
        {
            throw ChunkPusher.Refused(index, $"Point {at} has a `MetricType` that is not count or level.");
        }

        if (double.IsNaN(point.Value) || double.IsInfinity(point.Value))
        {
            throw ChunkPusher.Refused(index, $"Point {at} has a value that is not finite.");
        }

        try
        {
            return IngestWire.Encode(point.WriteTo);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            throw new InvalidPayloadException($"Point {at} cannot be encoded as JSON: {e.Message}", e) { Index = index };
        }
    }
}
