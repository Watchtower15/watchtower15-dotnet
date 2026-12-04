using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WatchTower15;
using WatchTower15.Extensions.Hosting;
using WatchTower15.Metrics;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary><c>services.AddWatchTower15(…)</c>: the client and the aggregator as singletons, from configuration, and a final flush at the host's stop (D20).</summary>
public static class WatchTower15ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="WatchTower15Client"/> and <see cref="WatchTower15Aggregator"/> as singletons, bound from a configuration section (a credential
    /// or URL it leaves empty falls back to its <c>WT15_*</c> variable), and <see cref="WatchTower15ShutdownService"/>, which builds them at the host's
    /// start and closes the aggregator and the log provider at its stop.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="section">The section, usually <c>builder.Configuration.GetSection("WatchTower15")</c>.</param>
    /// <param name="configure">Changes the options after the section and the variables; it wins.</param>
    /// <returns>The services, to go on with.</returns>
    public static IServiceCollection AddWatchTower15(this IServiceCollection services, IConfiguration section, Action<WatchTower15Options>? configure = null)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (section is null)
        {
            throw new ArgumentNullException(nameof(section));
        }

        var builder = services.AddOptions<WatchTower15Options>().Bind(section);
        return Register(services, builder, configure);
    }

    /// <summary>
    /// Registers <see cref="WatchTower15Client"/> and <see cref="WatchTower15Aggregator"/> as singletons from the <c>WT15_*</c> variables and
    /// <paramref name="configure"/>, and <see cref="WatchTower15ShutdownService"/>.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">Sets the options; it wins over the variables.</param>
    /// <returns>The services, to go on with.</returns>
    public static IServiceCollection AddWatchTower15(this IServiceCollection services, Action<WatchTower15Options> configure)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configure is null)
        {
            throw new ArgumentNullException(nameof(configure));
        }

        return Register(services, services.AddOptions<WatchTower15Options>(), configure);
    }

    private static IServiceCollection Register(IServiceCollection services, OptionsBuilder<WatchTower15Options> builder, Action<WatchTower15Options>? configure)
    {
        builder.Configure(HostSetup.FromEnvironment);
        if (configure is not null)
        {
            builder.Configure(configure);
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WatchTower15Options>, HostSetup.FailFastValidator>());
        builder.ValidateOnStart();
        services.TryAddSingleton<HostSetup>();
        services.TryAddSingleton(sp => sp.GetRequiredService<HostSetup>().Client);
        services.TryAddSingleton(sp => sp.GetRequiredService<HostSetup>().Aggregator);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WatchTower15ShutdownService>());
        return services;
    }
}
