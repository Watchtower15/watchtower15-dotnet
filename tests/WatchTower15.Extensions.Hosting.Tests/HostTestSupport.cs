using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WatchTower15.Tests.Support;
using Xunit;

// The tests set WT15_* variables and the process-wide log breaker is shared: one test at a time.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]

namespace WatchTower15.Extensions.Hosting.Tests;

/// <summary>What the host tests share: answers, bodies, a capturing provider and the variables they set.</summary>
internal static class HostTestSupport
{
    internal static readonly string[] Variables = { "WT15_API_KEY", "WT15_METRICS_TOKEN", "WT15_LOGS_TOKEN", "WT15_API_URL", "WT15_INGEST_URL" };

    internal static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static byte[] Gunzip(byte[] body)
    {
        using var input = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    internal static JsonElement Body(RecordedRequest request) => JsonDocument.Parse(Gunzip(request.Body)).RootElement;

    /// <summary>Ingest's success for a metric or log push; a JSON <c>me</c> answer for the API.</summary>
    internal static HttpResponseMessage Answer(RecordedRequest request)
    {
        if (request.Url.AbsolutePath.EndsWith("/me", StringComparison.Ordinal))
        {
            return RecordingHandler.Json(200, Me);
        }

        var body = Body(request);
        return body.TryGetProperty("points", out var points)
            ? RecordingHandler.Json(202, $"{{\"status\":\"success\",\"data\":{{\"accepted\":true,\"points\":{points.GetArrayLength()},\"batch_id\":\"m\",\"rejected\":{{}}}}}}")
            : RecordingHandler.Json(202, $"{{\"status\":\"success\",\"data\":{{\"accepted\":true,\"lines\":{body.GetProperty("lines").GetArrayLength()},\"batch_id\":\"l\"}}}}");
    }

    internal const string Me = "{\"data\":{\"key\":{\"uuid\":\"k-1\",\"name\":\"ci\",\"redacted_key\":\"wt15ak_…abcd\",\"last_four\":\"abcd\",\"scopes\":[\"servers:read\"],"
        + "\"effective_scopes\":[\"servers:read\"],\"created_at\":1798761600000,\"expires_at\":1830297600000},"
        + "\"organisation\":{\"uuid\":\"o-1\",\"name\":\"Acme\"},\"user\":{\"uuid\":\"u-1\",\"name\":\"Ada\",\"email\":\"ada@example.test\",\"roles\":[]}}}";

    /// <summary>Clears every <c>WT15_*</c> variable, then sets the given ones; disposing restores them.</summary>
    internal static IDisposable Environment(params (string Name, string? Value)[] values)
    {
        var saved = Variables.ToDictionary(v => v, System.Environment.GetEnvironmentVariable);
        foreach (var name in Variables)
        {
            System.Environment.SetEnvironmentVariable(name, null);
        }

        foreach (var (name, value) in values)
        {
            System.Environment.SetEnvironmentVariable(name, value);
        }

        return new Restore(saved);
    }

    private sealed class Restore : IDisposable
    {
        private readonly Dictionary<string, string?> _saved;

        internal Restore(Dictionary<string, string?> saved) => _saved = saved;

        public void Dispose()
        {
            foreach (var entry in _saved)
            {
                System.Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }
        }
    }
}

/// <summary>A logger provider that keeps every record: category, level and message.</summary>
internal sealed class CapturingProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<(string Category, LogLevel Level, string Message)> _records = new();

    internal IReadOnlyList<(string Category, LogLevel Level, string Message)> Records => _records.ToArray();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _records);

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<(string, LogLevel, string)> _records;

        internal Logger(string category, ConcurrentQueue<(string, LogLevel, string)> records)
        {
            _category = category;
            _records = records;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _records.Enqueue((_category, logLevel, formatter(state, exception)));
    }
}
