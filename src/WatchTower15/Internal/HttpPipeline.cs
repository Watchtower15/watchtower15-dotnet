using System.Net.Http.Headers;

namespace WatchTower15.Internal;

/// <summary>Which API a request goes to: the error map and the success shape differ (D10).</summary>
internal enum ApiKind
{
    /// <summary>The public REST API, <c>/v1</c>.</summary>
    V1,

    /// <summary>Metric and log ingest.</summary>
    Ingest,
}

/// <summary>One request the SDK sends: what an operation, a push or a check hands to the pipeline. Its body's bytes are the same on every attempt.</summary>
internal sealed class PipelineRequest
{
    internal PipelineRequest(string operation, ApiKind api, HttpMethod method, string url, CredentialKind? credential, RetryPolicy policy)
    {
        Operation = operation;
        Api = api;
        Method = method;
        Url = url;
        Credential = credential;
        Policy = policy;
    }

    /// <summary>The operation's name (<c>public.servers.list</c>, <c>ingest.metrics.push</c>).</summary>
    internal string Operation { get; }

    internal ApiKind Api { get; }

    internal HttpMethod Method { get; }

    /// <summary>The full URL, query included.</summary>
    internal string Url { get; }

    /// <summary>The credential sent as the bearer; null for an unauthenticated probe.</summary>
    internal CredentialKind? Credential { get; }

    internal RetryPolicy Policy { get; }

    /// <summary>The body's bytes, sent unchanged on every attempt; null for none.</summary>
    internal byte[]? Body { get; set; }

    /// <summary>The body's media type.</summary>
    internal string ContentType { get; set; } = "application/json";

    /// <summary>The <c>Idempotency-Key</c> sent on every attempt; null for none.</summary>
    internal string? IdempotencyKey { get; set; }

    /// <summary>Whether a caller's <see cref="RequestOptions.IdempotencyKey"/> is taken (a keyed write); refused otherwise (D12).</summary>
    internal bool TakesCallerKey { get; set; }

    /// <summary>Whether a 204 with an empty body is a success (an operation whose success shape is empty, and <c>RequestAsync</c>).</summary>
    internal bool NoContentIsSuccess { get; set; }
}

/// <summary>
/// The client's pipeline: the call's settings, the credential as the bearer, the SDK's headers, and the attempts through the transport. It is the
/// only place that writes <c>Authorization</c>.
/// </summary>
internal sealed class HttpPipeline
{
    private readonly ClientCore _core;
    private readonly HttpTransport _transport;
    private readonly object _frameworkLock = new();
    private string? _framework;
    private string? _userAgent;

    internal HttpPipeline(ClientCore core)
    {
        _core = core;
        _transport = new HttpTransport(core.Transport, core.ConnectTimeout);
    }

    /// <summary>The <c>User-Agent</c> every request carries (D7).</summary>
    internal string UserAgent
    {
        get
        {
            lock (_frameworkLock)
            {
                return _userAgent ??= UserAgentHeader.Build(SdkInfo.Version, UserAgentHeader.RuntimeToken(), _framework, _core.AppInfo);
            }
        }
    }

    /// <summary>Names the framework once (a WatchTower15 package's own call); a second call is <see cref="InvalidOperationException"/>.</summary>
    internal void UseFramework(string name, string version)
    {
        var token = UserAgentHeader.FrameworkToken(name, version);
        lock (_frameworkLock)
        {
            if (_framework is not null)
            {
                throw new InvalidOperationException("The framework is already set: UseFramework is called once.");
            }

            _framework = token;
            _userAgent = null;
        }
    }

    /// <summary>
    /// Sends a request: the call's settings checked, the credential resolved (a missing one refused before anything is sent), then the attempt.
    /// </summary>
    internal async Task<HttpAnswer> SendAsync(PipelineRequest request, RequestOptions? options, CancellationToken cancellationToken)
    {
        var settings = CallSettings.Resolve(_core, options, request.TakesCallerKey);
        if (settings.IdempotencyKey is not null)
        {
            request.IdempotencyKey = settings.IdempotencyKey;
        }

        var bearer = request.Credential is { } kind ? await _core.CredentialAsync(kind, cancellationToken).ConfigureAwait(false) : null;
        return await AttemptAsync(request, bearer, settings.Timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One attempt: a fresh message (a sent one cannot be sent again) holding the same bytes and key.</summary>
    private async Task<HttpAnswer> AttemptAsync(PipelineRequest request, string? bearer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var message = BuildMessage(request, bearer);
        return await _transport.SendAsync(message, timeout, request.Operation, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage BuildMessage(PipelineRequest request, string? bearer)
    {
        var message = new HttpRequestMessage(request.Method, request.Url);
        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        message.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (bearer is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (request.IdempotencyKey is not null)
        {
            message.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey);
        }

        if (request.Body is not null)
        {
            message.Content = new ByteArrayContent(request.Body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue(request.ContentType);
        }

        return message;
    }
}
