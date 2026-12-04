using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using WatchTower15.Logging;
using WatchTower15.Metrics;
using WatchTower15.Tests.Support;
using Xunit;
using static WatchTower15.Extensions.Hosting.Tests.HostTestSupport;

namespace WatchTower15.Extensions.Hosting.Tests;

/// <summary>§9.5 F2, F4, F5: the lazy client for the provider, <c>Logging.AddWatchTower15()</c>, the shutdown service and its reports, the framework token (D20).</summary>
public class RuntimeTests
{
    private static readonly Action<ILogger, string, Exception?> Said =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(1, "Said"), "said {What}");

    /// <summary>The section, on a log token of the test's own, so a hold one test opens never holds another (the breaker is per process and token).</summary>
    private static Dictionary<string, string?> Section(char logsToken) => new()
    {
        ["WatchTower15:ApiKey"] = Keys.ApiKey(),
        ["WatchTower15:MetricsToken"] = Keys.Metrics(),
        ["WatchTower15:LogsToken"] = Keys.Logs(logsToken),
        ["WatchTower15:ApiUrl"] = "https://rest.example.test/v1",
        ["WatchTower15:IngestUrl"] = "https://ingest.example.test",
        ["WatchTower15:Metrics:AllowList:orders.shipped"] = "count",
    };

    [Fact]
    public async Task F2AWebApplicationStartsAndALineLoggedDuringConstructionArrivesAtTheFirstSend()
    {
        using var variables = Environment();
        var handler = new RecordingHandler((request, _) => Answer(request));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(Section('1'));
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_798_761_610)));
        builder.Services.AddHostedService<LogsWhenBuilt>();
        builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"), o => o.Transport = handler);
        builder.Logging.ClearProviders();
        builder.Logging.AddWatchTower15(o => o.Stream = "web");
        await using var app = builder.Build();
        Said(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("app.web"), "before start", null);

        using var start = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        start.CancelAfter(TimeSpan.FromSeconds(20));
        await app.StartAsync(start.Token);
        Assert.Contains("aspnetcore/", app.Services.GetRequiredService<WatchTower15Client>().UserAgent, StringComparison.Ordinal);

        var provider = app.Services.GetRequiredService<WatchTower15LoggerProvider>();
        var report = await provider.FlushAsync(Ct);
        Assert.True(report.LinesSent >= 2);
        var messages = handler.Requests.Where(r => r.Url.AbsolutePath == "/api/log-sources/ingest")
            .SelectMany(r => Body(r).GetProperty("lines").EnumerateArray()).Select(l => l.GetProperty("message").GetString()).ToArray();
        Assert.Contains(messages, m => m!.StartsWith("said before start", StringComparison.Ordinal));
        Assert.Contains(messages, m => m!.StartsWith("said while built", StringComparison.Ordinal));
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task F4StopSendsTheOpenMinuteThenTheQueuedLinesAndLogsEachFinalReportOnce()
    {
        using var variables = Environment();
        var handler = new RecordingHandler((request, _) => Answer(request));
        var logs = new CapturingProvider();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Section('2'));
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_798_761_610)));
        builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"), o => o.Transport = handler);
        builder.Logging.AddProvider(logs);
        builder.Logging.AddWatchTower15();
        using var host = builder.Build();
        await host.StartAsync(Ct);

        host.Services.GetRequiredService<WatchTower15Aggregator>().Increment("orders.shipped");
        Said(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("app.worker"), "queued", null);
        await host.StopAsync(Ct);

        var paths = handler.Requests.Select(r => r.Url.AbsolutePath).ToArray();
        Assert.Equal("/api/metric-sources/ingest,/api/log-sources/ingest", string.Join(",", paths));
        var finals = logs.Records.Where(r => r.Category == "WatchTower15.Hosting" && r.Level == LogLevel.Information).Select(r => r.Message).ToArray();
        Assert.Equal(2, finals.Length);
        Assert.StartsWith("WatchTower15 metrics final flush: status flushed, 1 buckets sent", finals[0], StringComparison.Ordinal);
        Assert.StartsWith("WatchTower15 logs final flush: ", finals[1], StringComparison.Ordinal);
        Assert.EndsWith("not sent none.", finals[1], StringComparison.Ordinal);
        var lines = Body(handler.Requests[1]).GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("message").GetString()).ToArray();
        Assert.Contains("said queued {\"What\":\"queued\"}", lines);
    }

    [Fact]
    public async Task F4AHostTokenEndingAgainstAStalledServerEndsTheStop()
    {
        using var variables = Environment();
        var handler = new RecordingHandler(async (_, _) =>
        {
            await Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken);
            return null!;
        });
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Section('3'));
        builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"), o => o.Transport = handler);
        builder.Logging.AddWatchTower15();
        using var host = builder.Build();
        await host.StartAsync(Ct);
        host.Services.GetRequiredService<WatchTower15Aggregator>().Increment("orders.shipped");
        Said(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("app.worker"), "stalled", null);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew();
        await host.StopAsync(stop.Token);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"StopAsync took {watch.Elapsed}");
        Assert.NotEmpty(handler.Requests);
    }

    [Fact]
    public void F5TheFrameworkTokenIsGenericHostElseAspNetCoreWhenItsHostingIsLoaded()
    {
        var generic = HostSetup.Framework(new[] { typeof(IHost).Assembly, typeof(WatchTower15Client).Assembly });
        Assert.Equal("generic-host", generic.Name);
        Assert.Matches(@"^\d+\.\d+\.\d+", generic.Version);

        var web = HostSetup.Framework(new[] { typeof(IHost).Assembly, typeof(WebHostBuilderExtensions).Assembly, typeof(IWebHostEnvironment).Assembly });
        Assert.Equal("aspnetcore", web.Name);
        Assert.Matches(@"^\d+\.\d+\.\d+", web.Version);
    }

    [Fact]
    public async Task F5AWorkerHostsClientNamesItsFramework()
    {
        using var variables = Environment();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Section('4'));
        builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"), o => o.AppInfo = "acme-worker/1.0");
        using var host = builder.Build();
        var userAgent = host.Services.GetRequiredService<WatchTower15Client>().UserAgent;
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Microsoft.AspNetCore.Hosting");
        Assert.Contains(loaded ? " aspnetcore/" : " generic-host/", userAgent, StringComparison.Ordinal);
        Assert.EndsWith(" acme-worker/1.0", userAgent, StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    /// <summary>A hosted service registered before WatchTower15's that logs while the host builds it: the line waits for the provider's first send.</summary>
    private sealed class LogsWhenBuilt : IHostedService
    {
        public LogsWhenBuilt(ILoggerFactory loggers) => Said(loggers.CreateLogger("app.startup"), "while built", null);

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
