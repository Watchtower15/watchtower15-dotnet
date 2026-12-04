using System.Globalization;
using System.Text;
using System.Text.Json;
using WatchTower15.Ingest;

namespace WatchTower15.Internal;

/// <summary>What one kind of push needs beyond its items: its envelope, its answer's count field, its operation, path, credential and caps.</summary>
internal sealed class PushPlan
{
    internal PushPlan(string kind, string envelopeKey, string operation, string path, CredentialKind credential, int maxItems, int maxBytes)
    {
        Kind = kind;
        EnvelopeKey = envelopeKey;
        Operation = operation;
        Path = path;
        Credential = credential;
        MaxItems = maxItems;
        MaxBytes = maxBytes;
    }

    /// <summary><c>metrics</c> or <c>logs</c>.</summary>
    internal string Kind { get; }

    /// <summary>The body's one key, <c>points</c> or <c>lines</c>, which is also the answer's count field.</summary>
    internal string EnvelopeKey { get; }

    /// <summary>PHP's operation name (<c>ingest.metrics.push</c>), as <see cref="ApiException.Operation"/> and the fakes give it.</summary>
    internal string Operation { get; }

    /// <summary>The path under the ingest URL.</summary>
    internal string Path { get; }

    internal CredentialKind Credential { get; }

    internal int MaxItems { get; }

    internal int MaxBytes { get; }
}

/// <summary>One request body: the JSON envelope holding <see cref="Count"/> items, and whether one of them is old enough to need a content key.</summary>
internal sealed class PushChunk
{
    internal PushChunk(byte[] json, int count, bool backfill)
    {
        Json = json;
        Count = count;
        Backfill = backfill;
    }

    internal byte[] Json { get; }

    internal int Count { get; }

    internal bool Backfill { get; }
}

/// <summary>
/// The shared push (D16, PHP's <c>ChunkPusher</c>): cut the encoded items into chunks under the caps, key each chunk, gzip it, send the chunks in order
/// under <see cref="RetryPolicy.IdempotentWrite"/> and fold the answers into one <see cref="IngestResult"/>.
/// </summary>
internal static class ChunkPusher
{
    /// <summary>The language prefix of the SDK's own keys, which names the SDK that made a key in the server's ledger.</summary>
    internal const string KeyPrefix = "wt15dotnet-";

    /// <summary>
    /// The ingest rule for a caller's key (PHP's <c>ChunkPusher.php:23</c>, ING-07): 1 to 100 visible ASCII characters, no space, else
    /// <see cref="InvalidPayloadException"/> with <see cref="InvalidPayloadException.Index"/> −1, before anything is sent.
    /// </summary>
    internal static void CheckCallerKey(RequestOptions? options)
    {
        var key = options?.IdempotencyKey;
        if (key is not null && !CallSettings.IsVisibleAscii(key, 100))
        {
            throw new InvalidPayloadException(
                $"The idempotency key `{key}` must be 1 to 100 printable ASCII characters, with no space.");
        }
    }

    /// <summary>
    /// The encoded items, in order, packed into envelopes <c>{"&lt;key&gt;":[…]}</c> of at most <paramref name="maxItems"/> items and
    /// <paramref name="maxBytes"/> bytes; an item over the cap alone is <see cref="InvalidPayloadException"/> naming its index.
    /// <paramref name="backfill"/>[i] says whether item i needs a content key; it may be null.
    /// </summary>
    internal static List<PushChunk> Cut(string envelopeKey, IReadOnlyList<byte[]> items, IReadOnlyList<bool>? backfill, int maxItems, int maxBytes)
    {
        var open = Encoding.UTF8.GetBytes("{\"" + envelopeKey + "\":[");
        var overhead = open.Length + 2;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Length + overhead > maxBytes)
            {
                throw Refused(i, string.Format(CultureInfo.InvariantCulture, "Item {0} is {1} bytes encoded, over the {2}-byte cap of one request.", i,
                    items[i].Length, maxBytes));
            }
        }

        var chunks = new List<PushChunk>();
        var current = new List<byte[]>();
        var size = overhead;
        var old = false;
        for (var i = 0; i < items.Count; i++)
        {
            var add = items[i].Length + (current.Count == 0 ? 0 : 1);
            if (current.Count > 0 && (current.Count >= maxItems || size + add > maxBytes))
            {
                chunks.Add(Envelope(open, current, old));
                current = new List<byte[]>();
                size = overhead;
                old = false;
                add = items[i].Length;
            }

            current.Add(items[i]);
            size += add;
            old = old || (backfill is not null && i < backfill.Count && backfill[i]);
        }

        chunks.Add(Envelope(open, current, old));
        return chunks;
    }

    /// <summary>An item refused before anything is sent, naming its index.</summary>
    internal static InvalidPayloadException Refused(int index, string message) => new(message) { Index = index };

    /// <summary>
    /// Sends the items (already checked and encoded) and folds the answers. The caller's key (checked by <see cref="CheckCallerKey"/>) is used as
    /// given for one chunk and as <c>&lt;key&gt;/&lt;index&gt;</c> for several; else each chunk's key is <c>wt15dotnet-</c> + SHA-256 of the token's
    /// hash, the chunk's index, its body's hash and, unless the chunk holds a backfill point, the call's nonce. A chunk that fails throws its
    /// exception with <see cref="ApiException.PartialResult"/> holding the chunks before it; the chunks after it are not sent.
    /// </summary>
    internal static async Task<IngestResult> PushAsync(ClientCore core, HttpPipeline pipeline, PushPlan plan, IReadOnlyList<byte[]> items,
        IReadOnlyList<bool>? backfill, RequestOptions? options, CancellationToken cancellationToken)
    {
        var callerKey = options?.IdempotencyKey;
        var chunks = Cut(plan.EnvelopeKey, items, backfill, plan.MaxItems, plan.MaxBytes);
        var tokenHash = IngestWire.Sha256Hex(await core.CredentialAsync(plan.Credential, cancellationToken).ConfigureAwait(false));
        var nonce = IngestWire.RandomHex(16);

        // The pipeline takes the call's bounds; the key is the chunk's own, set below, so the caller's is not handed on.
        var bounds = options is null ? null : new RequestOptions { Timeout = options.Timeout, MaxRetries = options.MaxRetries, MaxRetryWait = options.MaxRetryWait };
        var fold = new Fold(plan.Kind);
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];
            string key;
            if (callerKey is not null)
            {
                key = chunks.Count == 1 ? callerKey : callerKey + "/" + index.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var material = tokenHash + "\n" + index.ToString(CultureInfo.InvariantCulture) + "\n" + IngestWire.Sha256Hex(chunk.Json);
                if (!chunk.Backfill)
                {
                    material += "\n" + nonce;
                }

                key = KeyPrefix + IngestWire.Sha256Hex(material);
            }

            var request = new PipelineRequest(plan.Operation, ApiKind.Ingest, HttpMethod.Post, core.IngestUrl + plan.Path, plan.Credential, RetryPolicy.IdempotentWrite)
            {
                Body = IngestWire.Gzip(chunk.Json),
                ContentType = "application/json",
                IdempotencyKey = key,
            };
            ResponseInfo info;
            try
            {
                info = await pipeline.SendAsync(request, bounds, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiException e)
            {
                if (fold.Chunks > 0)
                {
                    e.PartialResult = fold.Result();
                }

                throw;
            }

            fold.Add(plan, chunk, key, Data(plan.Operation, info), info);
        }

        return fold.Result();
    }

    /// <summary>A success's <c>data</c> object; a body that is not one is <see cref="UnexpectedResponseException"/>.</summary>
    internal static JsonElement Data(string operation, ResponseInfo info)
    {
        try
        {
            using var document = JsonDocument.Parse(info.Body);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object)
            {
                return data.Clone();
            }
        }
        catch (JsonException e)
        {
            throw OperationRunner.Unexpected(operation, info, "the answer does not decode: " + e.Message, e);
        }

        throw OperationRunner.Unexpected(operation, info, "the answer holds no data object", null);
    }

    private static PushChunk Envelope(byte[] open, List<byte[]> items, bool backfill)
    {
        var length = open.Length + 2 + items.Sum(i => i.Length) + Math.Max(0, items.Count - 1);
        var json = new byte[length];
        Buffer.BlockCopy(open, 0, json, 0, open.Length);
        var at = open.Length;
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                json[at++] = (byte)',';
            }

            Buffer.BlockCopy(items[i], 0, json, at, items[i].Length);
            at += items[i].Length;
        }

        json[at++] = (byte)']';
        json[at] = (byte)'}';
        return new PushChunk(json, items.Count, backfill);
    }

    /// <summary>The answers of the chunks sent so far, summed.</summary>
    private sealed class Fold
    {
        private readonly string _kind;
        private readonly Dictionary<RejectionReason, long> _rejected;
        private readonly List<string> _batchIds = new();
        private readonly List<string> _keys = new();
        private readonly List<JsonElement> _raw = new();
        private bool _accepted;
        private long _count;
        private int _sent;
        private ResponseInfo? _info;

        internal Fold(string kind)
        {
            _kind = kind;
            _rejected = IngestResult.NoRejections(kind);
        }

        internal int Chunks { get; private set; }

        internal void Add(PushPlan plan, PushChunk chunk, string key, JsonElement data, ResponseInfo info)
        {
            Chunks++;
            _info = info;
            _sent += chunk.Count;
            _accepted |= data.TryGetProperty("accepted", out var accepted) && accepted.ValueKind == JsonValueKind.True;
            if (data.TryGetProperty(plan.EnvelopeKey, out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var n))
            {
                _count += n;
            }

            if (data.TryGetProperty("batch_id", out var batch) && batch.ValueKind == JsonValueKind.String)
            {
                _batchIds.Add(batch.GetString()!);
            }

            _keys.Add(key);
            _raw.Add(data);
            if (_kind == "metrics" && data.TryGetProperty("rejected", out var rejected) && rejected.ValueKind == JsonValueKind.Object)
            {
                foreach (var reason in rejected.EnumerateObject())
                {
                    if (reason.Value.ValueKind == JsonValueKind.Number && reason.Value.TryGetInt64(out var value))
                    {
                        var known = new RejectionReason(reason.Name);
                        _rejected[known] = (_rejected.TryGetValue(known, out var sum) ? sum : 0) + value;
                    }
                }
            }
        }

        internal IngestResult Result()
            => new(_kind, _accepted, _count, _sent, new Dictionary<RejectionReason, long>(_rejected), _batchIds.ToArray(), _keys.ToArray(), Chunks, _raw.ToArray())
            {
                Info = _info,
            };
    }
}
