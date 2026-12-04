using System.Text;
using WatchTower15.Internal;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C8 and C9: the <c>User-Agent</c>, <c>UseFramework</c> (D7), and the headers and bearer each request carries.</summary>
public class UserAgentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void C8TheHeaderForAVersionARuntimeAFrameworkAndAnApplication()
    {
        Assert.Equal("watchtower15-dotnet/1.0.0 dotnet/10.0", UserAgentHeader.Build("1.0.0", "dotnet/10.0", null, null));
        var cut = UserAgentHeader.Build(new string('9', 60), "dotnet/10.0", null, null);
        Assert.Equal("watchtower15-dotnet/" + new string('9', 44) + " dotnet/10.0", cut);
        Assert.Equal("watchtower15-dotnet/dev-feature-x dotnet/10.0", UserAgentHeader.Build("dev-feature/x", "dotnet/10.0", null, null));
        Assert.Equal("watchtower15-dotnet/1.0.0 dotnet/10.0", UserAgentHeader.Build("v1.0.0", "dotnet/10.0", null, null));
        Assert.Equal("watchtower15-dotnet/dev dotnet/10.0", UserAgentHeader.Build(string.Empty, "dotnet/10.0", null, null));
        Assert.Equal(
            "watchtower15-dotnet/1.0.0 dotnet/10.0 aspnetcore/10.0.0 acme-billing/2.1",
            UserAgentHeader.Build("1.0.0", "dotnet/10.0", "aspnetcore/10.0.0", "acme-billing/2.1"));
    }

    [Fact]
    public void C8TheRuntimeTokenIsDotnetOrNetfx()
    {
        Assert.Equal("dotnet/10.0", UserAgentHeader.RuntimeToken(".NET 10.0.1", new Version(10, 0, 1)));
        Assert.Equal("dotnet/11.0", UserAgentHeader.RuntimeToken(".NET 11.0.0", new Version(11, 0, 0)));
        Assert.Equal("netfx/4.8", UserAgentHeader.RuntimeToken(".NET Framework 4.8.4161.0", new Version(4, 0, 30319, 42000)));
        Assert.Equal($"dotnet/{Environment.Version.Major}.{Environment.Version.Minor}", UserAgentHeader.RuntimeToken());
    }

    [Fact]
    public void C8TheClientsHeaderWithAppInfoThenUseFrameworkOnce()
    {
        var client = new WatchTower15Client(new WatchTower15ClientOptions { AppInfo = "acme-billing/2.1" });
        var runtime = $"dotnet/{Environment.Version.Major}.{Environment.Version.Minor}";
        Assert.Equal($"watchtower15-dotnet/{SdkInfo.Version} {runtime} acme-billing/2.1", client.UserAgent);
        client.UseFramework("aspnetcore", "10.0.0");
        Assert.Equal($"watchtower15-dotnet/{SdkInfo.Version} {runtime} aspnetcore/10.0.0 acme-billing/2.1", client.UserAgent);
        Assert.Throws<InvalidOperationException>(() => client.UseFramework("generic-host", "10.0.0"));
        Assert.Throws<ArgumentException>(() => new WatchTower15Client(new WatchTower15ClientOptions()).UseFramework("ASP NET", "10"));
        Assert.Throws<ArgumentException>(() => new WatchTower15Client(new WatchTower15ClientOptions()).UseFramework("aspnetcore", "10 0"));
    }

    [Fact]
    public async Task C9EachRequestSendsTheUserAgentAcceptAndItsOwnCredentialAsTheBearer()
    {
        var keys = (Api: Keys.ApiKey(), Metrics: Keys.Metrics(), Logs: Keys.Logs());
        using var handler = new RecordingHandler((request, _) => request.Url.AbsolutePath.StartsWith("/v1", StringComparison.Ordinal)
            ? RecordingHandler.Json(200, "{\"data\":{}}")
            : RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = keys.Api,
            MetricsToken = keys.Metrics,
            LogsToken = keys.Logs,
            Transport = handler,
            ApiUrl = new Uri("https://rest.example.test/v1"),
            IngestUrl = new Uri("https://ingest.example.test"),
        });
        var body = Encoding.UTF8.GetBytes("{\"points\":[]}");
        var calls = new[]
        {
            (Request: new PipelineRequest("public.me.view", ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/me", CredentialKind.ApiKey, RetryPolicy.Read), Bearer: keys.Api),
            (Request: new PipelineRequest("public.servers.list", ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/servers", CredentialKind.ApiKey, RetryPolicy.Read), Bearer: keys.Api),
            (Request: new PipelineRequest("ingest.metrics.push", ApiKind.Ingest, HttpMethod.Post, client.Core.IngestUrl + "/api/metric-sources/ingest", CredentialKind.MetricsToken, RetryPolicy.IdempotentWrite) { Body = body, IdempotencyKey = "k-1" }, Bearer: keys.Metrics),
            (Request: new PipelineRequest("ingest.logs.push", ApiKind.Ingest, HttpMethod.Post, client.Core.IngestUrl + "/api/log-sources/ingest", CredentialKind.LogsToken, RetryPolicy.IdempotentWrite) { Body = body, IdempotencyKey = "k-2" }, Bearer: keys.Logs),
        };
        foreach (var call in calls)
        {
            await client.Pipeline.SendAsync(call.Request, null, Ct);
        }

        Assert.Equal(4, handler.Requests.Count);
        for (var i = 0; i < calls.Length; i++)
        {
            var sent = handler.Requests[i];
            Assert.Equal(client.UserAgent, sent.Header("User-Agent"));
            Assert.Equal("application/json", sent.Header("Accept"));
            Assert.Equal("Bearer " + calls[i].Bearer, sent.Header("Authorization"));
            foreach (var other in new[] { keys.Api, keys.Metrics, keys.Logs }.Where(k => k != calls[i].Bearer))
            {
                Assert.DoesNotContain(other, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
            }
        }

        Assert.Equal("k-1", handler.Requests[2].Header("Idempotency-Key"));
        Assert.Equal(body, handler.Requests[2].Body);
        Assert.Null(handler.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task C9ThePublicCallsSendTheUserAgentAcceptAndTheApiKeyAsTheBearer()
    {
        var keys = (Api: Keys.ApiKey(), Metrics: Keys.Metrics(), Logs: Keys.Logs());
        using var handler = new RecordingHandler((request, _) => request.Url.AbsolutePath.EndsWith("/me", StringComparison.Ordinal)
            ? RecordingHandler.Json(200, "{\"data\":{}}")
            : RecordingHandler.Json(200, "{\"data\":[],\"current_page\":1,\"per_page\":25,\"last_page\":1}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = keys.Api,
            MetricsToken = keys.Metrics,
            LogsToken = keys.Logs,
            Transport = handler,
            ApiUrl = new Uri("https://rest.example.test/v1"),
        });
        await client.MeAsync(cancellationToken: Ct);
        await foreach (var unused in client.Servers.ListAsync(cancellationToken: Ct))
        {
        }

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, sent =>
        {
            Assert.Equal(client.UserAgent, sent.Header("User-Agent"));
            Assert.Equal("application/json", sent.Header("Accept"));
            Assert.Equal("Bearer " + keys.Api, sent.Header("Authorization"));
            Assert.DoesNotContain(keys.Metrics, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(keys.Logs, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
        });
        Assert.Equal("/v1/me", handler.Requests[0].Url.AbsolutePath);
        Assert.Equal("/v1/servers", handler.Requests[1].Url.AbsolutePath);
    }

    [Fact]
    public async Task C9ThePublicMetricCallsSendTheUserAgentAcceptAndTheMetricsTokenAsTheBearer()
    {
        var keys = (Api: Keys.ApiKey(), Metrics: Keys.Metrics(), Logs: Keys.Logs());
        using var handler = new RecordingHandler((request, _) => request.Method == HttpMethod.Get
            ? RecordingHandler.Json(200, "{\"status\":\"success\",\"data\":{\"metrics\":[],\"limits\":{\"max_metrics\":5,\"used\":0}}}")
            : RecordingHandler.Json(202, "{\"status\":\"success\",\"data\":{\"accepted\":true,\"points\":1}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = keys.Api,
            MetricsToken = keys.Metrics,
            LogsToken = keys.Logs,
            Transport = handler,
            IngestUrl = new Uri("https://ingest.example.test"),
        });
        await client.Ingest.Metrics.PushAsync(new[] { new WatchTower15.Ingest.MetricPoint { MetricUuid = "m-1", Value = 1 } }, cancellationToken: Ct);
        await client.Ingest.Metrics.ListAsync(cancellationToken: Ct);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, sent =>
        {
            Assert.Equal(client.UserAgent, sent.Header("User-Agent"));
            Assert.Equal("application/json", sent.Header("Accept"));
            Assert.Equal("Bearer " + keys.Metrics, sent.Header("Authorization"));
            Assert.DoesNotContain(keys.Api, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(keys.Logs, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
            Assert.Equal("/api/metric-sources/ingest", sent.Url.AbsolutePath);
        });
        Assert.NotNull(handler.Requests[0].Header("Idempotency-Key"));
        Assert.Null(handler.Requests[1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task C9ThePublicLogPushSendsTheUserAgentAcceptAndTheLogsTokenAsTheBearer()
    {
        var keys = (Api: Keys.ApiKey(), Metrics: Keys.Metrics(), Logs: Keys.Logs());
        using var handler = new RecordingHandler((_, _) => RecordingHandler.Json(202, "{\"status\":\"success\",\"data\":{\"accepted\":true,\"lines\":1}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = keys.Api,
            MetricsToken = keys.Metrics,
            LogsToken = keys.Logs,
            Transport = handler,
            IngestUrl = new Uri("https://ingest.example.test"),
        });
        await client.Ingest.Logs.PushAsync(new[] { new WatchTower15.Ingest.LogLine { Message = "hello" } }, cancellationToken: Ct);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(client.UserAgent, sent.Header("User-Agent"));
        Assert.Equal("application/json", sent.Header("Accept"));
        Assert.Equal("Bearer " + keys.Logs, sent.Header("Authorization"));
        Assert.DoesNotContain(keys.Api, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
        Assert.DoesNotContain(keys.Metrics, string.Join("\n", sent.Headers.Values), StringComparison.Ordinal);
        Assert.Equal("/api/log-sources/ingest", sent.Url.AbsolutePath);
    }

    [Fact]
    public async Task C9AMissingCredentialIsRefusedBeforeAnythingIsSent()
    {
        using var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions { Transport = handler });
        foreach (var kind in new[] { CredentialKind.ApiKey, CredentialKind.MetricsToken, CredentialKind.LogsToken })
        {
            var request = new PipelineRequest("op", ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/me", kind, RetryPolicy.Read);
            var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Pipeline.SendAsync(request, null, Ct));
            Assert.Contains(Credentials.Variable(kind), e.Message, StringComparison.Ordinal);
        }

        Assert.Empty(handler.Requests);
    }
}
