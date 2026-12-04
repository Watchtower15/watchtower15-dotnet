using System.Net;
using System.Text;

namespace WatchTower15.Tests.Support;

/// <summary>A request the handler saw, read whole before the answer: method, URL, headers (request and content) and body.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Url, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    internal string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// A transport that records every request and answers from a function (each attempt included), so nothing leaves the process. Its
/// <see cref="HttpMessageHandler"/> base is what <see cref="WatchTower15ClientOptions.Transport"/> takes.
/// </summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Func<RecordedRequest, int, Task<HttpResponseMessage>> _answer;
    private readonly List<RecordedRequest> _requests = new();

    internal RecordingHandler(Func<RecordedRequest, int, Task<HttpResponseMessage>> answer)
    {
        _answer = answer;
    }

    internal RecordingHandler(Func<RecordedRequest, int, HttpResponseMessage> answer)
        : this((r, n) => Task.FromResult(answer(r, n)))
    {
    }

    internal IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToArray();
            }
        }
    }

    /// <summary>A JSON answer with optional headers.</summary>
    internal static HttpResponseMessage Json(int status, string json, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            // User-Agent's product tokens go on the wire separated by spaces; every other header's values by commas.
            headers[header.Key] = string.Join(header.Key == "User-Agent" ? " " : ", ", header.Value);
        }

        var body = Array.Empty<byte>();
        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }

            body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        var recorded = new RecordedRequest(request.Method, request.RequestUri!, headers, body);
        int index;
        lock (_requests)
        {
            _requests.Add(recorded);
            index = _requests.Count - 1;
        }

        // The request's own token ends the wait for a slow answer, as a real connection's would.
        return await _answer(recorded, index).WaitAsync(cancellationToken);
    }
}
