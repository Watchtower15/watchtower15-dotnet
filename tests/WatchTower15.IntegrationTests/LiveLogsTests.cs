using Microsoft.Extensions.Logging;
using Serilog;
using WatchTower15.Ingest;
using WatchTower15.Logging;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>§3.6 V9, V12, V13: log ingest under one key twice, the logger provider and the Serilog sink, each line found by log search on the suite's stream.</summary>
public class LiveLogsTests
{
    private static readonly Action<Microsoft.Extensions.Logging.ILogger, string, Exception?> FromTheProvider =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(12, "V12"), "sdk-it-dotnet {Run} from the provider");

    [Fact]
    public async Task V9LogsArePushedUnderOneKeyTwiceAndFoundOnceEach()
    {
        var client = Client();
        var lines = new[]
        {
            new LogLine { Message = $"sdk-it-dotnet {Run} first", LogLevel = IngestLogLevel.Info, StreamName = ItStream },
            new LogLine { Message = $"sdk-it-dotnet {Run} second", LogLevel = IngestLogLevel.Info, StreamName = ItStream },
        };
        var key = new RequestOptions { IdempotencyKey = "sdk-it-dotnet-logs-" + Run };

        var first = await client.Ingest.Logs.PushAsync(lines, key, Ct);
        var second = await client.Ingest.Logs.PushAsync(lines, key, Ct);

        Assert.True(first.Accepted);
        Assert.Equal(2, first.Count);
        Assert.Equal(string.Join(",", first.BatchIds), string.Join(",", second.BatchIds));
        var found = await FindAsync(client, Run, items => Count(items, " first") + Count(items, " second") >= 2);
        Assert.Equal(1, Count(found, Run + " first"));
        Assert.Equal(1, Count(found, Run + " second"));
    }

    [Fact]
    public async Task V12TheLoggerProviderShipsALineThatLogSearchFindsWithItsLevelAndStream()
    {
        var client = Client();
        var provider = new WatchTower15LoggerProvider(client, new WatchTower15LoggerOptions { Stream = ItStream, ManualFlush = true });
        await using (provider)
        {
            FromTheProvider(provider.CreateLogger("SdkIt.V12"), Run, null);
            var report = await provider.FlushAsync(Ct);

            Assert.Equal(1, report.LinesSent);
            Assert.Empty(report.NotSent);
        }

        var found = await FindAsync(client, Run + " from the provider", items => Count(items, "from the provider") > 0);
        var line = Assert.Single(found, i => i.Message.Contains("from the provider", StringComparison.Ordinal));
        Assert.Equal("info", line.Level);
        Assert.Equal(ItStream, line.Stream);
    }

    [Fact]
    public async Task V13TheSerilogSinkShipsAnEventThatLogSearchFinds()
    {
        var client = Client();
        Log.Logger = new LoggerConfiguration().WriteTo.WatchTower15(client, ItStream).CreateLogger();
        Log.Information("sdk-it-dotnet {Run:l} from serilog", Run);
        Log.CloseAndFlush();

        var found = await FindAsync(client, Run + " from serilog", items => Count(items, "from serilog") > 0);
        var line = Assert.Single(found, i => i.Message.Contains("from serilog", StringComparison.Ordinal));
        Assert.Equal(ItStream, line.Stream);
    }
}
