using System.Globalization;
using System.Text;
using System.Text.Json;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C13 and C14: PHP's mapping table (tests/Unit/Exception/ErrorMappingTest.php, E1-E3), read from the IR's error map (D10).</summary>
public class ErrorMappingTests
{
    private static readonly string[] Required = { "required" };

    private static readonly string[] Reused = { "reused" };

    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000);

    /// <summary>PHP's <c>MockTransport::problem</c>: problem+json with the code, a detail and <c>req-&lt;code&gt;</c>.</summary>
    private static HttpAnswer Problem(int status, string code, string extra = "", params (string Name, string Value)[] headers)
    {
        var json = $"{{\"type\":\"https://docs.watchtower15.com/errors/{code}\",\"title\":\"{code}\",\"status\":{status},\"code\":\"{code}\",\"detail\":\"Detail text.\",\"request_id\":\"req-{code}\"{extra}}}";
        return Answer(status, json, headers.Append(("Content-Type", "application/problem+json")).Append(("X-Request-Id", "req-" + code)).ToArray());
    }

    /// <summary>PHP's <c>MockTransport::envelope</c>: ingest's house envelope.</summary>
    private static HttpAnswer Envelope(int status, string data, string errors = "")
    {
        var state = status is >= 200 and < 300 ? "success" : "failure";
        var json = $"{{\"status\":\"{state}\",\"status_code\":{status},\"data\":{data},\"request_id\":\"req-envelope\",\"timestamp\":1798761600000,\"message\":\"Detail text.\"{errors}}}";
        return Answer(status, json, ("Content-Type", "application/json"), ("X-Request-Id", "req-envelope"));
    }

    private static HttpAnswer Answer(int status, string body, params (string Name, string Value)[] headers)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers)
        {
            map[name] = new[] { value };
        }

        return new HttpAnswer(status, map, Encoding.UTF8.GetBytes(body));
    }

    public static TheoryData<string, int, string, Type> Table()
    {
        var rows = new TheoryData<string, int, string, Type>();
        foreach (var api in new[] { "v1", "ingest" })
        {
            rows.Add(api, 400, "bad_request", typeof(InvalidRequestException));
            rows.Add(api, 401, "unauthorized", typeof(ApiAuthenticationException));
            rows.Add(api, 402, "payment_required", typeof(PaymentRequiredException));
            rows.Add(api, 403, "forbidden", api == "v1" ? typeof(PermissionException) : typeof(ApiAuthenticationException));
            rows.Add(api, 404, "not_found", typeof(NotFoundException));
            rows.Add(api, 413, "too_large", typeof(PayloadTooLargeException));
            rows.Add(api, 422, "something_else", typeof(InvalidRequestException));
            rows.Add(api, 429, "rate_limited", typeof(RateLimitException));
            rows.Add(api, 500, "server_error", typeof(ServerException));
            rows.Add(api, 502, "bad_gateway", typeof(ServerException));
            rows.Add(api, 503, "unavailable", typeof(ServiceUnavailableException));
            rows.Add(api, 409, "conflict", typeof(ApiException));
            rows.Add(api, 418, "teapot", typeof(ApiException));
        }

        rows.Add("v1", 402, "invoice_overdue", typeof(PaymentRequiredException));
        rows.Add("v1", 422, "limit_reached", typeof(LimitReachedException));
        rows.Add("v1", 422, "held_limit_reached", typeof(LimitReachedException));
        rows.Add("ingest", 422, "limit_reached", typeof(InvalidRequestException));
        rows.Add("v1", 429, "daily_limit_reached", typeof(DailyLimitException));
        rows.Add("ingest", 429, "log_volume_limit_reached", typeof(LogVolumeLimitException));
        return rows;
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void C13TheMappingTable(string api, int status, string code, Type expected)
    {
        var answer = api == "v1"
            ? Problem(status, code, ",\"errors\":{\"name\":[\"required\"]},\"limit\":5,\"used\":5")
            : Envelope(status, $"{{\"code\":\"{code}\",\"resumes_at\":1798848000000}}", ",\"errors\":{\"name\":[\"required\"]}");
        var e = ErrorMapper.Map(api == "v1" ? ApiKind.V1 : ApiKind.Ingest, "some.operation", answer, Now);
        Assert.IsType(expected, e);
        Assert.IsAssignableFrom<WatchTower15Exception>(e);
        Assert.Equal(status, e.Status);
        Assert.Equal(code, e.ErrorCode);
        Assert.Equal("Detail text.", e.Detail);
        Assert.Equal(api == "v1" ? "req-" + code : "req-envelope", e.RequestId);
        Assert.Equal("some.operation", e.Operation);
        Assert.NotNull(e.Problem);
        Assert.NotNull(e.Headers);
        Assert.Equal(
            $"WatchTower15 API: Detail text. (HTTP {status.ToString(CultureInfo.InvariantCulture)}, {code}, request {(api == "v1" ? "req-" + code : "req-envelope")})",
            e.Message);
        switch (e)
        {
            case InvalidRequestException invalid:
                Assert.Equal(Required, invalid.Errors["name"]);
                break;
            case LimitReachedException limit:
                Assert.Equal(5, limit.Limit);
                Assert.Equal(5, limit.Used);
                break;
            case LogVolumeLimitException stop:
                Assert.Equal(DateTimeOffset.Parse("2027-01-02T00:00:00Z", CultureInfo.InvariantCulture), stop.ResumesAt);
                Assert.IsAssignableFrom<RateLimitException>(stop);
                break;
            case DailyLimitException daily:
                Assert.IsAssignableFrom<RateLimitException>(daily);
                break;
        }
    }

    [Fact]
    public void C13TheHierarchyHasOneBaseAndPhpsTwoRenames()
    {
        foreach (var type in new[]
        {
            typeof(ApiException), typeof(ClientConfigurationException), typeof(InvalidPayloadException), typeof(UnexpectedResponseException),
            typeof(ApiConnectionException), typeof(WaiterTimeoutException), typeof(ApiAuthenticationException), typeof(ServerException),
        })
        {
            Assert.True(typeof(WatchTower15Exception).IsAssignableFrom(type), type.Name);
        }

        Assert.True(typeof(ApiException).IsAssignableFrom(typeof(ApiConnectionException)));
        Assert.False(typeof(ApiException).IsAssignableFrom(typeof(ClientConfigurationException)));
        Assert.False(typeof(ApiException).IsAssignableFrom(typeof(InvalidPayloadException)));
        Assert.Equal(-1, new InvalidPayloadException("x").Index);
        Assert.Null(typeof(WatchTower15Client).Assembly.GetType("WatchTower15.AuthenticationException"));
        Assert.Null(typeof(WatchTower15Client).Assembly.GetType("WatchTower15.ConfigurationException"));
    }

    [Fact]
    public void C13AnIdempotencyKeyReusedOnIngestIsInvalidWithItsErrors()
    {
        var e = ErrorMapper.Map(ApiKind.Ingest, "ingest.logs.push", Envelope(422, "{\"code\":\"idempotency_key_reused\"}", ",\"errors\":{\"Idempotency-Key\":[\"reused\"]}"), Now);
        var invalid = Assert.IsType<InvalidRequestException>(e);
        Assert.Equal("idempotency_key_reused", invalid.ErrorCode);
        Assert.Equal(Reused, invalid.Errors["Idempotency-Key"]);
    }

    [Fact]
    public void C13AnswersNotFromWatchTower15AreUnexpected()
    {
        var html = Assert.IsType<UnexpectedResponseException>(
            ErrorMapper.Map(ApiKind.V1, "op", Answer(403, "<html>blocked</html>", ("Content-Type", "text/html"), ("CF-Ray", "abc-LHR")), Now));
        Assert.Equal("abc-LHR", html.CfRay);
        Assert.Equal("text/html", html.ContentType);
        Assert.Equal(403, html.Status);
        Assert.Contains("CF-Ray abc-LHR", html.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("blocked", html.Message, StringComparison.Ordinal);
        Assert.IsType<UnexpectedResponseException>(ErrorMapper.Map(ApiKind.V1, "op", Answer(200, string.Empty), Now));
        Assert.IsType<UnexpectedResponseException>(ErrorMapper.Map(ApiKind.V1, "op", Answer(500, "{\"oops\":true}", ("Content-Type", "application/json")), Now));
        var redirect = Assert.IsType<UnexpectedResponseException>(
            ErrorMapper.Map(ApiKind.Ingest, "op", Answer(302, string.Empty, ("Location", "https://elsewhere.example/x?token=secret")), Now));
        Assert.Contains("elsewhere.example", redirect.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("token=secret", redirect.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("/x", redirect.Message, StringComparison.Ordinal);
        Assert.Equal(302, redirect.Status);
    }

    [Fact]
    public void C13ATwoHundredWithoutTheSuccessShapeIsNotASuccess()
    {
        Assert.False(ErrorMapper.IsSuccess(ApiKind.V1, Answer(200, "{\"hello\":1}")));
        Assert.False(ErrorMapper.IsSuccess(ApiKind.Ingest, Answer(200, "{\"status\":\"failure\"}")));
        Assert.False(ErrorMapper.IsSuccess(ApiKind.V1, Answer(200, "[]")));
        Assert.False(ErrorMapper.IsSuccess(ApiKind.V1, Answer(404, "{\"data\":{}}")));
        Assert.True(ErrorMapper.IsSuccess(ApiKind.V1, Answer(200, "{\"data\":{}}")));
        Assert.True(ErrorMapper.IsSuccess(ApiKind.Ingest, Envelope(200, "{}")));
    }

    [Fact]
    public void C14TheRequestIdComesFromTheBodyElseFromTheHeader()
    {
        const string body = "{\"type\":\"x\",\"title\":\"t\",\"status\":429,\"code\":\"rate_limited\",\"detail\":\"slow\"}";
        var fromHeader = ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body, ("Content-Type", "application/problem+json"), ("X-Request-Id", "hdr-1")), Now);
        Assert.Equal("hdr-1", fromHeader.RequestId);
        var fromBody = ErrorMapper.Map(ApiKind.V1, "op", Problem(404, "not_found"), Now);
        Assert.Equal("req-not_found", fromBody.RequestId);
        var envelope = ErrorMapper.Map(ApiKind.Ingest, "op", Envelope(401, "{\"code\":\"unauthorized\"}"), Now);
        Assert.Equal("req-envelope", envelope.RequestId);
        Assert.Equal("unauthorized", envelope.ErrorCode);
    }

    [Fact]
    public void C14RetryAfterAsSecondsAndAsADate()
    {
        const string body = "{\"type\":\"x\",\"title\":\"t\",\"status\":429,\"code\":\"rate_limited\",\"detail\":\"slow\"}";
        var delta = ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body, ("Content-Type", "application/problem+json"), ("Retry-After", "7")), Now);
        Assert.Equal(TimeSpan.FromSeconds(7), delta.RetryAfter);
        var date = Now.AddSeconds(120).ToString("r", CultureInfo.InvariantCulture);
        var at = ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body, ("Content-Type", "application/problem+json"), ("Retry-After", date)), Now);
        Assert.Equal(TimeSpan.FromSeconds(120), at.RetryAfter);
        var past = Now.AddSeconds(-5).ToString("r", CultureInfo.InvariantCulture);
        Assert.Equal(TimeSpan.Zero, ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body, ("Retry-After", past)), Now).RetryAfter);
        Assert.Null(ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body, ("Retry-After", "soon")), Now).RetryAfter);
        Assert.Null(ErrorMapper.Map(ApiKind.V1, "op", Answer(429, body), Now).RetryAfter);
    }

    [Fact]
    public void C14TheProblemIsKeptAsReceivedAndNoCredentialOrHeaderValueIsInTheMessage()
    {
        var e = ErrorMapper.Map(ApiKind.V1, "op", Problem(403, "forbidden", ",\"extra\":{\"n\":1}", ("X-Secret", "wt15ak_" + new string('a', 20))), Now);
        Assert.Equal(1, e.Problem!.Value.GetProperty("extra").GetProperty("n").GetInt32());
        Assert.Equal(JsonValueKind.Object, e.Problem.Value.ValueKind);
        Assert.DoesNotContain("wt15ak_", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("wt15ak_", e.ToString(), StringComparison.Ordinal);
    }
}
