using WatchTower15.Internal;

namespace WatchTower15;

/// <summary>
/// The shapes of the three credentials, checked locally so a wrong or truncated one never reaches a host. The SDK holds its own copies of the
/// prefixes: the backend mints them, and a change to a minted shape ships an SDK release first.
/// </summary>
public static class CredentialFormat
{
    internal const string ApiKeyPrefix = "wt15ak_";

    internal const string MetricsTokenPrefix = "wt15ms_";

    internal const string LogsTokenPrefix = "wt15ls_";

    private const string Base62 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Whether <paramref name="value"/> has the shape of an API key: <c>wt15ak_</c>, 64 lower-case hex characters and a 6-character checksum.</summary>
    /// <param name="value">The value to check, untrimmed.</param>
    /// <returns>True for an API key's shape, its checksum included.</returns>
    public static bool IsApiKey(string? value)
    {
        if (value is null || value.Length != 77 || !value.StartsWith(ApiKeyPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var body = value.Substring(7, 64);
        return IsLowerHex(body) && string.Equals(Checksum(body), value.Substring(71), StringComparison.Ordinal);
    }

    /// <summary>Whether <paramref name="value"/> has the shape of a metric source token: <c>wt15ms_</c> and 64 lower-case hex characters.</summary>
    /// <param name="value">The value to check, untrimmed.</param>
    /// <returns>True for a metric source token's shape.</returns>
    public static bool IsMetricsToken(string? value) => IsToken(value, MetricsTokenPrefix);

    /// <summary>Whether <paramref name="value"/> has the shape of a log source token: <c>wt15ls_</c> and 64 lower-case hex characters.</summary>
    /// <param name="value">The value to check, untrimmed.</param>
    /// <returns>True for a log source token's shape.</returns>
    public static bool IsLogsToken(string? value) => IsToken(value, LogsTokenPrefix);

    /// <summary>What a value is, by its prefix alone; null when it has none of the three.</summary>
    internal static CredentialKind? KindOf(string value)
    {
        if (value.StartsWith(ApiKeyPrefix, StringComparison.Ordinal))
        {
            return CredentialKind.ApiKey;
        }

        if (value.StartsWith(MetricsTokenPrefix, StringComparison.Ordinal))
        {
            return CredentialKind.MetricsToken;
        }

        return value.StartsWith(LogsTokenPrefix, StringComparison.Ordinal) ? CredentialKind.LogsToken : null;
    }

    /// <summary>
    /// A masked form: the prefix, <c>…</c> and four characters (an API key's are the four before its checksum). A value with no known prefix shows
    /// nothing of itself.
    /// </summary>
    internal static string Mask(string value)
    {
        var kind = KindOf(value);
        if (kind is null)
        {
            return "…";
        }

        string prefix;
        string tail;
        if (kind == CredentialKind.ApiKey)
        {
            prefix = ApiKeyPrefix;
            tail = value.Length >= 17 ? value.Substring(value.Length - 10, 4) : string.Empty;
        }
        else
        {
            prefix = kind == CredentialKind.MetricsToken ? MetricsTokenPrefix : LogsTokenPrefix;
            tail = value.Length >= 11 ? value.Substring(value.Length - 4) : string.Empty;
        }

        return prefix + "…" + tail;
    }

    /// <summary>A phrase naming what a value is, for a value given in the wrong slot.</summary>
    internal static string Describe(string value) => KindOf(value) switch
    {
        CredentialKind.ApiKey => "an API key (`" + Mask(value) + "`)",
        CredentialKind.MetricsToken => "a metric source token (`" + Mask(value) + "`)",
        CredentialKind.LogsToken => "a log source token (`" + Mask(value) + "`)",
        _ => "an unrecognised value (`…`)",
    };

    /// <summary>The base62 of the IEEE CRC-32 of an API key's body, left-padded with zeros to six characters.</summary>
    internal static string Checksum(string body)
    {
        var bytes = new byte[body.Length];
        for (var i = 0; i < body.Length; i++)
        {
            bytes[i] = (byte)body[i];
        }

        var n = Crc32.Compute(bytes);
        var encoded = new System.Text.StringBuilder();
        while (n > 0)
        {
            encoded.Insert(0, Base62[(int)(n % 62)]);
            n /= 62;
        }

        return encoded.ToString().PadLeft(6, '0');
    }

    private static bool IsToken(string? value, string prefix)
        => value is not null && value.Length == 71 && value.StartsWith(prefix, StringComparison.Ordinal) && IsLowerHex(value.Substring(7));

    private static bool IsLowerHex(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
