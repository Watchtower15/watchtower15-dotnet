using WatchTower15.Internal;

namespace WatchTower15;

/// <summary>
/// The WatchTower15 client: the public REST API (one property per area), custom-metric and log ingest. Thread-safe: build one and share it.
/// </summary>
/// <remarks>
/// A malformed credential is refused at construction with <see cref="ClientConfigurationException"/>, naming it, masked; a call that needs a
/// credential the client lacks throws the same, naming the option and its variable. Every member is virtual and the protected constructor serves
/// mocking.
/// </remarks>
public partial class WatchTower15Client
{
    /// <summary>A client on an API key alone, the other options at their defaults.</summary>
    /// <param name="apiKey">The API key (<c>wt15ak_…</c>).</param>
    public WatchTower15Client(string apiKey)
        : this(new WatchTower15ClientOptions { ApiKey = apiKey })
    {
    }

    /// <summary>A client on the given options, each credential checked locally.</summary>
    /// <param name="options">The credentials, URLs, bounds and hooks.</param>
    public WatchTower15Client(WatchTower15ClientOptions options)
    {
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        Core = new ClientCore(options);
        Pipeline = new HttpPipeline(Core);
        Runner = new OperationRunner(Core, Pipeline);
    }

    /// <summary>For mocking: a substitute answers its own members.</summary>
    protected WatchTower15Client()
    {
        Runner = null!;
        Core = null!;
        Pipeline = null!;
    }

    /// <summary>The hand-written half of the seam (D24): every generated method calls it.</summary>
    internal OperationRunner Runner { get; }

    /// <summary>A client from the five <c>WT15_*</c> variables (an empty one is not given), then <paramref name="configure"/>, which wins.</summary>
    /// <param name="configure">Changes the options read from the environment.</param>
    /// <returns>The client.</returns>
    public static WatchTower15Client FromEnvironment(Action<WatchTower15ClientOptions>? configure = null)
    {
        var options = EnvironmentOptions.Read();
        configure?.Invoke(options);
        return new WatchTower15Client(options);
    }
}
