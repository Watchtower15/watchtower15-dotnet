using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.3 G7, G8, G12: the hand-written calls beside the generated surface, <c>RequestAsync</c> and the scan waiter (D15).</summary>
public class ByHandTests
{
    private const string Uuid = "0e8f4c2a-5b1d-4f3e-9a7c-2d6b8e1f0a39";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WatchTower15Client Client, RecordingHandler Handler, RecordingClock Clock) Client(Func<RecordedRequest, int, HttpResponseMessage> answer)
    {
        var handler = new RecordingHandler(answer);
        var clock = new RecordingClock();
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            Transport = handler,
            TimeProvider = clock,
        });
        client.Pipeline.RandomFraction = () => 0;
        return (client, handler, clock);
    }

    private static HttpResponseMessage Unavailable()
        => RecordingHandler.Json(503, "{\"type\":\"x\",\"title\":\"t\",\"status\":503,\"code\":\"service_unavailable\",\"detail\":\"Down.\"}");

    private static bool IsUuidV4(string? text) => text is { Length: 36 } && Guid.TryParseExact(text, "D", out _) && text[14] == '4';

    public static TheoryData<string> RefusedPaths() => new()
    {
        "servers",
        "https://evil.test/servers",
        "/servers/../me",
        "/servers?x=1",
        "/servers#top",
        "/servers/%2E%2E/me",
        "/servers/%2fx",
        "/servers/\u0001",
        "/servers/\u007f",
        string.Empty,
    };

    [Theory]
    [MemberData(nameof(RefusedPaths))]
    public async Task G7APathThatIsNotUnderV1IsRefusedNamingIt(string path)
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.RequestAsync(HttpMethod.Get, path, cancellationToken: Ct));
        Assert.Contains("`path`", e.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G7AMethodOtherThanTheFiveIsRefused()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        foreach (var method in new[] { HttpMethod.Head, HttpMethod.Options, new HttpMethod("TRACE") })
        {
            var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.RequestAsync(method, "/servers", cancellationToken: Ct));
            Assert.Contains("`method`", e.Message, StringComparison.Ordinal);
        }

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G7APlaceholderUnfilledEmptyOrABooleanIsRefused()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        foreach (var parameters in new JsonObject?[]
        {
            null,
            new() { ["other"] = "x" },
            new() { ["server_uuid"] = string.Empty },
            new() { ["server_uuid"] = true },
            new() { ["server_uuid"] = 1.5 },
            new() { ["server_uuid"] = null },
            new() { ["server_uuid"] = new JsonArray("a") },
        })
        {
            var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.RequestAsync(HttpMethod.Get, "/servers/{server_uuid}", parameters, cancellationToken: Ct));
            Assert.Contains("{server_uuid}", e.Message, StringComparison.Ordinal);
        }

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G7AKeyOnAPatchOrAGetIsRefused()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var keyed = new RequestOptions { IdempotencyKey = "k-1" };
        var patch = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.RequestAsync(new HttpMethod("PATCH"), "/servers", null, keyed, Ct));
        Assert.Contains("IdempotencyKey", patch.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ClientConfigurationException>(() => client.RequestAsync(HttpMethod.Get, "/servers", null, keyed, Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G7APutAndADeleteAfterA503AreResentWithTheSameKeyAndBytes()
    {
        var (client, handler, _) = Client((r, n) => n % 2 == 0 ? Unavailable() : RecordingHandler.Json(200, "{\"data\":{\"ok\":true}}"));
        var put = await client.RequestAsync(HttpMethod.Put, "/domains/{domain_uuid}", new JsonObject { ["domain_uuid"] = "d 1", ["active"] = false }, cancellationToken: Ct);
        Assert.True(put.Value.GetProperty("data").GetProperty("ok").GetBoolean());
        var delete = await client.RequestAsync(HttpMethod.Delete, "/tags/{tag_uuid}", new JsonObject { ["tag_uuid"] = 42, ["force"] = true }, cancellationToken: Ct);
        Assert.Equal(200, delete.Info.Status);

        var requests = handler.Requests;
        Assert.Equal(4, requests.Count);
        Assert.Equal("https://rest.example.test/v1/domains/d%201", requests[0].Url.OriginalString);
        Assert.Equal("{\"active\":false}", Encoding.UTF8.GetString(requests[0].Body));
        Assert.Equal("application/json", requests[0].Header("Content-Type"));
        Assert.True(IsUuidV4(requests[0].Header("Idempotency-Key")));
        Assert.Equal(requests[0].Header("Idempotency-Key"), requests[1].Header("Idempotency-Key"));
        Assert.Equal(requests[0].Body, requests[1].Body);
        Assert.Equal("https://rest.example.test/v1/tags/42?force=1", requests[2].Url.OriginalString);
        Assert.Empty(requests[2].Body);
        Assert.True(IsUuidV4(requests[2].Header("Idempotency-Key")));
        Assert.Equal(requests[2].Header("Idempotency-Key"), requests[3].Header("Idempotency-Key"));
        Assert.NotEqual(requests[0].Header("Idempotency-Key"), requests[2].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task G7ADeleteAnswered204IsTheEnvelopeWithNullData()
    {
        var (client, handler, _) = Client((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent));
        var response = await client.RequestAsync(HttpMethod.Delete, "/tags/t-1", requestOptions: new RequestOptions { IdempotencyKey = "mine" }, cancellationToken: Ct);
        Assert.Equal(204, response.Info.Status);
        Assert.Equal(JsonValueKind.Null, response.Value.GetProperty("data").ValueKind);
        Assert.Equal("mine", Assert.Single(handler.Requests).Header("Idempotency-Key"));
    }

    [Fact]
    public async Task G7APatchIsUnkeyedAndRetriedOnlyWhenNeverSent()
    {
        var (client, handler, _) = Client((_, _) => Unavailable());
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.RequestAsync(new HttpMethod("PATCH"), "/servers/s-1", new JsonObject { ["name"] = "x" }, cancellationToken: Ct));
        var request = Assert.Single(handler.Requests);
        Assert.Null(request.Header("Idempotency-Key"));
        Assert.Equal("{\"name\":\"x\"}", Encoding.UTF8.GetString(request.Body));
    }

    [Fact]
    public async Task G7AGetAnswersTheSameDataAsTheGeneratedCall()
    {
        var body = "{\"data\":{\"uuid\":\"" + Uuid + "\",\"name\":\"web-1\",\"active\":true}}";
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, body));
        var raw = await client.RequestAsync(HttpMethod.Get, "/servers/{server_uuid}", new JsonObject { ["server_uuid"] = Uuid, ["tags"] = new JsonArray("a b", null, "c"), ["skip"] = null },
            cancellationToken: Ct);
        ServersView typed = await client.Servers.ViewAsync(Uuid, cancellationToken: Ct);
        Assert.Equal(typed.Name, raw.Value.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(typed.Uuid, raw.Value.GetProperty("data").GetProperty("uuid").GetString());
        Assert.Equal(body, raw.Value.GetRawText());
        Assert.Equal($"https://rest.example.test/v1/servers/{Uuid}?tags[]=a%20b&tags[]=c", handler.Requests[0].Url.OriginalString);
        Assert.Equal($"https://rest.example.test/v1/servers/{Uuid}", handler.Requests[1].Url.OriginalString);
        Assert.Equal("request:GET /servers/{server_uuid}", raw.Info.Operation);
        Assert.Null(handler.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task G7TheCallersParametersAreLeftUnchanged()
    {
        var (client, _, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var parameters = new JsonObject { ["server_uuid"] = "s-1", ["name"] = "x" };
        await client.RequestAsync(HttpMethod.Post, "/servers/{server_uuid}/notes", parameters, cancellationToken: Ct);
        Assert.Equal("{\"server_uuid\":\"s-1\",\"name\":\"x\"}", parameters.ToJsonString());
    }

    [Fact]
    public async Task MeAsyncAnswersTheKeysFacts()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, "{\"data\":{\"key\":{\"name\":\"ci\"}}}"));
        var me = await client.MeAsync(cancellationToken: Ct);
        Assert.Equal("public.me.view", me.Info.Operation);
        Assert.Equal("https://rest.example.test/v1/me", Assert.Single(handler.Requests).Url.OriginalString);
        Assert.NotNull(me.Value);
    }

    private static string Scan(string status) => "{\"data\":{\"uuid\":\"" + Uuid + "\",\"status\":\"" + status + "\",\"scan_type\":\"ssl\"}}";

    [Fact]
    public async Task G8TheWaiterPollsUntilTheScanFinishes()
    {
        var statuses = new[] { "queued", "running", "succeeded" };
        var (client, handler, clock) = Client((_, n) => RecordingHandler.Json(200, Scan(statuses[Math.Min(n, 2)])));
        ScansView scan = await client.Scans.WaitUntilFinishedAsync(Uuid, cancellationToken: Ct);
        Assert.Equal("succeeded", scan.Status);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal($"https://rest.example.test/v1/scans/{Uuid}", r.Url.OriginalString));
        Assert.Equal(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5) }, clock.Waits.ToArray());
    }

    [Fact]
    public async Task G8PastTheTimeoutIsWaiterTimeoutExceptionWithTheLastScan()
    {
        var (client, handler, clock) = Client((_, _) => RecordingHandler.Json(200, Scan("running"), ("X-Request-Id", "req-7")));
        var e = await Assert.ThrowsAsync<WaiterTimeoutException>(
            () => client.Scans.WaitUntilFinishedAsync(Uuid, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(4), Ct));
        Assert.Equal("running", e.Scan!.Status);
        Assert.Equal("req-7", e.RequestId);
        Assert.Equal("waiter_timeout", e.ErrorCode);
        Assert.Equal("public.scans.view", e.Operation);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4) }, clock.Waits.ToArray());
    }

    [Fact]
    public async Task G12APollBelowOneSecondOrANegativeTimeoutIsRefusedBeforeAnyPoll()
    {
        var (client, handler, _) = Client((_, _) => RecordingHandler.Json(200, Scan("succeeded")));
        var poll = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Scans.WaitUntilFinishedAsync(Uuid, poll: TimeSpan.Zero, cancellationToken: Ct));
        Assert.Contains("`poll`", poll.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Scans.WaitUntilFinishedAsync(Uuid, poll: TimeSpan.FromMilliseconds(999), cancellationToken: Ct));
        var timeout = await Assert.ThrowsAsync<ClientConfigurationException>(
            () => client.Scans.WaitUntilFinishedAsync(Uuid, timeout: TimeSpan.FromSeconds(-1), cancellationToken: Ct));
        Assert.Contains("`timeout`", timeout.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }
}
