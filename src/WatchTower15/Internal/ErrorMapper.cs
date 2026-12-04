using System.Globalization;
using System.Text.Json;

namespace WatchTower15.Internal;

/// <summary>
/// Turns an answer that is not a success into the SDK's exception (D10): both error shapes (problem+json and ingest's envelope) read, the kind
/// taken from the IR's <c>error_map</c> (<see cref="House.ErrorMapJson"/>): the row of the status and code, else of the status, else of its class.
/// </summary>
internal static class ErrorMapper
{
    private static readonly Lazy<Table> LazyTable = new(ReadTable);

    /// <summary>Whether a 2xx answer has its API's success shape: an object with <c>data</c> on the REST API, <c>status: success</c> on ingest.</summary>
    internal static bool IsSuccess(ApiKind api, HttpAnswer answer)
    {
        if (answer.Status < 200 || answer.Status > 299)
        {
            return false;
        }

        using var body = ParseObject(answer.Body);
        if (body is null)
        {
            return false;
        }

        var root = body.RootElement;
        return api == ApiKind.Ingest
            ? root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "success"
            : root.TryGetProperty("data", out _);
    }

    /// <summary>The error code of an answer's body (<c>code</c>, else <c>data.code</c>), without building an exception: for retry decisions.</summary>
    internal static string? CodeOf(HttpAnswer answer)
    {
        using var body = ParseObject(answer.Body);
        return body is null ? null : CodeFrom(body.RootElement);
    }

    /// <summary>The wait an answer's <c>Retry-After</c> asks for, as seconds or as an HTTP date against <paramref name="now"/>; null when absent or unreadable.</summary>
    internal static TimeSpan? RetryAfter(HttpAnswer answer, DateTimeOffset now)
    {
        var value = answer.Header("Retry-After")?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value!.All(c => c >= '0' && c <= '9'))
        {
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? TimeSpan.FromSeconds(seconds) : null;
        }

        if (DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            || DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at))
        {
            var wait = at - now;
            return wait > TimeSpan.Zero ? TimeSpan.FromSeconds(Math.Ceiling(wait.TotalSeconds)) : TimeSpan.Zero;
        }

        return null;
    }

    /// <summary>The exception for an answer that is not a success, by the error map; its message carries no header value and no body.</summary>
    internal static ApiException Map(ApiKind api, string operation, HttpAnswer answer, DateTimeOffset now)
    {
        var contentType = answer.Header("Content-Type");
        var cfRay = answer.Header("CF-Ray");
        var headerRequestId = Blank(answer.Header("X-Request-Id"));
        var retryAfter = RetryAfter(answer, now);
        var status = answer.Status;

        if (status >= 300 && status <= 399)
        {
            var host = Uri.TryCreate(answer.Header("Location") ?? string.Empty, UriKind.Absolute, out var location) ? location.Host : null;
            var to = string.IsNullOrEmpty(host) ? string.Empty : ", to " + host;
            return Fill(
                new UnexpectedResponseException(string.Format(CultureInfo.InvariantCulture, "WatchTower15 API: redirect not followed (HTTP {0}{1}).", status, to))
                {
                    CfRay = Blank(cfRay),
                    ContentType = Blank(contentType),
                },
                operation, answer, retryAfter);
        }

        using var body = ParseObject(answer.Body);
        var mediaType = contentType?.Split(';')[0].Trim();
        var isProblem = body is not null && (string.Equals(mediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase)
            || (body.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                && body.RootElement.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number));
        var isEnvelope = body is not null && body.RootElement.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && st.GetString() == "failure";
        if (body is null || (!isProblem && !isEnvelope))
        {
            var parts = "HTTP " + status.ToString(CultureInfo.InvariantCulture)
                + (string.IsNullOrEmpty(mediaType) ? string.Empty : ", " + mediaType)
                + (string.IsNullOrEmpty(cfRay) ? string.Empty : ", CF-Ray " + cfRay);
            var unexpected = new UnexpectedResponseException("WatchTower15 API: an edge or proxy answered, not WatchTower15 (" + parts + ").")
            {
                CfRay = Blank(cfRay),
                ContentType = Blank(contentType),
                RequestId = headerRequestId,
            };
            return Fill(unexpected, operation, answer, retryAfter);
        }

        var root = body.RootElement;
        var code = CodeFrom(root);
        var detail = StringOf(root, "detail") ?? StringOf(root, "message");
        var requestId = Blank(StringOf(root, "request_id")) ?? headerRequestId;
        var message = "WatchTower15 API: " + (detail ?? "the request failed") + " (HTTP " + status.ToString(CultureInfo.InvariantCulture)
            + (code is null ? string.Empty : ", " + code) + (requestId is null ? string.Empty : ", request " + requestId) + ")";

        var exception = Create(KindFor(api, status, code), message, root);
        exception.ErrorCode = code;
        exception.Detail = detail;
        exception.RequestId = requestId;
        exception.Problem = root.Clone();
        return Fill(exception, operation, answer, retryAfter);
    }

    /// <summary>The error map's kind for an answer: the row of the status and code, else of the status, else of its class.</summary>
    internal static string KindFor(ApiKind api, int status, string? code)
    {
        var table = LazyTable.Value;
        var key = (api == ApiKind.Ingest ? "ingest" : "v1") + "|";
        var statusText = status.ToString(CultureInfo.InvariantCulture);
        if (code is not null && table.ByCode.TryGetValue(key + statusText + "|" + code, out var byCode))
        {
            return byCode;
        }

        if (table.ByStatus.TryGetValue(key + statusText, out var byStatus))
        {
            return byStatus;
        }

        var group = status switch
        {
            >= 300 and <= 399 => "3xx",
            >= 500 => "other_5xx",
            >= 400 => "other_4xx",
            _ => "not_json",
        };
        return table.ByStatus.TryGetValue(key + group, out var byGroup) ? byGroup : "unexpected_response";
    }

    private static ApiException Create(string kind, string message, JsonElement problem)
    {
        switch (kind)
        {
            case "invalid_request":
                return new InvalidRequestException(message) { Errors = ErrorsOf(problem) };
            case "authentication":
                return new ApiAuthenticationException(message);
            case "payment_required":
                return new PaymentRequiredException(message);
            case "permission":
                return new PermissionException(message);
            case "not_found":
                return new NotFoundException(message);
            case "payload_too_large":
                return new PayloadTooLargeException(message);
            case "limit_reached":
                return new LimitReachedException(message) { Limit = LongOf(problem, "limit"), Used = LongOf(problem, "used") };
            case "daily_limit":
                return new DailyLimitException(message);
            case "log_volume_limit":
                var resumes = problem.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? LongOf(data, "resumes_at") : null;
                return new LogVolumeLimitException(message) { ResumesAt = resumes is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null };
            case "rate_limit":
                return new RateLimitException(message);
            case "service_unavailable":
                return new ServiceUnavailableException(message);
            case "server":
                return new ServerException(message);
            case "unexpected_response":
                return new UnexpectedResponseException(message);
            default:
                return new ApiException(message);
        }
    }

    private static ApiException Fill(ApiException exception, string operation, HttpAnswer answer, TimeSpan? retryAfter)
    {
        exception.Status = answer.Status;
        exception.Operation = operation;
        exception.Headers = answer.Headers;
        exception.RetryAfter = retryAfter;
        return exception;
    }

    private static Dictionary<string, IReadOnlyList<string>> ErrorsOf(JsonElement problem)
    {
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (!problem.TryGetProperty("errors", out var all) || all.ValueKind != JsonValueKind.Object)
        {
            return errors;
        }

        foreach (var field in all.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.String)
            {
                errors[field.Name] = new[] { field.Value.GetString()! };
            }
            else if (field.Value.ValueKind == JsonValueKind.Array)
            {
                errors[field.Name] = field.Value.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString()!).ToArray();
            }
        }

        return errors;
    }

    private static string? CodeFrom(JsonElement root)
    {
        if (StringOf(root, "code") is { } code)
        {
            return code;
        }

        return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? StringOf(data, "code") : null;
    }

    private static string? StringOf(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? LongOf(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var text) ? text : null;
    }

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>The body as a JSON object; null when it is empty, not JSON, or not an object.</summary>
    private static JsonDocument? ParseObject(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Table ReadTable()
    {
        using var document = JsonDocument.Parse(House.ErrorMapJson);
        var table = new Table();
        foreach (var row in document.RootElement.GetProperty("rows").EnumerateArray())
        {
            var api = row.GetProperty("api").GetString();
            var statusElement = row.GetProperty("status");
            var status = statusElement.ValueKind == JsonValueKind.Number
                ? statusElement.GetInt32().ToString(CultureInfo.InvariantCulture)
                : statusElement.GetString();
            var kind = row.GetProperty("kind").GetString()!;
            var code = row.GetProperty("code");
            if (code.ValueKind == JsonValueKind.String)
            {
                table.ByCode[api + "|" + status + "|" + code.GetString()] = kind;
            }
            else
            {
                table.ByStatus[api + "|" + status] = kind;
            }
        }

        return table;
    }

    private sealed class Table
    {
        internal Dictionary<string, string> ByStatus { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, string> ByCode { get; } = new(StringComparer.Ordinal);
    }
}
