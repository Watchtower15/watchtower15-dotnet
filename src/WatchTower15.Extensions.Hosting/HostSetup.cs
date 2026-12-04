using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WatchTower15.Metrics;
using WatchTower15.Models;

namespace WatchTower15.Extensions.Hosting;

/// <summary>
/// Builds the host's client and aggregator once from <see cref="WatchTower15Options"/> (D20): each credential checked on its own and a malformed one
/// dropped, any other refused value left at its default, each named once at <c>Error</c>; the allow-list mapped to the one <see cref="MetricType"/>;
/// the aggregator disabled without a metrics token. Logs under <c>WatchTower15.Hosting</c>, which the SDK's provider drops.
/// </summary>
internal sealed class HostSetup
{
    /// <summary>The category of the host's own records.</summary>
    internal const string LogCategory = "WatchTower15.Hosting";

    private static readonly Action<ILogger, string, Exception?> ProblemLog =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(1, "ConfigurationProblem"), "WatchTower15: {Problem}");

    private static readonly Action<ILogger, Exception?> NoKeysLog = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(2, "NoMetricKeys"),
        "WatchTower15: no metric key is declared, so every key counts not_allowed: declare each in WatchTower15:Metrics:AllowList (\"orders.shipped\": \"count\").");

    private static readonly Action<ILogger, string, Exception?> AllowListLog =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(3, "MetricConfigProblems"), "WatchTower15: Metrics:AllowList: {Problems}");

    private readonly Lazy<WatchTower15Client> _client;
    private readonly Lazy<WatchTower15Aggregator> _aggregator;

    public HostSetup(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<WatchTower15Options>>().Value;
        var loggers = services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var logger = loggers.CreateLogger(LogCategory);
        _client = new Lazy<WatchTower15Client>(() => BuildClient(options, loggers, time, logger));
        _aggregator = new Lazy<WatchTower15Aggregator>(() => BuildAggregator(options, Client, logger));
    }

    internal WatchTower15Client Client => _client.Value;

    internal WatchTower15Aggregator Aggregator => _aggregator.Value;

    /// <summary>A credential or URL the options leave empty takes its <c>WT15_*</c> variable (an empty variable is not given).</summary>
    internal static void FromEnvironment(WatchTower15Options options)
    {
        options.ApiKey = Fallback(options.ApiKey, "WT15_API_KEY");
        options.MetricsToken = Fallback(options.MetricsToken, "WT15_METRICS_TOKEN");
        options.LogsToken = Fallback(options.LogsToken, "WT15_LOGS_TOKEN");
        options.ApiUrl = Fallback(options.ApiUrl, "WT15_API_URL");
        options.IngestUrl = Fallback(options.IngestUrl, "WT15_INGEST_URL");
    }

    /// <summary>
    /// What the client would refuse, each named (credentials masked), and the client's options with each refused value dropped: a malformed credential
    /// absent, any other refused value at its default.
    /// </summary>
    internal static (WatchTower15ClientOptions Options, IReadOnlyList<string> Problems) Check(WatchTower15Options options, TimeProvider? time = null,
        ILoggerFactory? loggers = null)
    {
        var problems = new List<string>();
        var client = new WatchTower15ClientOptions
        {
            ApiKey = Credential(options.ApiKey, nameof(WatchTower15Options.ApiKey), CredentialFormat.IsApiKey, problems),
            MetricsToken = Credential(options.MetricsToken, nameof(WatchTower15Options.MetricsToken), CredentialFormat.IsMetricsToken, problems),
            LogsToken = Credential(options.LogsToken, nameof(WatchTower15Options.LogsToken), CredentialFormat.IsLogsToken, problems),
            TimeProvider = time ?? TimeProvider.System,
            LoggerFactory = loggers,
            Transport = options.Transport,
        };

        // The other values one by one, each against a client that needs no credential and sends nothing.
        Try(problems, nameof(WatchTower15Options.ApiUrl), options.ApiUrl, o => o.ApiUrl = Url(options.ApiUrl), client);
        Try(problems, nameof(WatchTower15Options.IngestUrl), options.IngestUrl, o => o.IngestUrl = Url(options.IngestUrl), client);
        Try(problems, nameof(WatchTower15Options.Timeout), options.Timeout, o => o.Timeout = options.Timeout!.Value, client);
        Try(problems, nameof(WatchTower15Options.ConnectTimeout), options.ConnectTimeout, o => o.ConnectTimeout = options.ConnectTimeout!.Value, client);
        Try(problems, nameof(WatchTower15Options.MaxRetries), options.MaxRetries, o => o.MaxRetries = options.MaxRetries!.Value, client);
        Try(problems, nameof(WatchTower15Options.AppInfo), options.AppInfo, o => o.AppInfo = options.AppInfo, client);
        return (client, problems);
    }

    private static string? Fallback(string? value, string variable)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var fromEnvironment = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? value : fromEnvironment;
    }

    private static string? Credential(string? value, string option, Func<string, bool> valid, List<string> problems)
    {
        var trimmed = value?.Trim(' ', '\t', '\n', '\r', '\0', '\v');
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (valid(trimmed!))
        {
            return trimmed;
        }

        try
        {
            // The client's own message: the wrong slot named, or the shape refused, the value masked.
            _ = new WatchTower15Client(new WatchTower15ClientOptions
            {
                ApiKey = option == nameof(WatchTower15Options.ApiKey) ? trimmed : null,
                MetricsToken = option == nameof(WatchTower15Options.MetricsToken) ? trimmed : null,
                LogsToken = option == nameof(WatchTower15Options.LogsToken) ? trimmed : null,
                Transport = NoSend.Instance,
            });
            problems.Add($"`{option}` is malformed; it is not used.");
        }
        catch (ClientConfigurationException e)
        {
            problems.Add(e.Message + " It is not used.");
        }

        return null;
    }

    private static Uri? Url(string? text) => string.IsNullOrWhiteSpace(text) ? null : new Uri(text!.Trim(), UriKind.RelativeOrAbsolute);

    /// <summary>Sets one value on a copy of the options and builds a client; a refusal names the option and leaves the value at its default.</summary>
    private static void Try<T>(List<string> problems, string option, T? value, Action<WatchTower15ClientOptions> set, WatchTower15ClientOptions client)
    {
        if (value is null || (value is string text && string.IsNullOrWhiteSpace(text)))
        {
            return;
        }

        var probe = new WatchTower15ClientOptions
        {
            ApiUrl = client.ApiUrl,
            IngestUrl = client.IngestUrl,
            Timeout = client.Timeout,
            ConnectTimeout = client.ConnectTimeout,
            MaxRetries = client.MaxRetries,
            AppInfo = client.AppInfo,
            Transport = NoSend.Instance,
        };
        try
        {
            set(probe);
            _ = new WatchTower15Client(probe);
            set(client);
        }
        catch (Exception e) when (e is ClientConfigurationException or UriFormatException or ArgumentException)
        {
            problems.Add($"`{option}` is refused ({e.Message}); the default is used.");
        }
    }

    private static WatchTower15Client BuildClient(WatchTower15Options options, ILoggerFactory loggers, TimeProvider time, ILogger logger)
    {
        var (client, problems) = Check(options, time, loggers);
        foreach (var problem in problems)
        {
            ProblemLog(logger, problem, null);
        }

        var built = new WatchTower15Client(client);
        var (name, version) = Framework(AppDomain.CurrentDomain.GetAssemblies());
        built.UseFramework(name, version);
        return built;
    }

    /// <summary>
    /// The framework token (D20): <c>aspnetcore/&lt;v&gt;</c> when <c>Microsoft.AspNetCore.Hosting</c> is among the loaded assemblies, else
    /// <c>generic-host/&lt;v&gt;</c> of <c>Microsoft.Extensions.Hosting.Abstractions</c>; each version its informational version up to a <c>+</c>.
    /// </summary>
    internal static (string Name, string Version) Framework(IEnumerable<Assembly> loaded)
    {
        foreach (var assembly in loaded)
        {
            if (assembly.GetName().Name == "Microsoft.AspNetCore.Hosting")
            {
                return ("aspnetcore", VersionOf(assembly));
            }
        }

        return ("generic-host", VersionOf(typeof(IHostedService).Assembly));
    }

    private static string VersionOf(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
        {
            var plus = informational!.IndexOf('+');
            var text = plus >= 0 ? informational.Substring(0, plus) : informational;
            if (text.Length > 0 && text.All(c => char.IsLetterOrDigit(c) || c is '.' or '-'))
            {
                return text;
            }
        }

        return assembly.GetName().Version?.ToString(3) ?? "0";
    }

    private static WatchTower15Aggregator BuildAggregator(WatchTower15Options options, WatchTower15Client client, ILogger logger)
    {
        var metrics = options.Metrics ?? new WatchTower15MetricsOptions();
        var allow = new Dictionary<string, MetricType>(StringComparer.Ordinal);
        foreach (var entry in metrics.AllowList)
        {
            allow[entry.Key] = new MetricType(entry.Value ?? string.Empty);
        }

        var hasToken = Check(options).Options.MetricsToken is not null;
        var defaults = new AggregatorOptions();
        var aggregator = new WatchTower15Aggregator(client, new AggregatorOptions
        {
            AllowList = allow,
            Heartbeat = string.IsNullOrWhiteSpace(metrics.Heartbeat) ? null : metrics.Heartbeat,
            MaxBuckets = metrics.MaxBuckets ?? defaults.MaxBuckets,
            MaxRequests = metrics.MaxRequests ?? defaults.MaxRequests,
            Enabled = hasToken,
        });
        if (hasToken && allow.Count == 0)
        {
            NoKeysLog(logger, null);
        }

        if (aggregator.ConfigProblems.Count > 0)
        {
            AllowListLog(logger, string.Join("; ", aggregator.ConfigProblems), null);
        }

        return aggregator;
    }

    /// <summary>
    /// <see cref="WatchTower15Options.FailFast"/>: each value <see cref="Check"/> refuses fails validation, which <c>ValidateOnStart</c> turns into an
    /// <see cref="OptionsValidationException"/> at the host's start.
    /// </summary>
    internal sealed class FailFastValidator : IValidateOptions<WatchTower15Options>
    {
        public ValidateOptionsResult Validate(string? name, WatchTower15Options options)
        {
            if (options is null || !options.FailFast)
            {
                return ValidateOptionsResult.Skip;
            }

            var problems = Check(options).Problems;
            return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
        }
    }

    /// <summary>A handler that is never called: the probes build clients to read their checks and send nothing.</summary>
    private sealed class NoSend : HttpMessageHandler
    {
        internal static readonly NoSend Instance = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("WatchTower15's configuration check sends nothing.");
    }
}
