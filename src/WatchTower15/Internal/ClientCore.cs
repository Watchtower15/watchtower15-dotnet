using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WatchTower15.Internal;

/// <summary>
/// What a client resolves from its options (D6), checked in PHP's order: the bounds, the application name, the credentials, then the URLs. It
/// holds the credentials as <see cref="Secret"/>s, so no member of it returns one; the pipeline, an aggregator and a log shipper share it.
/// </summary>
internal sealed class ClientCore
{
    /// <summary>How long a metric token the provider returned is kept once valid.</summary>
    internal static readonly TimeSpan TokenMemo = TimeSpan.FromSeconds(300);

    private static readonly char[] QueryOrFragment = { '?', '#' };

    private static readonly Regex AppInfoShape = new(@"^[A-Za-z0-9._-]+/[A-Za-z0-9._+-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Secret? _apiKey;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Secret? _metricsToken;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Secret? _logsToken;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Func<CancellationToken, ValueTask<string>>? _metricsTokenProvider;

    private readonly object _memoLock = new();

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private Secret? _memo;

    private DateTimeOffset _memoAt;

    internal ClientCore(WatchTower15ClientOptions options)
    {
        var house = HouseData.Client;
        if (!(options.Timeout > TimeSpan.Zero && options.Timeout <= house.TimeoutMax))
        {
            throw new ClientConfigurationException(
                $"`Timeout` must be above 0 and at most {house.TimeoutMax.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
        }

        if (!(options.ConnectTimeout > TimeSpan.Zero && options.ConnectTimeout <= options.Timeout))
        {
            throw new ClientConfigurationException("`ConnectTimeout` must be above 0 and not above `Timeout`.");
        }

        if (options.MaxRetries < house.MaxRetriesMin || options.MaxRetries > house.MaxRetriesMax)
        {
            throw new ClientConfigurationException($"`MaxRetries` must be between {house.MaxRetriesMin} and {house.MaxRetriesMax}.");
        }

        if (options.AppInfo is not null && !AppInfoShape.IsMatch(options.AppInfo))
        {
            throw new ClientConfigurationException("`AppInfo` must look like `name/version`, with letters, digits and `._+-` only.");
        }

        _apiKey = Credentials.Check(options.ApiKey, CredentialKind.ApiKey);
        _metricsToken = Credentials.Check(options.MetricsToken, CredentialKind.MetricsToken);
        _logsToken = Credentials.Check(options.LogsToken, CredentialKind.LogsToken);
        _metricsTokenProvider = options.MetricsTokenProvider;

        ApiUrl = BaseUrl(options.ApiUrl, house.ApiUrl, "ApiUrl");
        IngestUrl = BaseUrl(options.IngestUrl, house.IngestUrl, "IngestUrl");
        Timeout = options.Timeout;
        ConnectTimeout = options.ConnectTimeout;
        MaxRetries = options.MaxRetries;
        Transport = options.Transport;
        LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        AppInfo = options.AppInfo;
        Time = options.TimeProvider ?? TimeProvider.System;
    }

    /// <summary>The REST API's base URL, with no trailing slash.</summary>
    internal string ApiUrl { get; }

    /// <summary>The ingest base URL, with no trailing slash.</summary>
    internal string IngestUrl { get; }

    /// <summary>Each attempt's timeout.</summary>
    internal TimeSpan Timeout { get; }

    /// <summary>The connect timeout.</summary>
    internal TimeSpan ConnectTimeout { get; }

    /// <summary>The retries after the first attempt.</summary>
    internal int MaxRetries { get; }

    /// <summary>The caller's handler, when one was given; never disposed by the client.</summary>
    internal HttpMessageHandler? Transport { get; }

    /// <summary>Where the SDK's own logs go.</summary>
    internal ILoggerFactory LoggerFactory { get; }

    /// <summary>The application's name and version, for the <c>User-Agent</c>.</summary>
    internal string? AppInfo { get; }

    /// <summary>The clock every wait and every reading of the time goes through, the attempt timeout excepted (D4, D6).</summary>
    internal TimeProvider Time { get; }

    /// <summary>Whether the client can send with a kind of credential (a metric token provider counts).</summary>
    internal bool Has(CredentialKind kind) => kind switch
    {
        CredentialKind.ApiKey => _apiKey is not null,
        CredentialKind.MetricsToken => _metricsToken is not null || _metricsTokenProvider is not null,
        _ => _logsToken is not null,
    };

    /// <summary>
    /// The credential a call needs, or <see cref="ClientConfigurationException"/> naming the option, its variable and the kind. The metric token
    /// provider is resolved only here, when sending, and its token kept 300 seconds once valid.
    /// </summary>
    internal async ValueTask<string> CredentialAsync(CredentialKind kind, CancellationToken cancellationToken)
    {
        var fixedValue = kind switch
        {
            CredentialKind.ApiKey => _apiKey,
            CredentialKind.MetricsToken => _metricsToken,
            _ => _logsToken,
        };
        if (fixedValue is not null)
        {
            return fixedValue.Reveal();
        }

        if (kind != CredentialKind.MetricsToken || _metricsTokenProvider is null)
        {
            throw Credentials.Missing(kind);
        }

        var now = Time.GetUtcNow();
        lock (_memoLock)
        {
            if (_memo is not null && now >= _memoAt && now - _memoAt <= TokenMemo)
            {
                return _memo.Reveal();
            }
        }

        var raw = await _metricsTokenProvider(cancellationToken).ConfigureAwait(false);
        var token = (raw ?? string.Empty).Trim(Credentials.Whitespace);
        if (token.Length == 0)
        {
            throw new ClientConfigurationException("The `MetricsTokenProvider` returned an empty token.");
        }

        if (!CredentialFormat.IsMetricsToken(token))
        {
            throw new ClientConfigurationException(
                $"The `MetricsTokenProvider` returned a value (`{CredentialFormat.Mask(token)}`) that is not a metric source token.");
        }

        lock (_memoLock)
        {
            _memo = new Secret(token);
            _memoAt = now;
        }

        return token;
    }

    /// <summary>Forgets the metric token the provider returned, after ingest refused it (D6).</summary>
    internal void ForgetMetricsToken()
    {
        lock (_memoLock)
        {
            _memo = null;
            _memoAt = default;
        }
    }

    /// <summary>The configuration with every credential masked: what <see cref="WatchTower15Client.ToString"/> shows.</summary>
    internal string Describe()
    {
        string metrics;
        if (_metricsToken is not null)
        {
            metrics = _metricsToken.ToString();
        }
        else if (_metricsTokenProvider is not null)
        {
            lock (_memoLock)
            {
                metrics = _memo is null ? "provider, unresolved" : _memo.ToString();
            }
        }
        else
        {
            metrics = "(none)";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "WatchTower15Client {{ ApiKey = {0}, MetricsToken = {1}, LogsToken = {2}, ApiUrl = {3}, IngestUrl = {4}, Timeout = {5} s, ConnectTimeout = {6} s, MaxRetries = {7}, AppInfo = {8} }}",
            _apiKey?.ToString() ?? "(none)",
            metrics,
            _logsToken?.ToString() ?? "(none)",
            ApiUrl,
            IngestUrl,
            Timeout.TotalSeconds,
            ConnectTimeout.TotalSeconds,
            MaxRetries,
            AppInfo ?? "(none)");
    }

    /// <summary>
    /// A base URL checked as PHP's <c>baseUrl()</c>: absolute, https or http for a loopback host (localhost, 127.0.0.1, [::1]), no user-info, query
    /// or fragment; a trailing slash dropped.
    /// </summary>
    internal static string BaseUrl(Uri? url, string fallback, string option)
    {
        if (url is null)
        {
            return fallback;
        }

        var text = url.OriginalString.Trim();
        if (!url.IsAbsoluteUri || string.IsNullOrEmpty(url.Host))
        {
            throw new ClientConfigurationException($"`{option}` is not a URL.");
        }

        var scheme = url.Scheme.ToLowerInvariant();
        var host = url.Host.ToLowerInvariant();
        var loopback = host is "localhost" or "127.0.0.1" or "[::1]" or "::1";
        if (scheme != "https" && !(scheme == "http" && loopback))
        {
            throw new ClientConfigurationException($"`{option}` must use https (http is accepted for localhost, 127.0.0.1 and [::1] only).");
        }

        if (url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || text.IndexOfAny(QueryOrFragment) >= 0)
        {
            throw new ClientConfigurationException($"`{option}` must not carry user-info, a query or a fragment.");
        }

        return text.TrimEnd('/');
    }
}
