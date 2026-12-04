using System.Text.Json;
using WatchTower15.Internal;

namespace WatchTower15.Ingest;

/// <summary>What a push sent and what the server accepted, summed over every chunk (D16, PHP's <c>IngestResult</c>).</summary>
public sealed class IngestResult
{
    /// <summary>A result; the SDK builds one per push, a test builds one to stand for it.</summary>
    /// <param name="kind"><c>metrics</c> or <c>logs</c>.</param>
    /// <param name="accepted">Whether any chunk was accepted.</param>
    /// <param name="count">The points (or lines) the server counted, summed.</param>
    /// <param name="sent">The items sent.</param>
    /// <param name="rejected">The points refused, by reason.</param>
    /// <param name="batchIds">The server's batch ids, one per chunk.</param>
    /// <param name="idempotencyKeys">The keys the chunks were sent under, in order.</param>
    /// <param name="chunks">The requests made.</param>
    /// <param name="raw">Each chunk's <c>data</c>, as received.</param>
    public IngestResult(
        string kind,
        bool accepted,
        long count,
        int sent,
        IReadOnlyDictionary<RejectionReason, long> rejected,
        IReadOnlyList<string> batchIds,
        IReadOnlyList<string> idempotencyKeys,
        int chunks,
        IReadOnlyList<JsonElement> raw)
    {
        Kind = kind ?? throw new ArgumentNullException(nameof(kind));
        Accepted = accepted;
        Count = count;
        Sent = sent;
        Rejected = rejected ?? throw new ArgumentNullException(nameof(rejected));
        BatchIds = batchIds ?? throw new ArgumentNullException(nameof(batchIds));
        IdempotencyKeys = idempotencyKeys ?? throw new ArgumentNullException(nameof(idempotencyKeys));
        Chunks = chunks;
        Raw = raw ?? throw new ArgumentNullException(nameof(raw));
    }

    /// <summary><c>metrics</c> or <c>logs</c>.</summary>
    public string Kind { get; }

    /// <summary>Whether any chunk was accepted (the answers' <c>accepted</c>).</summary>
    public bool Accepted { get; }

    /// <summary>The points (or lines) the server counted, summed over the chunks (the answers' <c>points</c> or <c>lines</c>).</summary>
    public long Count { get; }

    /// <summary>The items sent.</summary>
    public int Sent { get; }

    /// <summary>
    /// The points refused, by reason (the answers' <c>rejected</c>, summed): for a metric push every reason the SDK knows is present, at 0 when none
    /// was, and a reason it does not know is kept; empty for logs.
    /// </summary>
    public IReadOnlyDictionary<RejectionReason, long> Rejected { get; }

    /// <summary>The batch ids the server gave, one per chunk (the answers' <c>batch_id</c>).</summary>
    public IReadOnlyList<string> BatchIds { get; }

    /// <summary>The <c>Idempotency-Key</c> each chunk was sent under, in order.</summary>
    public IReadOnlyList<string> IdempotencyKeys { get; }

    /// <summary>The requests made: one per chunk.</summary>
    public int Chunks { get; }

    /// <summary>Each chunk's <c>data</c>, as received.</summary>
    public IReadOnlyList<JsonElement> Raw { get; }

    /// <summary>The points refused, over every reason.</summary>
    public long RejectedTotal => Rejected.Values.Sum();

    /// <summary>
    /// The last chunk's answer: its status, request id, rate limit and headers (PHP's <c>lastResponse()</c> after a push); null for an empty push,
    /// which sends nothing, and for a result a test built.
    /// </summary>
    public ResponseInfo? Info { get; internal set; }

    /// <summary>The result of an empty push: nothing sent, every metric reason at 0.</summary>
    internal static IngestResult Empty(string kind)
        => new(kind, false, 0, 0, NoRejections(kind), Array.Empty<string>(), Array.Empty<string>(), 0, Array.Empty<JsonElement>());

    /// <summary>Every reason a metric push can reject a point for, at 0, in the IR's order; none for logs.</summary>
    internal static Dictionary<RejectionReason, long> NoRejections(string kind)
    {
        var rejected = new Dictionary<RejectionReason, long>();
        if (kind == "metrics")
        {
            foreach (var reason in House.RejectionReasons)
            {
                rejected[new RejectionReason(reason)] = 0;
            }
        }

        return rejected;
    }
}
