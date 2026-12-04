using System.Globalization;

namespace WatchTower15.Internal;

/// <summary>
/// One call's bounds: its <see cref="RequestOptions"/> over the client's, checked before anything is sent (PHP's <c>RequestOptions</c>), each refusal a
/// <see cref="ClientConfigurationException"/> naming the option.
/// </summary>
internal sealed class CallSettings
{
    /// <summary>The longest wait a retry takes by default (SDK 02 D10).</summary>
    internal static readonly TimeSpan DefaultMaxRetryWait = TimeSpan.FromSeconds(60);

    private CallSettings(TimeSpan timeout, int maxRetries, TimeSpan maxRetryWait, string? idempotencyKey)
    {
        Timeout = timeout;
        MaxRetries = maxRetries;
        MaxRetryWait = maxRetryWait;
        IdempotencyKey = idempotencyKey;
    }

    /// <summary>The attempt timeout that applies.</summary>
    internal TimeSpan Timeout { get; }

    /// <summary>The retries that apply.</summary>
    internal int MaxRetries { get; }

    /// <summary>The longest wait a retry may take; a longer one is not taken and the failure is thrown at once.</summary>
    internal TimeSpan MaxRetryWait { get; }

    /// <summary>The caller's key, when given.</summary>
    internal string? IdempotencyKey { get; }

    /// <summary>
    /// The call's settings. <paramref name="takesKey"/> is false for a call that sends no <c>Idempotency-Key</c> (a read, a PATCH): a caller's key is
    /// refused there (D12).
    /// </summary>
    internal static CallSettings Resolve(ClientCore core, RequestOptions? options, bool takesKey)
    {
        var house = HouseData.Client;
        var timeout = options?.Timeout ?? core.Timeout;
        if (options?.Timeout is { } t && !(t > TimeSpan.Zero && t <= house.TimeoutMax))
        {
            throw new ClientConfigurationException(
                $"The request option `Timeout` must be above 0 and at most {house.TimeoutMax.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
        }

        var retries = options?.MaxRetries ?? core.MaxRetries;
        if (options?.MaxRetries is { } r && (r < house.MaxRetriesMin || r > house.MaxRetriesMax))
        {
            throw new ClientConfigurationException($"The request option `MaxRetries` must be between {house.MaxRetriesMin} and {house.MaxRetriesMax}.");
        }

        var maxWait = options?.MaxRetryWait ?? DefaultMaxRetryWait;
        if (maxWait < TimeSpan.Zero)
        {
            throw new ClientConfigurationException("The request option `MaxRetryWait` must not be negative.");
        }

        var key = options?.IdempotencyKey;
        if (key is not null)
        {
            if (!IsVisibleAscii(key, 255))
            {
                throw new ClientConfigurationException("The request option `IdempotencyKey` must be 1 to 255 visible ASCII characters.");
            }

            if (!takesKey)
            {
                throw new ClientConfigurationException("The request option `IdempotencyKey` is only taken by a write; this call does not send one.");
            }
        }

        return new CallSettings(timeout, retries, maxWait, key);
    }

    /// <summary>Whether <paramref name="text"/> is 1 to <paramref name="max"/> characters, each visible ASCII (<c>!</c> to <c>~</c>).</summary>
    internal static bool IsVisibleAscii(string text, int max)
    {
        if (text.Length < 1 || text.Length > max)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c < '!' || c > '~')
            {
                return false;
            }
        }

        return true;
    }
}
