using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using WatchTower15.Internal;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C7, C10-C12: the handlers, the redirect refusal, the attempt timeout in real time, the answer cap and <c>WasSent</c> (D4).</summary>
public class TransportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class PassThrough : DelegatingHandler
    {
    }

    public static TheoryData<string> RedirectFollowers() => new() { "sockets", "client", "delegating" };

    private static HttpMessageHandler Follower(string kind) => kind switch
    {
        "sockets" => new SocketsHttpHandler { AllowAutoRedirect = true },
        "client" => new HttpClientHandler(),
        _ => new PassThrough { InnerHandler = new SocketsHttpHandler() },
    };

    [Theory]
    [MemberData(nameof(RedirectFollowers))]
    public void C7AHandlerThatFollowsRedirectsIsRefused(string kind)
    {
        using var handler = Follower(kind);
        var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(new WatchTower15ClientOptions { Transport = handler }));
        Assert.Contains("`Transport`", e.Message, StringComparison.Ordinal);
        Assert.Contains("AllowAutoRedirect", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void C7AHandlerThatDoesNotFollowRedirectsAndACustomHandlerAreAccepted()
    {
        using var sockets = new SocketsHttpHandler { AllowAutoRedirect = false };
        _ = new WatchTower15Client(new WatchTower15ClientOptions { Transport = sockets });
        using var custom = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{}"));
        _ = new WatchTower15Client(new WatchTower15ClientOptions { Transport = custom });
    }

    [Fact]
    public async Task C10ASleepPastTheTimeoutIsAConnectionFailureSentWithinTheBound()
    {
        await using var server = new LocalServer(async (_, stream, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await LocalServer.JsonAsync(stream, 200, "{\"data\":{}}", ct);
        });
        var transport = new HttpTransport(null, TimeSpan.FromSeconds(0.5));
        var clock = Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => transport.SendAsync(Get(server.Url), TimeSpan.FromSeconds(0.5), "public.me.view", Ct));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.5), $"took {clock.Elapsed}");
        Assert.True(e.WasSent);
        Assert.False(e.IsResponseTooLarge);
        Assert.Equal("public.me.view", e.Operation);
    }

    [Fact]
    public async Task C10AConnectionCutBeforeAnAnswerIsOneAttemptSentNeverResentByTheHandler()
    {
        // Conformance ERR-14 (PHP's CurlTransportTest H3): SocketsHttpHandler resends a request with no content on a new connection when its
        // connection closes before any answer; the SDK's empty body turns that off, so MaxRetries 0 is one request and the cut surfaces.
        var seen = new System.Collections.Concurrent.ConcurrentQueue<ServerRequest>();
        await using var server = new LocalServer((request, _, _) =>
        {
            seen.Enqueue(request);
            return Task.CompletedTask;
        });
        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), ApiUrl = new Uri(server.Url, "/v1"), MaxRetries = 0 });
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => client.MeAsync(cancellationToken: Ct));
        Assert.True(e.WasSent);
        Assert.Equal(1, server.Requests);
        var get = Assert.Single(seen);
        Assert.Equal("GET", get.Method);
        Assert.Equal("0", get.Headers["Content-Length"]);
        Assert.Empty(get.Body);

        // With retries the SDK's own policy resends the read: one request per attempt, every one counted.
        var retrying = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            ApiUrl = new Uri(server.Url, "/v1"),
            MaxRetries = 1,
            TimeProvider = new RecordingClock(),
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => retrying.MeAsync(cancellationToken: Ct));
        Assert.Equal(3, server.Requests);
    }

    [Fact]
    public async Task C10AClosedPortIsAConnectionFailureNeverSent()
    {
        var port = ClosedPort();
        var transport = new HttpTransport(null, TimeSpan.FromSeconds(2));
        var e = await Assert.ThrowsAsync<ApiConnectionException>(() => transport.SendAsync(Get(new Uri($"http://127.0.0.1:{port}")), TimeSpan.FromSeconds(5), "public.me.view", Ct));
        Assert.False(e.WasSent);
    }

    [Fact]
    public async Task C10ARedirectIsAnsweredNeverFollowed()
    {
        await using var server = new LocalServer((request, stream, ct) => request.Target == "/elsewhere"
            ? LocalServer.JsonAsync(stream, 200, "{\"data\":{}}", ct)
            : LocalServer.WriteAsync(stream, 302, "Found", new[] { ("Location", "/elsewhere") }, Array.Empty<byte>(), ct));
        var answer = await new HttpTransport(null, TimeSpan.FromSeconds(2)).SendAsync(Get(server.Url), TimeSpan.FromSeconds(5), "public.me.view", Ct);
        Assert.Equal(302, answer.Status);
        Assert.Equal("/elsewhere", answer.Header("location"));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task C10AnAnswerAbove16MiBIsRefusedWithOrWithoutItsLength()
    {
        var body = new byte[17 * 1024 * 1024];
        await using var server = new LocalServer(async (request, stream, ct) =>
        {
            if (request.Target == "/stream")
            {
                // No Content-Length: the body runs to the connection's close, so only the read's cap can stop it.
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"), ct);
                await stream.WriteAsync(body, ct);
                return;
            }

            await LocalServer.WriteAsync(stream, 200, "OK", new[] { ("Content-Type", "application/json") }, body, ct);
        });
        var transport = new HttpTransport(null, TimeSpan.FromSeconds(2));
        foreach (var path in new[] { "/", "/stream" })
        {
            var e = await Assert.ThrowsAsync<ApiConnectionException>(() => transport.SendAsync(Get(new Uri(server.Url, path)), TimeSpan.FromSeconds(10), "public.me.view", Ct));
            Assert.True(e.IsResponseTooLarge, path);
            Assert.True(e.WasSent, path);
        }
    }

    [Fact]
    public async Task C10AGzipAnswerIsDecoded()
    {
        const string json = "{\"data\":{\"name\":\"gzip\"}}";
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(json));
        }

        await using var server = new LocalServer((_, stream, ct) => LocalServer.WriteAsync(
            stream, 200, "OK", new[] { ("Content-Type", "application/json"), ("Content-Encoding", "gzip") }, packed.ToArray(), ct));
        var answer = await new HttpTransport(null, TimeSpan.FromSeconds(2)).SendAsync(Get(server.Url), TimeSpan.FromSeconds(5), "public.me.view", Ct);
        Assert.Equal(json, Encoding.UTF8.GetString(answer.Body));
    }

    [Fact]
    public async Task C11TheCallersCancellationDuringARequestSurfacesUnchanged()
    {
        // The caller cancels once the server holds the request (not after a fixed time, which a loaded machine can beat).
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var server = new LocalServer(async (_, stream, ct) =>
        {
            caller.CancelAfter(TimeSpan.FromMilliseconds(50));
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await LocalServer.JsonAsync(stream, 200, "{\"data\":{}}", ct);
        });
        var client = new WatchTower15Client(new WatchTower15ClientOptions { ApiKey = Keys.ApiKey(), ApiUrl = new Uri(server.Url, "/v1") });
        var request = new PipelineRequest("public.me.view", ApiKind.V1, HttpMethod.Get, client.Core.ApiUrl + "/me", CredentialKind.ApiKey, RetryPolicy.Read);
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Pipeline.SendAsync(request, null, caller.Token));
        Assert.IsNotAssignableFrom<WatchTower15Exception>(e);
        Assert.True(caller.IsCancellationRequested);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public void C12TheAssetUnderTestIsTheOneItsProjectNames()
    {
        var framework = typeof(WatchTower15Client).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
#if WT15_NETSTANDARD_ASSET
        Assert.Equal(".NETStandard,Version=v2.0", framework);
#else
        Assert.Equal(".NETCoreApp,Version=v10.0", framework);
#endif
    }

    [Fact]
    public async Task C12ABlackholedConnectIsBoundedByTheAttemptsTimeout()
    {
        // A listener whose accept queue is full: the kernel drops the next SYN, so a connect neither succeeds nor is refused.
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        var endpoint = (IPEndPoint)listener.LocalEndPoint!;
        var fillers = new List<Socket>();
        try
        {
            for (var i = 0; i < 16; i++)
            {
                var filler = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                fillers.Add(filler);
                using var quick = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                quick.CancelAfter(TimeSpan.FromMilliseconds(200));
                try
                {
                    await filler.ConnectAsync(endpoint, quick.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            var transport = new HttpTransport(null, TimeSpan.FromSeconds(0.5));
            var clock = Stopwatch.StartNew();
            var e = await Assert.ThrowsAnyAsync<ApiConnectionException>(() => transport.SendAsync(Get(new Uri($"http://127.0.0.1:{endpoint.Port}")), TimeSpan.FromSeconds(0.5), "public.me.view", Ct));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
            Assert.Equal("public.me.view", e.Operation);
        }
        finally
        {
            foreach (var filler in fillers)
            {
                filler.Dispose();
            }
        }
    }

    private static HttpRequestMessage Get(Uri url) => new(HttpMethod.Get, url);

    private static int ClosedPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
