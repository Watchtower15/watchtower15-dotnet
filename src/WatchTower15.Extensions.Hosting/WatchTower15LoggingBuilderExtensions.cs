using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WatchTower15;
using WatchTower15.Extensions.Hosting;
using WatchTower15.Logging;

namespace Microsoft.Extensions.Logging;

/// <summary><c>builder.Logging.AddWatchTower15(…)</c>: the SDK's <see cref="ILoggerProvider"/> in a host (D19, D20).</summary>
public static class WatchTower15LoggingBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="WatchTower15LoggerProvider"/> on the client <c>services.AddWatchTower15(…)</c> registers, with the options' <c>Logs</c>
    /// values, then <paramref name="configure"/>, which wins. The provider resolves the client at its first send, so the host's logging can be built
    /// first; a line logged before then waits in the queue. Filter it as any provider, under the alias <c>WatchTower15</c>
    /// (<c>Logging:WatchTower15:LogLevel</c>).
    /// </summary>
    /// <param name="builder">The host's logging.</param>
    /// <param name="configure">Changes the provider's options.</param>
    /// <returns>The logging builder, to go on with.</returns>
    public static ILoggingBuilder AddWatchTower15(this ILoggingBuilder builder, Action<WatchTower15LoggerOptions>? configure = null)
    {
        if (builder is null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        builder.Services.TryAddSingleton(sp =>
        {
            var logs = sp.GetService<IOptions<WatchTower15Options>>()?.Value.Logs ?? new WatchTower15LogsOptions();
            var options = new WatchTower15LoggerOptions { Stream = logs.Stream };
            if (logs.QueueCapacity is { } capacity)
            {
                options.QueueCapacity = capacity;
            }

            if (logs.FlushInterval is { } interval)
            {
                options.FlushInterval = interval;
            }

            if (logs.IncludeScopes is { } scopes)
            {
                options.IncludeScopes = scopes;
            }

            configure?.Invoke(options);
            return new WatchTower15LoggerProvider(() => Client(sp), options, sp.GetService<TimeProvider>() ?? TimeProvider.System);
        });
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ILoggerProvider, WatchTower15LoggerProvider>(sp => sp.GetRequiredService<WatchTower15LoggerProvider>()));
        return builder;
    }

    private static WatchTower15Client Client(IServiceProvider services)
        => services.GetService<WatchTower15Client>()
            ?? throw new ClientConfigurationException("WatchTower15 is not registered: call services.AddWatchTower15(…) beside builder.Logging.AddWatchTower15().");
}
