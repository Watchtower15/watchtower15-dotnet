using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using WatchTower15.Ingest;
using WatchTower15.Internal;

namespace WatchTower15.Testing;

/// <summary>
/// The transport of a <see cref="FakeClient"/> (D22): an <see cref="HttpMessageHandler"/> that answers in the process and records every request. An ingest
/// push with nothing queued for it answers PHP's synthetic 200 (every point or line accepted); any other operation answers what
/// <see cref="Queue(string, int, string, IEnumerable{KeyValuePair{string, string}}?)"/> queued for it, in order, else throws
/// <see cref="InvalidOperationException"/> naming it. Assertions throw <see cref="InvalidOperationException"/>, so any test framework reads them.
/// Thread-safe.
/// </summary>
public sealed class FakeTransport : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _queues = new(StringComparer.Ordinal);
    private readonly List<RecordedCall> _calls = new();

    /// <summary>
    /// Queues an answer for an operation: a generated call by its IR id (<c>public.servers.list</c>), <c>public.me.view</c>, <c>ingest.metrics.list</c>,
    /// an ingest push to answer other than the synthetic 200, or <see cref="WatchTower15Client.RequestAsync"/>'s <c>request:&lt;METHOD&gt; &lt;path as
    /// given&gt;</c>. A call takes one answer per attempt, so a retried status needs its retries queued too.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="status">The HTTP status.</param>
    /// <param name="body">The body, as sent: JSON for the API's answers (<c>application/json</c>, or <c>application/problem+json</c> for a <c>/v1</c> status
    /// of 400 or more).</param>
    /// <param name="headers">Headers to answer with (<c>Retry-After</c>, <c>X-Request-Id</c>, a <c>Content-Type</c> of its own).</param>
    /// <returns>This transport, to go on with.</returns>
    public FakeTransport Queue(string operation, int status, string body, IEnumerable<KeyValuePair<string, string>>? headers = null)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        var copy = headers?.ToArray() ?? Array.Empty<KeyValuePair<string, string>>();
        return Enqueue(operation, () => Answer(operation, status, body ?? string.Empty, copy));
    }

    /// <summary>Queues a failure to get an answer for an operation: the exception is thrown from the send (an <see cref="HttpRequestException"/> is a
    /// connection failure the SDK retries by its policy).</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="exception">The exception to throw.</param>
    /// <returns>This transport, to go on with.</returns>
    public FakeTransport Queue(string operation, Exception exception)
    {
        if (operation is null)
        {
            throw new ArgumentNullException(nameof(operation));
        }

        if (exception is null)
        {
            throw new ArgumentNullException(nameof(exception));
        }

        return Enqueue(operation, () => throw exception);
    }

    /// <summary>Every request answered, in order.</summary>
    public IReadOnlyList<RecordedCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.ToArray();
            }
        }
    }

    /// <summary>The points of every metric push, in order, each as sent.</summary>
    public IReadOnlyList<JsonElement> PushedPoints => Pushed(MetricsIngestClient.PushOperation, "points");

    /// <summary>The lines of every log push, in order, each as sent.</summary>
    public IReadOnlyList<JsonElement> PushedLines => Pushed(LogsIngestClient.PushOperation, "lines");

    /// <summary>Throws unless the operation was called, and, with <paramref name="times"/>, exactly that many times.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="times">The number of calls expected; null for at least one.</param>
    public void AssertCalled(string operation, int? times = null)
    {
        var count = Calls.Count(c => c.Operation == operation);
        if (count == 0 || (times is { } expected && count != expected))
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "Expected {0} to be called{1}; it was called {2} time(s).",
                operation,
                times is { } n ? " " + n.ToString(CultureInfo.InvariantCulture) + " time(s)" : string.Empty,
                count));
        }
    }

    /// <summary>Throws if the operation was called; with no operation, if anything was.</summary>
    /// <param name="operation">The operation; null for any.</param>
    public void AssertNotCalled(string? operation = null)
    {
        var found = Calls.Where(c => operation is null || c.Operation == operation).ToArray();
        if (found.Length > 0)
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "Expected {0} not to be called; it was called {1} time(s): {2}.",
                operation ?? "no operation",
                found.Length,
                string.Join(", ", found.Select(c => c.Operation).Distinct())));
        }
    }

    /// <summary>Throws if any point or line was pushed.</summary>
    public void AssertNothingPushed()
    {
        var pushed = PushedPoints.Count + PushedLines.Count;
        if (pushed > 0)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Expected nothing to be pushed; {0} item(s) were.", pushed));
        }
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var raw = request.Content is null ? null : await ReadAsync(request.Content, cancellationToken).ConfigureAwait(false);
        if (raw is { Length: 0 })
        {
            // A request with no body carries an empty one (D4: it keeps the handler from resending it), which is no body here.
            raw = null;
        }

        var recorded = Record(request, raw);
        var operation = OperationTag.Get(request) ?? OperationOf(request.Method.Method, request.RequestUri!.AbsolutePath);
        Func<HttpResponseMessage>? next = null;
        lock (_gate)
        {
            _calls.Add(new RecordedCall(operation, recorded));
            if (_queues.TryGetValue(operation, out var queue) && queue.Count > 0)
            {
                next = queue.Dequeue();
            }
        }

        if (next is not null)
        {
            return next();
        }

        if (operation is MetricsIngestClient.PushOperation or LogsIngestClient.PushOperation)
        {
            return Synthetic(operation, recorded);
        }

        throw new InvalidOperationException($"FakeTransport has no answer queued for {operation}: queue one with Queue(\"{operation}\", status, body).");
    }

    private FakeTransport Enqueue(string operation, Func<HttpResponseMessage> answer)
    {
        lock (_gate)
        {
            if (!_queues.TryGetValue(operation, out var queue))
            {
                queue = new Queue<Func<HttpResponseMessage>>();
                _queues[operation] = queue;
            }

            queue.Enqueue(answer);
        }

        return this;
    }

    private List<JsonElement> Pushed(string operation, string field)
    {
        var items = new List<JsonElement>();
        foreach (var call in Calls)
        {
            if (call.Operation == operation && call.Request.Json is { ValueKind: JsonValueKind.Object } body
                && body.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(list.EnumerateArray());
            }
        }

        return items;
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
#if NET
        return await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
#else
        cancellationToken.ThrowIfCancellationRequested();
        return await content.ReadAsByteArrayAsync().ConfigureAwait(false);
#endif
    }

    private static RecordedRequest Record(HttpRequestMessage request, byte[]? raw)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> all = request.Headers;
        if (request.Content is not null)
        {
            all = all.Concat(request.Content.Headers);
        }

        foreach (var header in all)
        {
            headers[header.Key] = string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase)
                ? string.Join(", ", header.Value.Select(Masked))
                : string.Join(", ", header.Value);
        }

        string? body = null;
        if (raw is not null)
        {
            body = Encoding.UTF8.GetString(raw.Length >= 2 && raw[0] == 0x1f && raw[1] == 0x8b ? Gunzip(raw) : raw);
        }

        return new RecordedRequest(request.Method.Method, request.RequestUri!, headers, body);
    }

    private static string Masked(string value)
    {
        const string Bearer = "Bearer ";
        var credential = value.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase) ? value.Substring(Bearer.Length) : value;
        return Bearer + CredentialFormat.Mask(credential);
    }

    private static byte[] Gunzip(byte[] gzipped)
    {
        using var input = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>PHP's operation for a request the SDK did not tag (one sent through the transport by hand).</summary>
    private static string OperationOf(string method, string path)
    {
        if (path.EndsWith(MetricsIngestClient.Path, StringComparison.Ordinal))
        {
            return method == "GET" ? MetricsIngestClient.ListOperation : MetricsIngestClient.PushOperation;
        }

        if (path.EndsWith(LogsIngestClient.Path, StringComparison.Ordinal))
        {
            return LogsIngestClient.PushOperation;
        }

        return method == "GET" && path.EndsWith("/me", StringComparison.Ordinal) ? "public.me.view" : "request:" + method + " " + path;
    }

    /// <summary>PHP's synthetic answer of a push: the house envelope at 200, every item accepted, each metric rejection reason at 0.</summary>
    private static HttpResponseMessage Synthetic(string operation, RecordedRequest request)
    {
        var metrics = operation == MetricsIngestClient.PushOperation;
        var field = metrics ? "points" : "lines";
        var count = request.Json is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.GetArrayLength()
            : 0;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("status", "success");
            writer.WriteNumber("status_code", 200);
            writer.WriteStartObject("data");
            writer.WriteBoolean("accepted", count > 0);
            writer.WriteString("batch_id", Guid.NewGuid().ToString("D"));
            writer.WriteNumber(field, count);
            if (metrics)
            {
                writer.WriteStartObject("rejected");
                foreach (var reason in House.RejectionReasons)
                {
                    writer.WriteNumber(reason, 0);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteString("request_id", "req-fake");
            writer.WriteString("message", "ok");
            writer.WriteEndObject();
        }

        return Json(HttpStatusCode.OK, buffer.ToArray(), "application/json");
    }

    private static HttpResponseMessage Answer(string operation, int status, string body, KeyValuePair<string, string>[] headers)
    {
        var v1 = !operation.StartsWith("ingest.", StringComparison.Ordinal);
        var contentType = v1 && status >= 400 ? "application/problem+json" : "application/json";
        var answer = Json((HttpStatusCode)status, Encoding.UTF8.GetBytes(body), contentType);
        foreach (var header in headers)
        {
            if (string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                answer.Content.Headers.Remove("Content-Type");
                answer.Content.Headers.TryAddWithoutValidation("Content-Type", header.Value);
            }
            else if (!answer.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                answer.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return answer;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        return new HttpResponseMessage(status) { Content = content };
    }
}
