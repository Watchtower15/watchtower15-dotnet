namespace WatchTower15.Internal;

/// <summary>The five <c>WT15_*</c> variables read into options (D6): an empty one (after PHP's trim) is not given.</summary>
internal static class EnvironmentOptions
{
    /// <summary>The variables, in PHP's order.</summary>
    internal static readonly string[] Variables = { "WT15_API_KEY", "WT15_METRICS_TOKEN", "WT15_LOGS_TOKEN", "WT15_API_URL", "WT15_INGEST_URL" };

    /// <summary>Options holding each variable that is set and not blank; the rest at their defaults.</summary>
    internal static WatchTower15ClientOptions Read()
    {
        return new WatchTower15ClientOptions
        {
            ApiKey = Value("WT15_API_KEY"),
            MetricsToken = Value("WT15_METRICS_TOKEN"),
            LogsToken = Value("WT15_LOGS_TOKEN"),
            ApiUrl = Url("WT15_API_URL", "ApiUrl"),
            IngestUrl = Url("WT15_INGEST_URL", "IngestUrl"),
        };
    }

    private static string? Value(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return value is null || value.Trim(Credentials.Whitespace).Length == 0 ? null : value;
    }

    private static Uri? Url(string variable, string option)
    {
        var value = Value(variable);
        if (value is null)
        {
            return null;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.RelativeOrAbsolute, out var url))
        {
            throw new ClientConfigurationException($"`{option}` ({variable}) is not a URL.");
        }

        return url;
    }
}
