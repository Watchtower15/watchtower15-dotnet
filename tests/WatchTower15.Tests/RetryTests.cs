using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using WatchTower15.Internal;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C11 (a retry's wait), C15-C20: retries by the policy on the client's clock, <c>Response&lt;T&gt;</c>, the SDK's own logs (D6, D11, D14).</summary>
public class RetryTests
{
    private static readonly byte[] WriteBody = Encoding.UTF8.GetBytes("{\"name\":\"x\"}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WatchTower15Client Client, RecordingHandler Handler, RecordingClock Clock, CapturingLoggerFactory Logs) Client(
        Func<RecordedRequest, int, Task<HttpResponseMessage>> answer, int maxRetries = 2)
    {
        var handler = new RecordingHandler(answer);
        var clock = new RecordingClock();
        var logs = new CapturingLoggerFactory();
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            MetricsToken = Keys.Metrics(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = handler,
            TimeProvider = clock,
            LoggerFactory = logs,
            MaxRetries = maxRetries,
        });
        client.Pipeline.RandomFraction = () => 0.5;
        return (client, handler, clock, logs);
    }

    private static Func<RecordedRequest, int, Task<HttpResponseMessage>> Answers(params Func<HttpResponseMessage>[] answers)
        => (_, n) => Task.FromResult(answers[Math.Min(n, answers.Length - 1)]());

    private static HttpResponseMessage Ok() => RecordingHandler.Json(200, "{\"data\":{\"uuid\":\"s-1\"}}");

    private static HttpResponseMessage Problem(int status, string code, params (string, string)[] headers)
        => RecordingHandler.Json(status, $"{{\"type\":\"x\",\"title\":\"t\",\"status\":{status},\"code\":\"{code}\",\"detail\":\"Problem.\",\"request_id\":\"req-{status}\"}}", headers);

    private static HttpResponseMessage Unsent() => throw new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused));

    private static PipelineRequest Read(WatchTower15Client client) =>
        new("public.servers.view", ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/servers/s-1", CredentialKind.ApiKey, RetryPolicy.Read);

    private static PipelineRequest Write(WatchTower15Client client, RetryPolicy policy, HttpMethod? method = null) =>
        new("public.tagGroups.create", ApiKind.V1, method ?? HttpMethod.Post, client.Core.ApiUrl + "/tag-groups", CredentialKind.ApiKey, policy)
        {
            Body = WriteBody,
            IdempotencyKey = policy == RetryPolicy.IdempotentWrite ? "key-1" : null,
        };

    private static PipelineRequest Push(WatchTower15Client client) =>
        new("ingest.metrics.push", ApiKind.Ingest, HttpMethod.Post, client.Core.IngestUrl + "/api/metric-sources/ingest", CredentialKind.MetricsToken, RetryPolicy.IdempotentWrite)
        {
            Body = WriteBody,
            IdempotencyKey = "wt15dotnet-key",
        };

    [Fact]
    public async Task C15AReadIsRetriedOnceAfterA502()
    {
        var (client, handler, clock, logs) = Client(Answers(() => Problem(502, "bad_gateway"), Ok));
        var info = await client.Pipeline.SendAsync(Read(client), null, Ct);
        Assert.Equal(200, info.Status);
        Assert.Equal(2, handler.Requests.Count);
        // Full jitter at the first retry: [0, 0.5 s), here half of it.
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(250) }, clock.Waits.ToArray());
        var retry = Assert.Single(logs.Records, r => r.Level == LogLevel.Information);
        Assert.StartsWith("WatchTower15", retry.Category, StringComparison.Ordinal);
        Assert.Contains("retry of public.servers.view (HTTP 502), attempt 1", retry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C15AReadIsNotRetriedOnA500()
    {
        var (client, handler, clock, _) = Client(Answers(() => Problem(500, "server_error"), Ok));
        var e = await Assert.ThrowsAsync<ServerException>(() => client.Pipeline.SendAsync(Read(client), null, Ct));
        Assert.Equal(500, e.Status);
        Assert.Single(handler.Requests);
        Assert.Empty(clock.Waits);
    }

    [Theory]
    [InlineData(0.001, 0.5)]
    [InlineData(0.0, 0.0)]
    public async Task C15AJitterUnderAMillisecondIsStillAWaitOnTheClock(double fraction, double expectedMs)
    {
        // The regression of 6 Dec 2026 (conformance RET-04 and ING-05, "0 wait(s) recorded, expected 1"): Task.Delay truncated a draw under 1 ms
        // to 0 and set no timer, so the retry waited on no clock.
        var (client, handler, clock, _) = Client(Answers(() => Problem(503, "unavailable"), Ok));
        client.Pipeline.RandomFraction = () => fraction;
        Assert.Equal(200, (await client.Pipeline.SendAsync(Read(client), null, Ct)).Status);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(expectedMs) }, clock.Waits.ToArray());
    }

    [Fact]
    public async Task C15ADelayAsyncSurfacesTheCallersCancellation()
    {
        var (client, _, _, _) = Client(Answers(Ok));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Pipeline.DelayAsync(TimeSpan.FromSeconds(1), cancelled.Token));
        Assert.Equal(cancelled.Token, e.CancellationToken);
        using var later = new CancellationTokenSource();
        var pending = client.Pipeline.DelayAsync(Timeout.InfiniteTimeSpan, later.Token);
        await later.CancelAsync();
        var e2 = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(later.Token, e2.CancellationToken);
    }

    [Fact]
    public async Task C15AReadIsRetriedAfterAConnectionFailureUpToMaxRetries()
    {
        var (client, handler, clock, _) = Client(Answers(Unsent, Unsent, Ok));
        Assert.Equal(200, (await client.Pipeline.SendAsync(Read(client), null, Ct)).Status);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500) }, clock.Waits.ToArray());
        var (failing, failingHandler, _, _) = Client(Answers(Unsent));
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => failing.Pipeline.SendAsync(Read(failing), null, Ct));
        Assert.False(e.WasSent);
        Assert.Equal(3, failingHandler.Requests.Count);
    }

    [Fact]
    public async Task C15AReadIsNotRetriedAfterATooLargeAnswer()
    {
        var (client, handler, _, _) = Client(Answers(() =>
        {
            var response = Ok();
            response.Content.Headers.ContentLength = 17L * 1024 * 1024;
            return response;
        }));
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => client.Pipeline.SendAsync(Read(client), null, Ct));
        Assert.True(e.IsResponseTooLarge);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task C15MaxRetriesPerCallAndZero()
    {
        var (client, handler, _, _) = Client(Answers(() => Problem(503, "unavailable")), maxRetries: 0);
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.Pipeline.SendAsync(Read(client), null, Ct));
        Assert.Single(handler.Requests);
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.Pipeline.SendAsync(Read(client), new RequestOptions { MaxRetries = 3 }, Ct));
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task C16AKeyedWriteIsSentThreeTimesWithTheSameBytesAndKey()
    {
        var (client, handler, _, _) = Client(Answers(() => Problem(503, "unavailable"), () => Problem(503, "unavailable"), Ok));
        Assert.Equal(200, (await client.Pipeline.SendAsync(Write(client, RetryPolicy.IdempotentWrite), null, Ct)).Status);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(WriteBody, r.Body);
            Assert.Equal("key-1", r.Header("Idempotency-Key"));
            Assert.Equal(HttpMethod.Post, r.Method);
        });
        // Any 5xx on a keyed write, a 500 too; never on a read (C15).
        var (other, otherHandler, _, _) = Client(Answers(() => Problem(500, "server_error"), Ok));
        await other.Pipeline.SendAsync(Write(other, RetryPolicy.IdempotentWrite), null, Ct);
        Assert.Equal(2, otherHandler.Requests.Count);
    }

    [Fact]
    public async Task C16ACallersKeyIsSentOnEveryAttempt()
    {
        var (client, handler, _, _) = Client(Answers(() => Problem(502, "bad_gateway"), Ok));
        var request = Write(client, RetryPolicy.IdempotentWrite);
        request.TakesCallerKey = true;
        await client.Pipeline.SendAsync(request, new RequestOptions { IdempotencyKey = "callers-key" }, Ct);
        Assert.All(handler.Requests, r => Assert.Equal("callers-key", r.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task C17AnUnkeyedPatchIsRetriedOnlyWhenNeverSent()
    {
        var (client, handler, _, _) = Client(Answers(Unsent, Ok));
        await client.Pipeline.SendAsync(Write(client, RetryPolicy.ConnectOnly, HttpMethod.Patch), null, Ct);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Null(r.Header("Idempotency-Key")));

        var (slow, slowHandler, _, _) = Client(async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), Ct);
            return Ok();
        });
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => slow.Pipeline.SendAsync(
            Write(slow, RetryPolicy.ConnectOnly, HttpMethod.Patch), new RequestOptions { Timeout = TimeSpan.FromMilliseconds(200) }, Ct));
        Assert.True(e.WasSent);
        Assert.Single(slowHandler.Requests);

        var (failing, failingHandler, _, _) = Client(Answers(() => Problem(503, "unavailable")));
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => failing.Pipeline.SendAsync(Write(failing, RetryPolicy.ConnectOnly, HttpMethod.Patch), null, Ct));
        Assert.Single(failingHandler.Requests);
    }

    [Fact]
    public async Task C18A429WaitsItsRetryAfterOnTheClientsClock()
    {
        var (client, handler, clock, _) = Client(Answers(() => Problem(429, "rate_limited", ("Retry-After", "2")), Ok));
        await client.Pipeline.SendAsync(Read(client), null, Ct);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, clock.Waits.ToArray());
    }

    [Fact]
    public async Task C18ARetryAfterAboveTheLongestWaitIsThrownAtOnce()
    {
        var (client, handler, clock, _) = Client(Answers(() => Problem(429, "rate_limited", ("Retry-After", "120")), Ok));
        var e = await Assert.ThrowsAsync<RateLimitException>(() => client.Pipeline.SendAsync(Read(client), null, Ct));
        Assert.Equal(TimeSpan.FromSeconds(120), e.RetryAfter);
        Assert.Single(handler.Requests);
        Assert.Empty(clock.Waits);
        // A per-call MaxRetryWait lowers the bound: Retry-After 3 over 2 s is thrown, 1 is waited.
        var (lower, lowerHandler, lowerClock, _) = Client(Answers(() => Problem(429, "rate_limited", ("Retry-After", "1")), Ok));
        await lower.Pipeline.SendAsync(Read(lower), new RequestOptions { MaxRetryWait = TimeSpan.FromSeconds(2) }, Ct);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, lowerClock.Waits.ToArray());
        Assert.Equal(2, lowerHandler.Requests.Count);
    }

    [Fact]
    public async Task C18AnIngest429WithoutRetryAfterWaitsSixtySeconds()
    {
        var (client, handler, clock, _) = Client(Answers(
            () => RecordingHandler.Json(429, "{\"status\":\"failure\",\"data\":{\"code\":\"rate_limited\"},\"message\":\"Slow down.\"}"),
            () => RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{}}")));
        await client.Pipeline.SendAsync(Push(client), null, Ct);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(60) }, clock.Waits.ToArray());
        Assert.All(handler.Requests, r => Assert.Equal("wt15dotnet-key", r.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task C18TheDailyLimitAndTheLogStopAreNeverRetried()
    {
        var (client, handler, _, _) = Client(Answers(() => Problem(429, "daily_limit_reached", ("Retry-After", "1")), Ok));
        await Assert.ThrowsAsync<DailyLimitException>(() => client.Pipeline.SendAsync(Read(client), null, Ct));
        Assert.Single(handler.Requests);
        var (logs, logsHandler, _, _) = Client(Answers(
            () => RecordingHandler.Json(429, "{\"status\":\"failure\",\"data\":{\"code\":\"log_volume_limit_reached\",\"resumes_at\":1798848000000},\"message\":\"Stop.\"}", ("Retry-After", "1")),
            () => RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{}}")));
        await Assert.ThrowsAsync<LogVolumeLimitException>(() => logs.Pipeline.SendAsync(Push(logs), null, Ct));
        Assert.Single(logsHandler.Requests);
    }

    [Fact]
    public async Task C11TheCallersCancellationDuringARetryWaitSurfacesUnchangedAndNothingMoreIsSent()
    {
        var handler = new RecordingHandler((_, _) => Problem(503, "unavailable"));
        var clock = new FakeTimeProvider();
        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), Transport = handler, TimeProvider = clock });
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sending = client.Pipeline.SendAsync(Read(client), null, caller.Token);
        while (handler.Requests.Count == 0)
        {
            await Task.Delay(10, Ct);
        }

        await caller.CancelAsync();
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.IsNotAssignableFrom<WatchTower15Exception>(e);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task C19AReplayedWritesInfoAndThePagesRateLimit()
    {
        var (client, _, _, _) = Client(Answers(() => RecordingHandler.Json(
            201,
            "{\"data\":{\"uuid\":\"g-1\"},\"request_id\":\"req-body\"}",
            ("Idempotent-Replayed", "true"),
            ("X-Request-Id", "req-header"),
            ("X-RateLimit-Limit", "60"),
            ("X-RateLimit-Remaining", "59"),
            ("X-RateLimit-Reset", "1798761630"))));
        var info = await client.Pipeline.SendAsync(Write(client, RetryPolicy.IdempotentWrite), null, Ct);
        Assert.True(info.Replayed);
        Assert.Equal(201, info.Status);
        Assert.Equal("req-body", info.RequestId);
        Assert.Equal("public.tagGroups.create", info.Operation);
        Assert.Equal(60, info.RateLimit!.Limit);
        Assert.Equal(59, info.RateLimit.Remaining);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_798_761_630), info.RateLimit.ResetAt);
        Assert.Equal("true", info.Headers["idempotent-replayed"][0]);
        Assert.Contains("g-1", Encoding.UTF8.GetString(info.Body.Span), StringComparison.Ordinal);

        var (plain, _, _, _) = Client(Answers(() => RecordingHandler.Json(200, "{\"data\":{}}", ("X-Request-Id", "req-header"))));
        var other = await plain.Pipeline.SendAsync(Read(plain), null, Ct);
        Assert.False(other.Replayed);
        Assert.Null(other.RateLimit);
        Assert.Equal("req-header", other.RequestId);
    }

    [Fact]
    public void C19ResponseOfTConvertsToItsValueAndFromValueBuildsOneForTests()
    {
        // A generated model built as a caller's test builds one (D22).
        var model = WatchTower15ModelFactory.ServersView(name: "web-1", uuid: "s-1");
        ServersView server = Response.FromValue(model);
        Assert.Same(model, server);
        var response = Response.FromValue(model);
        Assert.Equal(200, response.Info.Status);
        Assert.Same(model, response.Value);
        Assert.Same(model, response.ToValue());
        Assert.False(response.Info.Replayed);
        Assert.Empty(response.Info.Headers);
        var info = Response.FromValue("x").Info;
        Assert.Same(info, Response.FromValue(1, info).Info);
    }

    [Fact]
    public async Task C20DeprecationAndSunsetLogOneWarningPerOperation()
    {
        var operation = "public.deprecated." + Guid.NewGuid().ToString("N");
        var (client, handler, _, logs) = Client(Answers(() => RecordingHandler.Json(
            200,
            "{\"data\":{}}",
            ("Deprecation", "true"),
            ("Sunset", "Wed, 01 Dec 2027 00:00:00 GMT"),
            ("Link", "<https://docs.watchtower15.com/api/changes>; rel=\"deprecation\""))));
        for (var i = 0; i < 2; i++)
        {
            await client.Pipeline.SendAsync(
                new PipelineRequest(operation, ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/old", CredentialKind.ApiKey, RetryPolicy.Read), null, Ct);
        }

        Assert.Equal(2, handler.Requests.Count);
        var warning = Assert.Single(logs.Records, r => r.Level == LogLevel.Warning);
        Assert.StartsWith("WatchTower15", warning.Category, StringComparison.Ordinal);
        Assert.Contains(operation, warning.Message, StringComparison.Ordinal);
        Assert.Contains("Wed, 01 Dec 2027", warning.Message, StringComparison.Ordinal);
        Assert.Contains("rel=\"deprecation\"", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMetricTokenRefusedByIngestIsForgotten()
    {
        var calls = 0;
        var handler = new RecordingHandler((_, _) => RecordingHandler.Json(401, "{\"status\":\"failure\",\"data\":{\"code\":\"unauthorized\"},\"message\":\"No.\"}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            Transport = handler,
            MetricsTokenProvider = _ =>
            {
                calls++;
                return new ValueTask<string>(Keys.Metrics((char)('0' + calls)));
            },
        });
        await Assert.ThrowsAsync<ApiAuthenticationException>(() => client.Pipeline.SendAsync(Push(client), null, Ct));
        await Assert.ThrowsAsync<ApiAuthenticationException>(() => client.Pipeline.SendAsync(Push(client), null, Ct));
        Assert.Equal(2, calls);
        Assert.Equal("Bearer " + Keys.Metrics('2'), handler.Requests[1].Header("Authorization"));
    }
}
