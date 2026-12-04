using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WatchTower15.Logging;
using WatchTower15.Metrics;

namespace WatchTower15.Extensions.Hosting;

/// <summary>
/// The host's one <see cref="IHostedService"/> for WatchTower15 (D20): at start it builds the client and the aggregator, so the heartbeat flows and a
/// configuration problem is named at once; at stop it closes the aggregator, then the log provider, on the host's token
/// (<c>HostOptions.ShutdownTimeout</c>, 30 seconds by default), so the open minute and the queued lines are sent, and logs each final report once at
/// <c>Information</c> under <c>WatchTower15.Hosting</c>. It is not called on a crash.
/// </summary>
public sealed class WatchTower15ShutdownService : IHostedService
{
    private static readonly Action<ILogger, string, int, string, string, Exception?> MetricsReportLog =
        LoggerMessage.Define<string, int, string, string>(
            LogLevel.Information,
            new EventId(10, "MetricsFinalFlush"),
            "WatchTower15 metrics final flush: status {Status}, {BucketsSent} buckets sent, stop reason {StopReason}, errors {Errors}.");

    private static readonly Action<ILogger, int, string, Exception?> LogsReportLog =
        LoggerMessage.Define<int, string>(
            LogLevel.Information,
            new EventId(11, "LogsFinalFlush"),
            "WatchTower15 logs final flush: {LinesSent} lines sent, not sent {NotSent}.");

    private readonly IServiceProvider _services;

    /// <summary>The service; the host builds it.</summary>
    /// <param name="services">The host's services, read at start and stop.</param>
    public WatchTower15ShutdownService(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Builds the client and the aggregator, whose task starts.</summary>
    /// <param name="cancellationToken">The host's start token.</param>
    /// <returns>A completed task.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = _services.GetService<WatchTower15Aggregator>();
        return Task.CompletedTask;
    }

    /// <summary>Closes the aggregator, then the log provider, and logs each final report; never throws.</summary>
    /// <param name="cancellationToken">The host's shutdown token: what is not sent when it ends is lost with the process.</param>
    /// <returns>A task that completes when both have closed or the token has ended.</returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var logger = (_services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger(HostSetup.LogCategory);
        try
        {
            if (_services.GetService<WatchTower15Aggregator>() is { } aggregator)
            {
                var report = await aggregator.CloseAsync(cancellationToken).ConfigureAwait(false);
                MetricsReportLog(logger, report.Status, report.BucketsSent, report.StopReason ?? "none", Pairs(report.Errors), null);
            }
        }
        catch (Exception)
        {
            // Nothing reaches the host.
        }

        try
        {
            if (_services.GetService<WatchTower15LoggerProvider>() is { } provider)
            {
                var report = await provider.CloseAsync(cancellationToken).ConfigureAwait(false);
                LogsReportLog(logger, report.LinesSent, Pairs(report.NotSent), null);
            }
        }
        catch (Exception)
        {
            // Nothing reaches the host.
        }
    }

    private static string Pairs<T>(IReadOnlyDictionary<string, T> counts)
        => counts.Count == 0 ? "none" : string.Join(", ", counts.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + " " + e.Value));
}
