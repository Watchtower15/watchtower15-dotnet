using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace WatchTower15.Tests.Support;

/// <summary>
/// A <see cref="FakeTimeProvider"/> that records each finite wait asked of it, moves its time by it and fires the timer at once, so a retry's wait
/// is read exactly and no test sleeps (the conformance runner's recording clock, D25).
/// </summary>
internal sealed class RecordingClock : FakeTimeProvider
{
    internal RecordingClock()
        : base(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000))
    {
    }

    internal ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        if (dueTime != Timeout.InfiniteTimeSpan && dueTime >= TimeSpan.Zero)
        {
            Waits.Enqueue(dueTime);
            Advance(dueTime);
        }

        return timer;
    }
}

/// <summary>A logger factory that keeps every record: its category, level and message.</summary>
internal sealed class CapturingLoggerFactory : ILoggerFactory
{
    private readonly ConcurrentQueue<(string Category, LogLevel Level, string Message)> _records = new();
    private readonly ConcurrentQueue<(string Category, LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Pairs)> _entries = new();

    internal IReadOnlyList<(string Category, LogLevel Level, string Message)> Records => _records.ToArray();

    /// <summary>Every record with its state's key-value pairs (empty when the state holds none).</summary>
    internal IReadOnlyList<(string Category, LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Pairs)> Entries => _entries.ToArray();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _records, _entries);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<(string, LogLevel, string)> _records;
        private readonly ConcurrentQueue<(string, LogLevel, string, IReadOnlyDictionary<string, object?>)> _entries;

        internal Logger(string category, ConcurrentQueue<(string, LogLevel, string)> records,
            ConcurrentQueue<(string, LogLevel, string, IReadOnlyDictionary<string, object?>)> entries)
        {
            _category = category;
            _records = records;
            _entries = entries;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            _records.Enqueue((_category, logLevel, message));
            var pairs = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> list)
            {
                foreach (var pair in list)
                {
                    pairs[pair.Key] = pair.Value;
                }
            }

            _entries.Enqueue((_category, logLevel, message, pairs));
        }
    }
}
