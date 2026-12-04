using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WatchTower15.Ingest;
using WatchTower15.Metrics;
using WatchTower15.Models;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>
/// §3.6 V14: a Generic Host with <c>AddWatchTower15</c> from the <c>WT15_*</c> variables and <c>Logging.AddWatchTower15()</c>: its aggregator's final
/// flush at the host's stop, answered again by a second <c>CloseAsync</c> (D18), and its log line found with the stream.
/// </summary>
public class LiveHostTests
{
    private static readonly Action<ILogger, string, Exception?> FromTheHost =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(14, "V14"), "sdk-it-dotnet {Run} from the host");

    [Fact]
    public async Task V14AGenericHostFlushesItsAggregatorAtStopAndShipsItsLogLine()
    {
        var client = Client();
        var registered = await BusyAsync("V14", () => client.Ingest.Metrics.PushAsync(
            new[] { new MetricPoint { Metric = "sdk.it.dotnet.host", MetricType = MetricType.Count, Value = 1 } },
            new RequestOptions { IdempotencyKey = "sdk-it-dotnet-host-" + Run },
            Ct));
        LiveMetricsTests.StoredOrAwaiting(registered);

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddWatchTower15(o =>
        {
            o.Transport = Handler;
            o.Metrics.AllowList["sdk.it.dotnet.host"] = "count";
            o.Logs.Stream = ItStream;
        });
        builder.Logging.AddWatchTower15();
        using var host = builder.Build();
        await host.StartAsync(Ct);
        var aggregator = host.Services.GetRequiredService<WatchTower15Aggregator>();
        aggregator.Increment("sdk.it.dotnet.host");
        FromTheHost(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SdkIt.V14"), Run, null);
        await host.StopAsync(Ct);

        LiveMetricsTests.Final(await aggregator.CloseAsync(Ct));
        var found = await FindAsync(client, Run + " from the host", items => Count(items, "from the host") > 0);
        var line = Assert.Single(found, i => i.Message.Contains("from the host", StringComparison.Ordinal));
        Assert.Equal(ItStream, line.Stream);
    }
}
