using System.Globalization;
using WatchTower15.Internal;

namespace WatchTower15.Ingest;

/// <summary>
/// Pushes log lines (<c>client.Ingest.Logs</c>, D16), on the log source token (<see cref="WatchTower15ClientOptions.LogsToken"/>). Every member is
/// virtual and the protected constructor serves mocking (D22).
/// </summary>
public class LogsIngestClient
{
    internal const string PushOperation = "ingest.logs.push";

    internal const string Path = "/api/log-sources/ingest";

    private readonly ClientCore _core;
    private readonly HttpPipeline _pipeline;

    /// <summary>For mocking: a substitute answers its own members.</summary>
    protected LogsIngestClient()
    {
        _core = null!;
        _pipeline = null!;
    }

    internal LogsIngestClient(ClientCore core, HttpPipeline pipeline)
    {
        _core = core;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Sends the lines in chunks of at most 1,000 lines and 5,000,000 bytes of <c>{"lines":[…]}</c>, each gzipped and keyed as a metric push is, in
    /// order, retried as idempotent writes. An empty push sends nothing and answers the empty result.
    /// </summary>
    /// <remarks>
    /// A line whose <see cref="LogLine.Message"/> is blank, and a line over the cap of one request alone, are refused before anything is sent, as
    /// <see cref="InvalidPayloadException"/> naming the line's index; so is a caller's <see cref="RequestOptions.IdempotencyKey"/> that is not 1 to 100
    /// printable ASCII characters with no space (<see cref="InvalidPayloadException.Index"/> −1). A lone surrogate in any of a line's texts is sent as
    /// U+FFFD, and <see cref="LogLine.Message"/> and <see cref="LogLine.RawLine"/> are cut at 65,536 UTF-8 bytes on a character boundary (the server
    /// cuts there too). A chunk that fails throws its exception with <see cref="ApiException.PartialResult"/> holding the chunks before it.
    /// </remarks>
    /// <param name="lines">The lines, in order.</param>
    /// <param name="requestOptions">This call's timeout, retries and idempotency key.</param>
    /// <param name="cancellationToken">Cancels the call; its cancellation surfaces unchanged.</param>
    /// <returns>What was sent and what the server accepted, summed over the chunks.</returns>
    public virtual async Task<IngestResult> PushAsync(IEnumerable<LogLine> lines, RequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (lines is null)
        {
            throw new ArgumentNullException(nameof(lines));
        }

        var list = lines as IReadOnlyList<LogLine> ?? lines.ToArray();
        if (list.Count == 0)
        {
            return IngestResult.Empty("logs");
        }

        await _core.CredentialAsync(CredentialKind.LogsToken, cancellationToken).ConfigureAwait(false);
        var caps = HouseData.Caps;
        var items = new byte[list.Count][];
        for (var i = 0; i < list.Count; i++)
        {
            items[i] = Encode(i, list[i], caps.MessageBytes);
        }

        ChunkPusher.CheckCallerKey(requestOptions);
        var plan = new PushPlan("logs", "lines", PushOperation, Path, CredentialKind.LogsToken, caps.LogsMaxItems, caps.LogsMaxBytes);
        return await ChunkPusher.PushAsync(_core, _pipeline, plan, items, null, requestOptions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A line's wire form (PHP's <c>LogsPublisher.php</c>): a blank message refused naming its index, the texts made whole and cut.</summary>
    internal static byte[] Encode(int index, LogLine? line, int textBytes)
    {
        var at = index.ToString(CultureInfo.InvariantCulture);
        if (line is null)
        {
            throw ChunkPusher.Refused(index, $"Line {at} is null.");
        }

        if (string.IsNullOrWhiteSpace(line.Message))
        {
            throw ChunkPusher.Refused(index, $"Line {at} needs a `Message` that is not blank.");
        }

        var message = Utf8Text.Cut(Utf8Text.Whole(line.Message!), textBytes);
        var rawLine = line.RawLine is null ? null : Utf8Text.Cut(Utf8Text.Whole(line.RawLine), textBytes);
        var streamName = line.StreamName is null ? null : Utf8Text.Whole(line.StreamName);
        var logSource = line.LogSource is null ? null : Utf8Text.Whole(line.LogSource);
        try
        {
            return IngestWire.Encode(writer => line.WriteTo(writer, message, rawLine, streamName, logSource));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            throw new InvalidPayloadException($"Line {at} cannot be encoded as JSON: {e.Message}", e) { Index = index };
        }
    }
}
