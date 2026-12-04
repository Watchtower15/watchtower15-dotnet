using System.Net;
using System.Net.Sockets;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.5 T5, T6: <c>CheckAsync</c>, <c>CheckReachabilityAsync</c> and <c>CheckReport</c> (D23; PHP's <c>vendor/bin/watchtower15 test</c>).</summary>
[Collection(nameof(EnvironmentTestGroup))]
public class CheckTests
{
    private const string Me = "{\"data\":{\"key\":{\"uuid\":\"k-1\",\"name\":\"ci deploy\",\"last_four\":\"abcd\",\"scopes\":[\"servers:read\",\"logs:read\"],"
        + "\"effective_scopes\":[\"servers:read\"],\"created_at\":1798761600000,\"expires_at\":1830297600000},"
        + "\"organisation\":{\"uuid\":\"o-1\",\"name\":\"Acme Ltd\"},\"user\":{\"uuid\":\"u-1\",\"name\":\"Ada\",\"email\":\"ada@example.test\"}}}";

    private const string Listing = "{\"status\":\"success\",\"data\":{\"metrics\":[{\"uuid\":\"m-1\",\"key\":\"a\",\"type\":\"count\",\"status\":\"active\"},"
        + "{\"uuid\":\"m-2\",\"key\":\"b\",\"type\":\"level\",\"status\":\"active\"},{\"uuid\":\"m-3\",\"key\":\"c\",\"type\":\"count\",\"status\":\"quarantined\"}],"
        + "\"limits\":{\"max_metrics\":50,\"used\":3}}}";

    private static readonly string[] Variables = { "WT15_API_KEY", "WT15_API_URL", "WT15_INGEST_URL" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WatchTower15Client Client(Func<RecordedRequest, int, HttpResponseMessage> answer, bool key = true, bool metrics = true, bool logs = true)
        => new(new WatchTower15ClientOptions
        {
            ApiKey = key ? Keys.ApiKey() : null,
            MetricsToken = metrics ? Keys.Metrics() : null,
            LogsToken = logs ? Keys.Logs() : null,
            ApiUrl = new Uri("https://rest.example.test/v1"),
            IngestUrl = new Uri("https://ingest.example.test"),
            Transport = new RecordingHandler(answer),
            TimeProvider = new RecordingClock(),
        });

    [Fact]
    public async Task T5ThreeValidCredentialsExitZeroWithTheKeyTheMetricsAndTheLogsTokenSentence()
    {
        // The recording clock reads 2027-01-01T00:00:00Z; the answers' Date is 3 s behind.
        var client = Client((request, _) => request.Url.AbsolutePath == "/v1/me"
            ? RecordingHandler.Json(200, Me, ("Date", "Thu, 31 Dec 2026 23:59:57 GMT"))
            : RecordingHandler.Json(200, Listing, ("Date", "Thu, 31 Dec 2026 23:59:57 GMT")));
        var report = await client.CheckAsync(Ct);
        Assert.Equal(0, report.ExitCode);
        Assert.True(report.Ok);
        Assert.Null(report.Problem);
        Assert.Equal("api_key,metrics_token,logs_token", string.Join(",", report.Checks.Select(c => c.Name)));
        Assert.Equal("ok,ok,not_checked_remotely", string.Join(",", report.Checks.Select(c => c.Status)));
        Assert.Equal(
            "key \"ci deploy\", scopes [servers:read, logs:read], organisation \"Acme Ltd\", expires 2028-01-01; clock skew 3 s",
            report.Checks[0].Text);
        Assert.Equal("metrics: 2 active, 1 quarantined; 3 of 50 used; clock skew 3 s", report.Checks[1].Text);
        Assert.Equal(WatchTower15Client.LogsTokenNote, report.Checks[2].Text);
        Assert.Equal(
            "[ok  ] API key: " + report.Checks[0].Text + "\n[ok  ] Metrics token: " + report.Checks[1].Text + "\n[note] Logs token: "
            + WatchTower15Client.LogsTokenNote + "\nAll checks passed.",
            report.ToString());
    }

    [Fact]
    public async Task T5AFailedCheckIsInTheReportNeverThrownAndNothingConfiguredExitsTwo()
    {
        var refused = await Client((request, _) => request.Url.AbsolutePath == "/v1/me"
                ? RecordingHandler.Json(401, "{\"type\":\"about:blank\",\"title\":\"Unauthenticated\",\"status\":401,\"code\":\"unauthenticated\",\"detail\":\"No.\",\"request_id\":\"req-9\"}",
                    ("Content-Type", "application/problem+json"))
                : RecordingHandler.Json(502, "<html>bad gateway</html>", ("CF-Ray", "8f-LHR")),
            logs: false).CheckAsync(Ct);
        Assert.Equal(1, refused.ExitCode);
        Assert.Equal("refused,proxy", string.Join(",", refused.Checks.Select(c => c.Status)));
        Assert.Equal("refused by WatchTower15 (401) unauthenticated, request req-9", refused.Checks[0].Text);
        Assert.StartsWith("an edge or proxy answered (502, CF-Ray 8f-LHR)", refused.Checks[1].Text, StringComparison.Ordinal);
        Assert.EndsWith("A check failed.", refused.ToString(), StringComparison.Ordinal);

        var unreached = await Client((_, _) => throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)),
            metrics: false, logs: false).CheckAsync(Ct);
        Assert.Equal("not_reached", Assert.Single(unreached.Checks).Status);
        Assert.StartsWith("not reached (connect): ", unreached.Checks[0].Text, StringComparison.Ordinal);

        var nothing = await Client((_, _) => throw new InvalidOperationException("nothing is sent"), false, false, false).CheckAsync(Ct);
        Assert.Equal(2, nothing.ExitCode);
        Assert.Empty(nothing.Checks);
        Assert.StartsWith("Nothing is configured.", nothing.Problem, StringComparison.Ordinal);
        Assert.Equal(nothing.Problem, nothing.ToString());
    }

    [Fact]
    public async Task T6ReachabilityReadsNoCredentialAndTellsWatchTower15FromAnEdgeAndAClosedPort()
    {
        await using var api = new LocalServer((_, stream, ct) => LocalServer.JsonAsync(
            stream, 401, "{\"status\":401,\"code\":\"unauthenticated\",\"detail\":\"No key.\"}", ct));
        await using var edge = new LocalServer((_, stream, ct) => LocalServer.WriteAsync(
            stream, 502, "Bad Gateway", new[] { ("Content-Type", "text/html"), ("CF-Ray", "8f-LHR") }, "<html>502</html>"u8.ToArray(), ct));
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();

        var saved = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("WT15_API_KEY", "wt15ak_malformed");
            Environment.SetEnvironmentVariable("WT15_API_URL", new Uri(api.Url, "/v1").ToString());
            Environment.SetEnvironmentVariable("WT15_INGEST_URL", edge.Url.ToString());
            var report = await WatchTower15Client.CheckReachabilityAsync(Ct);
            Assert.Equal(1, report.ExitCode);
            Assert.Equal("api,ingest", string.Join(",", report.Checks.Select(c => c.Name)));
            Assert.Equal("ok", report.Checks[0].Status);
            Assert.Equal("reached WatchTower15 (127.0.0.1, HTTP 401)", report.Checks[0].Text);
            Assert.Equal("proxy", report.Checks[1].Status);
            Assert.Equal("an edge or proxy answered (127.0.0.1, HTTP 502, text/html, CF-Ray 8f-LHR)", report.Checks[1].Text);
            Assert.Equal(1, api.Requests);
            Assert.Equal(1, edge.Requests);

            Environment.SetEnvironmentVariable("WT15_INGEST_URL", $"http://127.0.0.1:{closedPort}");
            var unreached = await WatchTower15Client.CheckReachabilityAsync(Ct);
            Assert.Equal(1, unreached.ExitCode);
            Assert.Equal("not_reached", unreached.Checks[1].Status);
            Assert.Equal("not reached (connect): 127.0.0.1", unreached.Checks[1].Text);

            Environment.SetEnvironmentVariable("WT15_INGEST_URL", "http://ingest.example.test");
            var malformed = await WatchTower15Client.CheckReachabilityAsync(Ct);
            Assert.Equal(2, malformed.ExitCode);
            Assert.StartsWith("A URL variable is malformed: ", malformed.Problem, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var entry in saved)
            {
                Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }
        }
    }
}
