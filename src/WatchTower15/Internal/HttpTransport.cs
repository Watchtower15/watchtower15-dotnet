using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace WatchTower15.Internal;

/// <summary>
/// One <see cref="HttpClient"/> per client over the SDK's own handler or the caller's (D4): no redirect followed, gzip decoded, an infinite
/// <see cref="HttpClient.Timeout"/>, each attempt bounded by a linked token cancelled in real time, answers above 16 MiB refused.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "One HttpClient per client, living as long as the client: a shared singleton with no Dispose (D6). A caller's handler is never disposed.")]
internal sealed class HttpTransport
{
    /// <summary>The largest answer read: 16 MiB.</summary>
    internal const int MaxAnswerBytes = 16 * 1024 * 1024;

    private readonly HttpClient _http;

    internal HttpTransport(HttpMessageHandler? transport, TimeSpan connectTimeout)
    {
        if (transport is not null)
        {
            RefuseRedirects(transport);
            _http = new HttpClient(transport, disposeHandler: false);
        }
        else
        {
            _http = new HttpClient(CreateHandler(connectTimeout), disposeHandler: true);
        }

        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
    }

    /// <summary>
    /// The SDK's handler: on net10.0 a <c>SocketsHttpHandler</c> with the connect timeout and a 5-minute pooled lifetime (a DNS change is seen);
    /// on netstandard2.0 an <see cref="HttpClientHandler"/>, which has neither, so there the attempt's timeout bounds a connect.
    /// </summary>
    internal static HttpMessageHandler CreateHandler(TimeSpan connectTimeout)
    {
#if NET
        return new SocketsHttpHandler
        {
            ConnectTimeout = connectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip,
        };
#else
        _ = connectTimeout;
        return new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip };
#endif
    }

    /// <summary>
    /// Refuses a caller's handler whose primary handler (found through <see cref="DelegatingHandler.InnerHandler"/>) follows redirects: an
    /// <see cref="HttpClientHandler"/> or a <c>SocketsHttpHandler</c> with <c>AllowAutoRedirect</c> true. The netstandard2.0 asset reads a
    /// <c>SocketsHttpHandler</c>'s flag by reflection, by the type's full name, so both assets refuse the same handlers.
    /// </summary>
    internal static void RefuseRedirects(HttpMessageHandler transport)
    {
        var primary = transport;
        while (primary is DelegatingHandler delegating && delegating.InnerHandler is not null)
        {
            primary = delegating.InnerHandler;
        }

        bool follows;
        if (primary is HttpClientHandler clientHandler)
        {
            follows = clientHandler.AllowAutoRedirect;
        }
#if NET
        else if (primary is SocketsHttpHandler socketsHandler)
        {
            follows = socketsHandler.AllowAutoRedirect;
        }
#endif
        else
        {
            follows = FollowsByName(primary);
        }

        if (follows)
        {
            throw new ClientConfigurationException(
                $"`Transport` follows redirects (AllowAutoRedirect is true on its {primary.GetType().Name}): set it false, so a credential never follows a 3xx.");
        }
    }

    private static bool FollowsByName(HttpMessageHandler primary)
    {
#if NET
        _ = primary;
        return false;
#else
        var type = primary.GetType();
        if (type.FullName != "System.Net.Http.SocketsHttpHandler")
        {
            return false;
        }

        return type.GetProperty("AllowAutoRedirect")?.GetValue(primary) is true;
#endif
    }

    /// <summary>
    /// Sends one attempt and reads its answer whole. The caller's cancellation surfaces unchanged; the SDK's own timeout, a failure to connect or
    /// read, and an answer above 16 MiB become <see cref="ApiConnectionException"/>.
    /// </summary>
    internal async Task<HttpAnswer> SendAsync(HttpRequestMessage request, TimeSpan timeout, string operation, CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(timeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers.Concat(response.Content.Headers))
            {
                headers[header.Key] = header.Value.ToArray();
            }

            if (response.Content.Headers.ContentLength > MaxAnswerBytes)
            {
                throw TooLarge(operation);
            }

            var body = await ReadCappedAsync(response.Content, operation, attempt.Token).ConfigureAwait(false);
            return new HttpAnswer((int)response.StatusCode, headers, body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            throw new ApiConnectionException(
                "WatchTower15 API: no answer within the timeout of " + timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s (" + operation + ").", e)
            {
                WasSent = true,
                Operation = operation,
            };
        }
        catch (HttpRequestException e)
        {
            var sent = WasSent(e);
            throw new ApiConnectionException(
                $"WatchTower15 API: {(sent ? "the connection failed" : "could not connect")} ({operation}): {e.Message}", e)
            {
                WasSent = sent,
                Operation = operation,
            };
        }
        catch (IOException e)
        {
            throw new ApiConnectionException($"WatchTower15 API: the connection failed ({operation}): {e.Message}", e)
            {
                WasSent = true,
                Operation = operation,
            };
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>
    /// False only for a failure before the request could be written: a name, connect or TLS failure (<c>HttpRequestError</c> on net10.0; the
    /// inner <see cref="SocketException"/> or <see cref="System.Security.Authentication.AuthenticationException"/> on netstandard2.0).
    /// </summary>
    internal static bool WasSent(HttpRequestException e)
    {
#if NET
        if (e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            return false;
        }

        if (e.HttpRequestError != HttpRequestError.Unknown)
        {
            return true;
        }
#endif
        for (Exception? inner = e.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException or System.Security.Authentication.AuthenticationException)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<byte[]> ReadCappedAsync(HttpContent content, string operation, CancellationToken cancellationToken)
    {
#if NET
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#else
        var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
        using (stream)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            while (true)
            {
#if NET
                var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
#else
                var read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false);
#endif
                if (read == 0)
                {
                    return buffer.ToArray();
                }

                if (buffer.Length + read > MaxAnswerBytes)
                {
                    throw TooLarge(operation);
                }

                buffer.Write(chunk, 0, read);
            }
        }
    }

    private static ApiConnectionException TooLarge(string operation) =>
        new($"WatchTower15 API: the answer is larger than 16 MiB ({operation}).") { WasSent = true, IsResponseTooLarge = true, Operation = operation };
}

/// <summary>One answer, read whole: its status, its headers (case-insensitive) and its decoded body.</summary>
internal sealed class HttpAnswer
{
    internal HttpAnswer(int status, IReadOnlyDictionary<string, IReadOnlyList<string>> headers, byte[] body)
    {
        Status = status;
        Headers = headers;
        Body = body;
    }

    internal int Status { get; }

    internal IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

    internal byte[] Body { get; }

    /// <summary>A header's first value, null when absent.</summary>
    internal string? Header(string name) => Headers.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;
}
