using System.Diagnostics;

namespace WatchTower15.Internal;

/// <summary>The three credentials, by the slot that holds them.</summary>
internal enum CredentialKind
{
    /// <summary>The API key, for the REST API.</summary>
    ApiKey,

    /// <summary>The metric source token, for metric ingest.</summary>
    MetricsToken,

    /// <summary>The log source token, for log ingest.</summary>
    LogsToken,
}

/// <summary>A credential's text, held so that nothing prints it: <see cref="ToString"/> and the debugger show the masked form only (D6).</summary>
[DebuggerDisplay("{ToString(),nq}")]
internal sealed class Secret
{
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly string _value;

    internal Secret(string value)
    {
        _value = value;
    }

    /// <summary>The credential itself: read only where a request's header is written or a hash is taken.</summary>
    internal string Reveal() => _value;

    /// <summary>The masked form: the prefix, <c>…</c> and four characters.</summary>
    /// <returns>The masked form.</returns>
    public override string ToString() => CredentialFormat.Mask(_value);
}

/// <summary>The credential checks and messages, PHP's (<c>Client.php</c>, <c>Requirement.php</c>) with the .NET option names.</summary>
internal static class Credentials
{
    /// <summary>The whitespace PHP trims from a credential: space, tab, LF, CR, NUL and vertical tab.</summary>
    internal static readonly char[] Whitespace = { ' ', '\t', '\n', '\r', '\0', '\v' };

    /// <summary>The option a kind of credential is given in.</summary>
    internal static string Option(CredentialKind kind) => kind switch
    {
        CredentialKind.ApiKey => "ApiKey",
        CredentialKind.MetricsToken => "MetricsToken",
        _ => "LogsToken",
    };

    /// <summary>The environment variable <see cref="WatchTower15Client.FromEnvironment"/> reads a kind of credential from.</summary>
    internal static string Variable(CredentialKind kind) => kind switch
    {
        CredentialKind.ApiKey => "WT15_API_KEY",
        CredentialKind.MetricsToken => "WT15_METRICS_TOKEN",
        _ => "WT15_LOGS_TOKEN",
    };

    /// <summary>The kind's name on the wire of every SDK's messages (<c>api_key</c>).</summary>
    internal static string WireName(CredentialKind kind) => kind switch
    {
        CredentialKind.ApiKey => "api_key",
        CredentialKind.MetricsToken => "metrics_token",
        _ => "logs_token",
    };

    /// <summary>
    /// A credential trimmed and checked against the slot it was given in; null when absent or empty. A value of another kind's shape is refused
    /// naming what it is and where it belongs; any other malformed value naming its slot's shape. Every message masked.
    /// </summary>
    internal static Secret? Check(string? value, CredentialKind kind)
    {
        if (value is null)
        {
            return null;
        }

        value = value.Trim(Whitespace);
        if (value.Length == 0)
        {
            return null;
        }

        var valid = kind switch
        {
            CredentialKind.ApiKey => CredentialFormat.IsApiKey(value),
            CredentialKind.MetricsToken => CredentialFormat.IsMetricsToken(value),
            _ => CredentialFormat.IsLogsToken(value),
        };
        if (valid)
        {
            return new Secret(value);
        }

        var actual = CredentialFormat.KindOf(value);
        if (actual is { } other && other != kind)
        {
            throw new ClientConfigurationException(
                $"This is {CredentialFormat.Describe(value)}: pass it as `{Option(other)}` ({Variable(other)}), not `{Option(kind)}`.");
        }

        var shape = kind switch
        {
            CredentialKind.ApiKey => "an API key: `wt15ak_`, 64 lower-case hex characters and a 6-character checksum",
            CredentialKind.MetricsToken => "a metric source token: `wt15ms_` and 64 lower-case hex characters",
            _ => "a log source token: `wt15ls_` and 64 lower-case hex characters",
        };
        throw new ClientConfigurationException($"`{Option(kind)}` (`{CredentialFormat.Mask(value)}`) is not the shape of {shape}; check it was pasted whole.");
    }

    /// <summary>The refusal of a call that needs a credential the client was not given, naming the option, its variable and the kind.</summary>
    internal static ClientConfigurationException Missing(CredentialKind kind)
    {
        var alternative = kind == CredentialKind.MetricsToken ? " (or `MetricsTokenProvider`)" : string.Empty;
        return new ClientConfigurationException(
            $"This call needs `{Option(kind)}` ({WireName(kind)}), which is not configured: set WatchTower15ClientOptions.{Option(kind)}{alternative} or the {Variable(kind)} environment variable.");
    }
}
