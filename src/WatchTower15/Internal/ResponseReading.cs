using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace WatchTower15.Internal;

/// <summary>An answer's facts as <see cref="ResponseInfo"/> (D14): status, headers, request id, replay, rate limit and the decoded body.</summary>
internal static class ResponseReading
{
    /// <summary>
    /// The facts of <paramref name="answer"/>: the request id from the body's <c>request_id</c>, else the <c>X-Request-Id</c> header; replayed when
    /// <c>Idempotent-Replayed</c> is <c>true</c>; the rate limit only when <c>X-RateLimit-Limit</c> is a number (PHP's <c>ResponseInfo::fromResponse</c>).
    /// </summary>
    internal static ResponseInfo Info(HttpAnswer answer, string operation)
    {
        RateLimitState? rateLimit = null;
        if (Number(answer.Header("X-RateLimit-Limit")) is { } limit)
        {
            var reset = Number(answer.Header("X-RateLimit-Reset"));
            rateLimit = new RateLimitState(limit, Number(answer.Header("X-RateLimit-Remaining")) ?? 0, reset is { } at ? DateTimeOffset.FromUnixTimeSeconds(at) : null);
        }

        var replayed = string.Equals(answer.Header("Idempotent-Replayed")?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        return new ResponseInfo(answer.Status, answer.Headers, BodyRequestId(answer.Body) ?? Blank(answer.Header("X-Request-Id")), operation, replayed, rateLimit, answer.Body);
    }

    private static string? BodyRequestId(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isRequestId = reader.ValueTextEquals("request_id"u8);
                reader.Read();
                if (isRequestId && reader.TokenType == JsonTokenType.String)
                {
                    return Blank(reader.GetString());
                }

                reader.Skip();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static long? Number(string? text)
        => long.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>A <c>Deprecation</c> or <c>Sunset</c> header logged at <c>Warning</c> once per operation per process (D6).</summary>
internal static class DeprecationNotices
{
    private static readonly ConcurrentDictionary<string, byte> Seen = new(StringComparer.Ordinal);

    private static readonly Action<ILogger, string, string, string, string, Exception?> Notice = LoggerMessage.Define<string, string, string, string>(
        LogLevel.Warning,
        new EventId(2, "Deprecation"),
        "WatchTower15 operation {Operation} is deprecated or has a sunset date (Deprecation: {Deprecation}; Sunset: {Sunset}; Link: {Link}).");

    /// <summary>Logs the operation's notice the first time an answer carries one.</summary>
    internal static void Check(string operation, HttpAnswer answer, ILogger logger)
    {
        var deprecation = answer.Header("Deprecation");
        var sunset = answer.Header("Sunset");
        if (string.IsNullOrEmpty(deprecation) && string.IsNullOrEmpty(sunset))
        {
            return;
        }

        if (!Seen.TryAdd(operation, 0))
        {
            return;
        }

        var links = answer.Headers.TryGetValue("Link", out var values)
            ? string.Join(", ", values.Where(l => Holds(l, "deprecation") || Holds(l, "sunset")))
            : string.Empty;
        Notice(logger, operation, deprecation ?? string.Empty, sunset ?? string.Empty, links, null);
    }

    private static bool Holds(string text, string word)
    {
#if NET
        return text.Contains(word, StringComparison.OrdinalIgnoreCase);
#else
        return text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
#endif
    }

    /// <summary>Forgets every operation seen, for tests.</summary>
    internal static void Reset() => Seen.Clear();
}
