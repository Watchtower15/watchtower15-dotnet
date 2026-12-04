using System.Text.Json;

namespace WatchTower15.Testing;

/// <summary>One request a <see cref="FakeTransport"/> answered, by its operation (a retry is a call of its own).</summary>
public sealed class RecordedCall
{
    /// <summary>A call; the fake builds it.</summary>
    /// <param name="operation">The operation's name.</param>
    /// <param name="request">The request.</param>
    public RecordedCall(string operation, RecordedRequest request)
    {
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
        Request = request ?? throw new ArgumentNullException(nameof(request));
    }

    /// <summary>
    /// The operation: a generated call's IR id (<c>public.servers.list</c>), <c>public.me.view</c>, <c>request:&lt;METHOD&gt; &lt;path as given&gt;</c>
    /// for <see cref="WatchTower15Client.RequestAsync"/>, or <c>ingest.metrics.push</c>, <c>ingest.metrics.list</c>, <c>ingest.logs.push</c>.
    /// </summary>
    public string Operation { get; }

    /// <summary>The request as sent, its credential masked and its body gunzipped.</summary>
    public RecordedRequest Request { get; }

    /// <inheritdoc/>
    public override string ToString() => Operation + " " + Request.Method + " " + Request.Uri;
}

/// <summary>A request as a <see cref="FakeTransport"/> saw it: <c>Authorization</c> masked, the body gunzipped and read as JSON when it is.</summary>
public sealed class RecordedRequest
{
    internal RecordedRequest(string method, Uri uri, IReadOnlyDictionary<string, string> headers, string? body)
    {
        Method = method;
        Uri = uri;
        Headers = headers;
        Body = body;
        if (body is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                Json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                Json = null;
            }
        }
    }

    /// <summary>The method (<c>GET</c>, <c>POST</c>, …).</summary>
    public string Method { get; }

    /// <summary>The full URL, query included.</summary>
    public Uri Uri { get; }

    /// <summary>The headers, request and content headers both, a repeated one joined by <c>, </c>; <c>Authorization</c> masked (<c>Bearer wt15ak_…0000</c>).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>The body as UTF-8 text, gunzipped when it was gzipped; null with no body (or an empty one).</summary>
    public string? Body { get; }

    /// <summary>The body as JSON; null with no body or one that is not JSON.</summary>
    public JsonElement? Json { get; }

    /// <summary>A header's value by name, any case; null when absent.</summary>
    /// <param name="name">The header's name.</param>
    /// <returns>Its value.</returns>
    public string? Header(string name)
    {
        foreach (var pair in Headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }
}
