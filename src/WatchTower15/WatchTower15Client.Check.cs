using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using WatchTower15.Ingest;
using WatchTower15.Internal;

namespace WatchTower15;

public partial class WatchTower15Client
{
    /// <summary>The logs token's note: log ingest has no read-only call (PHP's sentence).</summary>
    internal const string LogsTokenNote =
        "format valid; not checked remotely: log ingest has no read-only call, and a test push would store a line and mark the source as receiving";

    /// <summary>
    /// Checks the client's configuration against WatchTower15 (D23; PHP's <c>vendor/bin/watchtower15 test</c>): the API key through
    /// <c>MeAsync</c> (its name, scopes, organisation and expiry), the metric token through <c>Ingest.Metrics.ListAsync</c> (its metrics by status and
    /// the allowance used), the logs token by its format only, and the clock's skew against each answer's <c>Date</c>. A check that fails is in the
    /// report, never thrown. <see cref="CheckReport.ExitCode"/> is PHP's: 0 when every check passed, 1 when one failed, 2 when no credential is
    /// configured.
    /// </summary>
    /// <remarks>A .NET 10 file-based app runs it: <c>#:package WatchTower15@1.0.0</c>, then <c>WatchTower15Client.FromEnvironment()</c>.</remarks>
    /// <param name="cancellationToken">Cancels the checks; its cancellation surfaces unchanged.</param>
    /// <returns>What each check found.</returns>
    public virtual async Task<CheckReport> CheckAsync(CancellationToken cancellationToken = default)
    {
        var hasKey = Core.Has(CredentialKind.ApiKey);
        var hasMetrics = Core.Has(CredentialKind.MetricsToken);
        var hasLogs = Core.Has(CredentialKind.LogsToken);
        if (!hasKey && !hasMetrics && !hasLogs)
        {
            return new CheckReport(
                2,
                Array.Empty<CheckResult>(),
                "Nothing is configured. Set WT15_API_KEY, WT15_METRICS_TOKEN or WT15_LOGS_TOKEN (or the options ApiKey, MetricsToken and LogsToken).");
        }

        var checks = new List<CheckResult>();
        if (hasKey)
        {
            checks.Add(await RunCheckAsync("api_key", "API key", async () =>
            {
                var me = await MeAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var text = string.Format(
                    CultureInfo.InvariantCulture,
                    "key \"{0}\", scopes [{1}], organisation \"{2}\", expires {3}",
                    me.Value.Key.Name,
                    string.Join(", ", me.Value.Key.Scopes),
                    me.Value.Organisation.Name,
                    me.Value.Key.ExpiresAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                return (text, me.Info);
            }).ConfigureAwait(false));
        }

        if (hasMetrics)
        {
            checks.Add(await RunCheckAsync("metrics_token", "Metrics token", async () =>
            {
                var listing = await Ingest.Metrics.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var byStatus = listing.Metrics.GroupBy(m => m.Status, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => g.Count().ToString(CultureInfo.InvariantCulture) + " " + g.Key).ToArray();
                var text = string.Format(
                    CultureInfo.InvariantCulture,
                    "metrics: {0}; {1} of {2} used",
                    byStatus.Length == 0 ? "none" : string.Join(", ", byStatus),
                    listing.Limits?.Used?.ToString(CultureInfo.InvariantCulture) ?? "?",
                    listing.Limits?.MaxMetrics?.ToString(CultureInfo.InvariantCulture) ?? "?");
                return (text, listing.Info);
            }).ConfigureAwait(false));
        }

        if (hasLogs)
        {
            checks.Add(new CheckResult("logs_token", "Logs token", "not_checked_remotely", LogsTokenNote));
        }

        return CheckReport.Of(checks);
    }

    /// <summary>
    /// Checks that WatchTower15's two hosts answer, with no credential (D23; PHP's <c>test --reachability</c>): a client built from <c>WT15_API_URL</c>
    /// and <c>WT15_INGEST_URL</c> alone (no credential variable is read) makes two unauthenticated GETs, and a JSON 401 or 403 tells WatchTower15 from an
    /// edge or proxy answering in its place. <see cref="CheckReport.ExitCode"/> is 0 when both answered as WatchTower15, 1 when one did not, 2 when a URL
    /// variable is malformed.
    /// </summary>
    /// <param name="cancellationToken">Cancels the checks; its cancellation surfaces unchanged.</param>
    /// <returns>What each host answered.</returns>
    public static Task<CheckReport> CheckReachabilityAsync(CancellationToken cancellationToken = default)
    {
        var options = new WatchTower15ClientOptions();
        var api = Environment.GetEnvironmentVariable("WT15_API_URL");
        var ingest = Environment.GetEnvironmentVariable("WT15_INGEST_URL");
        try
        {
            options.ApiUrl = string.IsNullOrWhiteSpace(api) ? null : new Uri(api!.Trim(), UriKind.RelativeOrAbsolute);
            options.IngestUrl = string.IsNullOrWhiteSpace(ingest) ? null : new Uri(ingest!.Trim(), UriKind.RelativeOrAbsolute);
        }
        catch (UriFormatException e)
        {
            return Task.FromResult(new CheckReport(2, Array.Empty<CheckResult>(), "A URL variable is malformed: " + e.Message));
        }

        return CheckReachabilityAsync(options, cancellationToken);
    }

    /// <summary><see cref="CheckReachabilityAsync(CancellationToken)"/> on given options (their credentials never read).</summary>
    internal static async Task<CheckReport> CheckReachabilityAsync(WatchTower15ClientOptions options, CancellationToken cancellationToken)
    {
        WatchTower15Client client;
        try
        {
            client = new WatchTower15Client(new WatchTower15ClientOptions
            {
                ApiUrl = options.ApiUrl,
                IngestUrl = options.IngestUrl,
                Transport = options.Transport,
                TimeProvider = options.TimeProvider,
            });
        }
        catch (ClientConfigurationException e)
        {
            return new CheckReport(2, Array.Empty<CheckResult>(), "A URL variable is malformed: " + e.Message);
        }

        var targets = new[]
        {
            ("api", "API", client.Core.ApiUrl + "/me"),
            ("ingest", "Ingest", client.Core.IngestUrl + MetricsIngestClient.Path),
        };
        var checks = new List<CheckResult>();
        foreach (var (name, label, url) in targets)
        {
            var host = new Uri(url).Host;
            try
            {
                var answer = await client.Pipeline.ProbeAsync("check.reachability." + name, url, cancellationToken).ConfigureAwait(false);
                if ((answer.Status == 401 || answer.Status == 403) && IsJsonObject(answer.Body))
                {
                    checks.Add(new CheckResult(name, label, "ok", $"reached WatchTower15 ({host}, HTTP {answer.Status.ToString(CultureInfo.InvariantCulture)})"));
                    continue;
                }

                var type = Header(answer.Headers, "Content-Type") ?? "no content type";
                var ray = Header(answer.Headers, "CF-Ray") is { } r ? ", CF-Ray " + r : string.Empty;
                checks.Add(new CheckResult(
                    name,
                    label,
                    "proxy",
                    $"an edge or proxy answered ({host}, HTTP {answer.Status.ToString(CultureInfo.InvariantCulture)}, {type}{ray})"));
            }
            catch (ApiConnectionException e)
            {
                checks.Add(new CheckResult(name, label, "not_reached", $"not reached ({ReasonOf(e)}): {host}"));
            }
        }

        return CheckReport.Of(checks);
    }

    /// <summary>Why a connection failed, in PHP's words: <c>dns</c>, <c>connect</c>, <c>tls</c>, <c>timeout</c>, <c>too_large</c> or <c>other</c>.</summary>
    internal static string ReasonOf(ApiConnectionException e)
    {
        if (e.IsResponseTooLarge)
        {
            return "too_large";
        }

        for (Exception? inner = e.InnerException; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case OperationCanceledException:
                    return "timeout";
                case System.Security.Authentication.AuthenticationException:
                    return "tls";
                case SocketException socket when socket.SocketErrorCode is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData:
                    return "dns";
                case SocketException:
                    return "connect";
#if NET
                case HttpRequestException http when http.HttpRequestError == HttpRequestError.NameResolutionError:
                    return "dns";
                case HttpRequestException http when http.HttpRequestError == HttpRequestError.SecureConnectionError:
                    return "tls";
                case HttpRequestException http when http.HttpRequestError == HttpRequestError.ConnectionError:
                    return "connect";
#endif
            }
        }

        return "other";
    }

    private static string? Header(IReadOnlyDictionary<string, IReadOnlyList<string>> headers, string name)
        => headers.TryGetValue(name, out var values) && values.Count > 0 && values[0].Length > 0 ? values[0] : null;

    private static bool IsJsonObject(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>One check: its call's text and the clock's skew against the answer's <c>Date</c>, or what failed, by PHP's statuses.</summary>
    private async Task<CheckResult> RunCheckAsync(string name, string label, Func<Task<(string Text, ResponseInfo? Info)>> call)
    {
        try
        {
            var (text, info) = await call().ConfigureAwait(false);
            if (Skew(info) is { } skew)
            {
                text += "; clock skew " + skew.ToString(CultureInfo.InvariantCulture) + " s";
            }

            return new CheckResult(name, label, "ok", text);
        }
        catch (ApiConnectionException e)
        {
            return new CheckResult(name, label, "not_reached", $"not reached ({ReasonOf(e)}): {e.Message}");
        }
        catch (UnexpectedResponseException e)
        {
            var status = e.Status > 0 ? e.Status.ToString(CultureInfo.InvariantCulture) : "?";
            return new CheckResult(name, label, "proxy", $"an edge or proxy answered ({status}{(e.CfRay is null ? string.Empty : ", CF-Ray " + e.CfRay)})");
        }
        catch (ApiException e)
        {
            var status = e.Status > 0 ? e.Status.ToString(CultureInfo.InvariantCulture) : "?";
            return new CheckResult(
                name,
                label,
                "refused",
                $"refused by WatchTower15 ({status}){(e.ErrorCode is null ? string.Empty : " " + e.ErrorCode)}{(e.RequestId is null ? string.Empty : ", request " + e.RequestId)}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new CheckResult(name, label, "failed", "failed: " + e.GetType().Name);
        }
    }

    /// <summary>How far the client's clock is from the answer's <c>Date</c>, in whole seconds; null without one.</summary>
    private long? Skew(ResponseInfo? info)
    {
        if (info?.Headers is null)
        {
            return null;
        }

        foreach (var header in info.Headers)
        {
            if (string.Equals(header.Key, "Date", StringComparison.OrdinalIgnoreCase) && header.Value.Count > 0
                && DateTimeOffset.TryParse(header.Value[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                return (long)Math.Abs((Core.Time.GetUtcNow() - at).TotalSeconds);
            }
        }

        return null;
    }
}
