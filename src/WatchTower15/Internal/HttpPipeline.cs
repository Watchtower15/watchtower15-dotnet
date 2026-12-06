using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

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
/// The client's pipeline (D6, D11, D14): the call's settings, the credential as the bearer, the SDK's headers, the attempts through the transport,
/// the retries by the operation's policy on the client's clock, the answer's facts, the deprecation notices and the error map. It is the only place
/// that writes <c>Authorization</c>.
/// </summary>
internal sealed class HttpPipeline
{
    /// <summary>The category of the SDK's own logs about requests (under <c>WatchTower15</c>, which the SDK's log provider drops: D19).</summary>
    internal const string LogCategory = "WatchTower15.Http";

    private static readonly Action<ILogger, string, string, int, double, Exception?> RetryLog = LoggerMessage.Define<string, string, int, double>(
        LogLevel.Information,
        new EventId(1, "Retry"),
        "WatchTower15 retry of {Operation} ({Reason}), attempt {Attempt}, waiting {WaitSeconds} s.");

    private static readonly Random SharedRandom = new();

    /// <summary>
    /// Whether a request with no body is sent with an empty one: everywhere but .NET Framework. .NET's <c>SocketsHttpHandler</c> sends a request that
    /// has no content again, on a new connection, when its connection closes before any answer (its own retry on a connection failure), which the
    /// SDK never sees: a read would be sent past <c>MaxRetries</c> 0 and a cut connection never surface (PHP's <c>CurlTransportTest</c> H3; conformance
    /// ERR-14). Content of length 0 turns that retry off, so each attempt is the SDK's own, counted by its retry policy (D11); the request carries
    /// <c>Content-Length: 0</c>. .NET Framework's handler refuses a body on a GET and never retries so.
    /// </summary>
    private static readonly bool EmptyBodyHoldsRetries = !System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

    private readonly ClientCore _core;
    private readonly HttpTransport _transport;
    private readonly ILogger _logger;
    private readonly object _frameworkLock = new();
    private string? _framework;
    private string? _userAgent;

    internal HttpPipeline(ClientCore core)
    {
        _core = core;
        _transport = new HttpTransport(core.Transport, core.ConnectTimeout);
        _logger = core.LoggerFactory.CreateLogger(LogCategory);
        RandomFraction = NextFraction;
    }

    /// <summary>The jitter's random source, a fraction in [0, 1): replaced in tests.</summary>
    internal Func<double> RandomFraction { get; set; }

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
    /// Sends a request and answers its facts when it succeeded: the call's settings checked and the credential resolved before anything is sent;
    /// then each attempt, retried by the request's policy (D11) with the same bytes and key, waits on the client's clock and the caller's token;
    /// an answer that is not a success thrown as the error map's exception.
    /// </summary>
    internal async Task<ResponseInfo> SendAsync(PipelineRequest request, RequestOptions? options, CancellationToken cancellationToken)
    {
        var settings = CallSettings.Resolve(_core, options, request.TakesCallerKey);
        if (settings.IdempotencyKey is not null)
        {
            request.IdempotencyKey = settings.IdempotencyKey;
        }

        var bearer = request.Credential is { } kind ? await _core.CredentialAsync(kind, cancellationToken).ConfigureAwait(false) : null;
        var attempt = 0;
        while (true)
        {
            attempt++;
            HttpAnswer answer;
            try
            {
                answer = await AttemptAsync(request, bearer, settings.Timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiConnectionException e) when (attempt <= settings.MaxRetries && RetriesConnection(request.Policy, e))
            {
                var wait = Jitter(attempt);
                RetryLog(_logger, request.Operation, "connection", attempt, wait.TotalSeconds, null);
                await DelayAsync(wait, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var info = ResponseReading.Info(answer, request.Operation);
            DeprecationNotices.Check(request.Operation, answer, _logger);
            if ((request.NoContentIsSuccess && answer.Status == 204 && answer.Body.Length == 0) || ErrorMapper.IsSuccess(request.Api, answer))
            {
                return info;
            }

            var now = _core.Time.GetUtcNow();
            if (attempt <= settings.MaxRetries && RetriesStatus(request.Policy, answer))
            {
                var wait = ErrorMapper.RetryAfter(answer, now)
                    ?? (answer.Status == 429 && request.Api == ApiKind.Ingest ? HouseData.Retry.IngestThrottleWait : Jitter(attempt));
                if (wait <= settings.MaxRetryWait)
                {
                    RetryLog(_logger, request.Operation, "HTTP " + answer.Status.ToString(CultureInfo.InvariantCulture), attempt, wait.TotalSeconds, null);
                    await DelayAsync(wait, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            var failure = ErrorMapper.Map(request.Api, request.Operation, answer, now);
            if (failure is ApiAuthenticationException && request.Credential == CredentialKind.MetricsToken)
            {
                _core.ForgetMetricsToken();
            }

            throw failure;
        }
    }

    /// <summary>
    /// Whether a failure to get an answer is retried: never an answer too large; under <see cref="RetryPolicy.Read"/> and
    /// <see cref="RetryPolicy.IdempotentWrite"/> always; under <see cref="RetryPolicy.ConnectOnly"/> only when the request was never sent.
    /// </summary>
    internal static bool RetriesConnection(RetryPolicy policy, ApiConnectionException e)
        => !e.IsResponseTooLarge && (policy != RetryPolicy.ConnectOnly || !e.WasSent);

    /// <summary>
    /// Whether an answer's status is retried, whatever its body: 408, a 429 other than the daily limit and the log stop, 502, 503 and 504; under
    /// <see cref="RetryPolicy.IdempotentWrite"/> any 5xx; never under <see cref="RetryPolicy.ConnectOnly"/>.
    /// </summary>
    internal static bool RetriesStatus(RetryPolicy policy, HttpAnswer answer)
    {
        if (policy == RetryPolicy.ConnectOnly)
        {
            return false;
        }

        var status = answer.Status;
        if (status == 429)
        {
            var code = ErrorMapper.CodeOf(answer);
            return code is not "daily_limit_reached" and not "log_volume_limit_reached";
        }

        return status is 408 or 502 or 503 or 504 || (policy == RetryPolicy.IdempotentWrite && status >= 500 && status <= 599);
    }

    /// <summary>Full jitter: a wait drawn from [0, min(cap, base × 2^(attempt−1))).</summary>
    internal TimeSpan Jitter(int attempt)
    {
        var retry = HouseData.Retry;
        var ceiling = Math.Min(retry.BackoffCap.TotalMilliseconds, retry.BackoffBase.TotalMilliseconds * Math.Pow(2, attempt - 1));
        return TimeSpan.FromMilliseconds(ceiling * RandomFraction());
    }

    private static double NextFraction()
    {
        lock (SharedRandom)
        {
            return SharedRandom.NextDouble();
        }
    }

    /// <summary>
    /// A wait on the client's clock (D6), cancelled by the caller's token, whose cancellation surfaces unchanged. Every wait, a zero one and one
    /// under a millisecond included, is one timer of the clock's: <c>Task.Delay</c> truncates a wait to whole milliseconds and asks the clock for
    /// no timer at 0, so a full-jitter draw under 1 ms (one in 500 at the first retry) waited on no clock and the conformance runner recorded no
    /// wait (RET-04 and ING-05, "0 wait(s) recorded, expected 1", 6 Dec 2026).
    /// </summary>
    internal Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = _core.Time.CreateTimer(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), done,
            wait == Timeout.InfiniteTimeSpan || wait >= TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(static state => { var (source, token) = ((TaskCompletionSource<bool>, CancellationToken))state!; source.TrySetCanceled(token); }, (done, cancellationToken))
            : default;
        return Waited(done.Task, timer, registration);
    }

    private static async Task Waited(Task done, ITimer timer, CancellationTokenRegistration registration)
    {
        using (timer)
        using (registration)
        {
            await done.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One unauthenticated GET with the client's timeout, its answer whatever its status (the reachability check, D23); a connection failure is
    /// <see cref="ApiConnectionException"/>.
    /// </summary>
    internal Task<HttpAnswer> ProbeAsync(string operation, string url, CancellationToken cancellationToken)
        => AttemptAsync(new PipelineRequest(operation, ApiKind.V1, HttpMethod.Get, url, null, RetryPolicy.Read), null, _core.Timeout, cancellationToken);

    /// <summary>One attempt: a fresh message (a sent one cannot be sent again) holding the same bytes and key.</summary>
    private async Task<HttpAnswer> AttemptAsync(PipelineRequest request, string? bearer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var message = BuildMessage(request, bearer);
        return await _transport.SendAsync(message, timeout, request.Operation, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage BuildMessage(PipelineRequest request, string? bearer)
    {
        var message = new HttpRequestMessage(request.Method, request.Url);
        OperationTag.Set(message, request.Operation);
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
        else if (EmptyBodyHoldsRetries)
        {
            message.Content = new ByteArrayContent(Array.Empty<byte>());
        }

        return message;
    }
}
