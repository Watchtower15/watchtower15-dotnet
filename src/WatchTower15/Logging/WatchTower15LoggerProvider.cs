using System.ComponentModel;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WatchTower15.Ingest;
using WatchTower15.Internal;

namespace WatchTower15.Logging;

/// <summary>
/// An <see cref="ILoggerProvider"/> that sends log records to WatchTower15 log ingest (D19): it maps each record to a line and queues it, sends
/// batches on a task of its own, never blocks on the network, never throws into the application and never logs through itself. Thread-safe: register
/// one (<c>builder.Logging.AddWatchTower15()</c> in a host) and close it at shutdown.
/// </summary>
/// <remarks>
/// <para>
/// A line's <c>message</c> is the formatted message, then, after a space, the state's key-value pairs other than <c>{OriginalFormat}</c> as one JSON
/// object (left out when empty), then, with <see cref="WatchTower15LoggerOptions.IncludeScopes"/>, the scopes as a JSON array, then the exception's
/// <c>ToString()</c> on a new line. <c>logged_at</c> is the time of the call on the client's clock; <c>log_level</c> follows §3.1's map
/// (<c>Trace</c> and <c>Debug</c> to <c>debug</c>, <c>Information</c> to <c>info</c>, then the namesakes); <c>stream_name</c> is
/// <see cref="WatchTower15LoggerOptions.Stream"/>, else the category.
/// </para>
/// <para>
/// The queue holds <see cref="WatchTower15LoggerOptions.QueueCapacity"/> lines; a full queue drops the line and counts <c>overflow</c>. The task sends
/// one push when 1,000 lines or 5,000,000 bytes are queued, or every <see cref="WatchTower15LoggerOptions.FlushInterval"/>, through the shared
/// <see cref="LogShipper"/>, which bounds each push, keeps the process-wide breaker and reports what it could not send once, at <c>Warning</c>,
/// through the client's logger factory. Records of the categories <c>WatchTower15</c> and <c>WatchTower15.*</c>, where the SDK logs, are dropped, so a
/// logger factory that leads back here cannot loop.
/// </para>
/// </remarks>
[ProviderAlias("WatchTower15")]
public sealed class WatchTower15LoggerProvider : ILoggerProvider, ISupportExternalScope, IAsyncDisposable
{
    /// <summary>The lines queued that send at once.</summary>
    internal const int BatchLines = 1000;

    /// <summary>The bytes queued that send at once.</summary>
    internal const long BatchBytes = 5_000_000;

    /// <summary>How long <see cref="Dispose"/> and <see cref="DisposeAsync"/> wait for the final flush.</summary>
    internal static readonly TimeSpan DisposeBound = TimeSpan.FromSeconds(5);

    private readonly LogShipper _shipper;
    private readonly TimeProvider _time;
    private readonly string? _stream;
    private readonly bool _includeScopes;
    private readonly Func<LogLine, LogLine?>? _transform;
    private readonly TimeSpan _interval;
    private readonly Channel<Queued> _queue;
    private readonly object _countsGate = new();
    private readonly Dictionary<string, int> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private long _queuedLines;
    private long _queuedBytes;
    private int _closed;
    private IExternalScopeProvider? _scopes;

    /// <summary>A provider on a client: its log source token, its ingest URL, its clock and its logger factory. Its task starts here.</summary>
    /// <param name="client">The client.</param>
    /// <param name="options">The stream, the scopes, the queue, the interval and the transform; null for the defaults.</param>
    public WatchTower15LoggerProvider(WatchTower15Client client, WatchTower15LoggerOptions? options = null)
        : this(Known(client), options, client.Core?.Time ?? TimeProvider.System, LogBreaker.Process)
    {
    }

    /// <summary>
    /// A provider that resolves its client at its first send, not before: a host builds its logging before its services, and the client's own logger
    /// factory needs this provider (D20). A line logged before then waits in the queue. For WatchTower15's own packages.
    /// </summary>
    /// <param name="client">Answers the client.</param>
    /// <param name="options">The stream, the scopes, the queue, the interval and the transform; null for the defaults.</param>
    /// <param name="timeProvider">The clock of <c>logged_at</c> and the interval: the client's; null for the system's.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public WatchTower15LoggerProvider(Func<WatchTower15Client> client, WatchTower15LoggerOptions? options = null, TimeProvider? timeProvider = null)
        : this(client ?? throw new ArgumentNullException(nameof(client)), options, timeProvider ?? TimeProvider.System, LogBreaker.Process)
    {
    }

    internal WatchTower15LoggerProvider(Func<WatchTower15Client> client, WatchTower15LoggerOptions? options, TimeProvider time, LogBreaker breaker)
    {
        options ??= new WatchTower15LoggerOptions();
        _shipper = new LogShipper(client, breaker);
        _time = time;
        _stream = options.Stream;
        _includeScopes = options.IncludeScopes;
        _transform = options.Transform;
        var interval = options.FlushInterval <= TimeSpan.Zero ? TimeSpan.FromSeconds(5) : options.FlushInterval;
        _interval = TimeSpan.FromTicks(Math.Min(Math.Max(interval.Ticks, TimeSpan.FromSeconds(1).Ticks), TimeSpan.FromSeconds(60).Ticks));
        var capacity = options.QueueCapacity > 0 ? options.QueueCapacity : WatchTower15LoggerOptions.DefaultQueueCapacity;
        QueueCapacity = capacity;
        _queue = Channel.CreateBounded<Queued>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        Looping = !options.ManualFlush;
        _loop = Looping ? LoopAsync(_stop.Token) : Task.CompletedTask;
    }

    /// <summary>Whether the sender task runs (not <see cref="WatchTower15LoggerOptions.ManualFlush"/>).</summary>
    internal bool Looping { get; }

    /// <summary>The queue's capacity in effect.</summary>
    internal int QueueCapacity { get; }

    /// <summary>The interval in effect, clamped.</summary>
    internal TimeSpan Interval => _interval;

    /// <summary>The lines queued now.</summary>
    internal long QueuedLines => Interlocked.Read(ref _queuedLines);

    /// <summary>A logger for a category; the SDK's own categories (<c>WatchTower15</c>, <c>WatchTower15.*</c>) get one that drops every record.</summary>
    /// <param name="categoryName">The category.</param>
    /// <returns>The logger.</returns>
    public ILogger CreateLogger(string categoryName)
        => LogValues.IsOwn(categoryName) ? DroppingLogger.Instance : new Logger(this, categoryName ?? string.Empty);

    /// <summary>The scopes a logger factory shares with its providers, read when <see cref="WatchTower15LoggerOptions.IncludeScopes"/>.</summary>
    /// <param name="scopeProvider">The factory's scope provider.</param>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    /// <summary>Sends the queued lines now, in one push cut into chunks, and answers what was sent and what was not, by reason. Never throws.</summary>
    /// <param name="cancellationToken">Ends the push early; what it did not send is counted.</param>
    /// <returns>The lines sent and the lines not sent, by reason.</returns>
    public Task<LogFlushReport> FlushAsync(CancellationToken cancellationToken = default) => FlushCoreAsync(cancellationToken);

    /// <summary>
    /// Stops the task and sends what is queued, answering what was sent and what was not; a record logged after it is dropped and counted
    /// <c>closed</c>, which a later flush reports. Never throws.
    /// </summary>
    /// <param name="cancellationToken">Ends the final push early (a host's shutdown timeout); what it did not send is counted.</param>
    /// <returns>The lines sent and the lines not sent, by reason.</returns>
    public Task<LogFlushReport> CloseAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _queue.Writer.TryComplete();
            try
            {
                _stop.Cancel();
            }
            catch (Exception)
            {
                // Nothing reaches the application.
            }
        }

        return FlushCoreAsync(cancellationToken);
    }

    /// <summary>Sends what is queued, blocking for at most 5 seconds; after <see cref="CloseAsync"/> it does nothing. Never throws.</summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        try
        {
            using var bound = new CancellationTokenSource(DisposeBound);
            var close = Task.Run(() => CloseAsync(bound.Token), CancellationToken.None);
            close.Wait(DisposeBound);
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }

    /// <summary>Sends what is queued, waiting for at most 5 seconds; after <see cref="CloseAsync"/> it does nothing. Never throws.</summary>
    /// <returns>A task that completes when the final flush has ended or the bound has passed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        try
        {
            using var bound = new CancellationTokenSource(DisposeBound);
            using var wait = new CancellationTokenSource();
            var close = CloseAsync(bound.Token);
            if (await Task.WhenAny(close, Task.Delay(DisposeBound, wait.Token)).ConfigureAwait(false) == close)
            {
                wait.Cancel();
            }
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }

    private static Func<WatchTower15Client> Known(WatchTower15Client client)
    {
        if (client is null)
        {
            throw new ArgumentNullException(nameof(client));
        }

        return () => client;
    }

    private void Count(string reason)
    {
        lock (_countsGate)
        {
            _pending[reason] = (_pending.TryGetValue(reason, out var n) ? n : 0) + 1;
        }
    }

    private Dictionary<string, int>? TakePending()
    {
        lock (_countsGate)
        {
            if (_pending.Count == 0)
            {
                return null;
            }

            var taken = new Dictionary<string, int>(_pending, StringComparer.Ordinal);
            _pending.Clear();
            return taken;
        }
    }

    /// <summary>Queues a line without blocking: a full queue counts <c>overflow</c>, a closed provider <c>closed</c>.</summary>
    private void Enqueue(LogLine line)
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            Count("closed");
            return;
        }

        var size = 64 + Encoding.UTF8.GetByteCount(line.Message ?? string.Empty) + Encoding.UTF8.GetByteCount(line.StreamName ?? string.Empty);
        if (!_queue.Writer.TryWrite(new Queued(line, size)))
        {
            Count(Volatile.Read(ref _closed) != 0 ? "closed" : "overflow");
            return;
        }

        var lines = Interlocked.Increment(ref _queuedLines);
        var bytes = Interlocked.Add(ref _queuedBytes, size);
        if (Looping && (lines >= BatchLines || bytes >= BatchBytes))
        {
            Wake();
        }
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }

    private List<LogLine> Drain()
    {
        var lines = new List<LogLine>();
        while (_queue.Reader.TryRead(out var queued))
        {
            lines.Add(queued.Line);
            Interlocked.Decrement(ref _queuedLines);
            Interlocked.Add(ref _queuedBytes, -queued.Size);
        }

        return lines;
    }

    /// <summary>One flush at a time: what is queued and what was dropped before the queue, through the shipper.</summary>
    private async Task<LogFlushReport> FlushCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Ended before its turn: the lines stay queued for the next flush.
            return new LogFlushReport(0);
        }

        try
        {
            return await _shipper.ShipAsync(Drain(), TakePending(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new LogFlushReport(0);
        }
        finally
        {
            _flushGate.Release();
        }
    }

    /// <summary>
    /// The sender task: a push when woken by a full batch or when the interval passes on the client's clock, each away from the clock's thread, until
    /// <see cref="CloseAsync"/> stops it. A push's failure never ends it.
    /// </summary>
    private async Task LoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using (var cycle = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    var delay = Delay(_interval, cycle.Token);
                    var wake = _wake.WaitAsync(cycle.Token);
                    await Task.WhenAny(delay, wake).ConfigureAwait(false);
                    cycle.Cancel();
                    await Observe(delay).ConfigureAwait(false);
                    await Observe(wake).ConfigureAwait(false);
                }

                if (stop.IsCancellationRequested)
                {
                    return;
                }

                await Task.Run(() => FlushCoreAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A push that throws is already counted; the task goes on.
            }
        }
    }

    private static async Task Observe(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The other one finished first.
        }
    }

    private Task Delay(TimeSpan wait, CancellationToken cancellationToken)
    {
#if NET
        return Task.Delay(wait, _time, cancellationToken);
#else
        return _time.Delay(wait, cancellationToken);
#endif
    }

    /// <summary>A record as a line: D19's message, the level map, the time of the call, the stream, then the transform; null when it drops it.</summary>
    private LogLine? Map<TState>(string category, LogLevel level, TState state, Exception? exception, Func<TState, Exception?, string>? formatter)
    {
        var message = new StringBuilder(formatter is null ? state?.ToString() ?? string.Empty : formatter(state, exception) ?? string.Empty);
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            var json = Json(writer => LogValues.WritePairs(writer, pairs));
            if (json is not null)
            {
                message.Append(' ').Append(json);
            }
        }

        if (_includeScopes && _scopes is { } scopes)
        {
            var json = Json(writer => WriteScopes(writer, scopes));
            if (json is not null)
            {
                message.Append(' ').Append(json);
            }
        }

        if (exception is not null)
        {
            message.Append('\n').Append(exception);
        }

        var line = new LogLine
        {
            Message = message.ToString(),
            LogLevel = LogValues.Level(level),
            StreamName = _stream ?? category,
            LoggedAt = _time.GetUtcNow(),
        };
        return _transform is null ? line : _transform(line);
    }

    /// <summary>The scopes as one array, each scope's pairs an object (<c>{OriginalFormat}</c> left out), any other scope its text; false when none.</summary>
    private static bool WriteScopes(System.Text.Json.Utf8JsonWriter writer, IExternalScopeProvider scopes)
    {
        var any = false;
        scopes.ForEachScope(
            (scope, w) =>
            {
                if (!any)
                {
                    w.WriteStartArray();
                    any = true;
                }

                if (scope is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    if (!LogValues.WritePairs(w, pairs))
                    {
                        w.WriteStartObject();
                        w.WriteEndObject();
                    }
                }
                else
                {
                    LogValues.Write(w, scope?.ToString());
                }
            },
            writer);
        if (any)
        {
            writer.WriteEndArray();
        }

        return any;
    }

    /// <summary>What <paramref name="write"/> wrote, as text; null when it answered false.</summary>
    private static string? Json(Func<System.Text.Json.Utf8JsonWriter, bool> write)
    {
        using var stream = new MemoryStream();
        bool wrote;
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream, LogValues.WriterOptions))
        {
            wrote = write(writer);
        }

        return wrote ? Encoding.UTF8.GetString(stream.ToArray()) : null;
    }

    private readonly struct Queued
    {
        internal Queued(LogLine line, int size)
        {
            Line = line;
            Size = size;
        }

        internal LogLine Line { get; }

        internal int Size { get; }
    }

    /// <summary>A category's logger: maps and queues, never blocks, never throws.</summary>
    private sealed class Logger : ILogger
    {
        private readonly WatchTower15LoggerProvider _provider;
        private readonly string _category;

        internal Logger(WatchTower15LoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            var scopes = _provider._scopes ??= new LoggerExternalScopeProvider();
            return scopes.Push(state);
        }

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            try
            {
                if (_provider.Map(_category, logLevel, state, exception, formatter) is { } line)
                {
                    _provider.Enqueue(line);
                }
            }
            catch (Exception)
            {
                _provider.Count("internal");
            }
        }
    }

    /// <summary>The logger of the SDK's own categories: nothing is enabled, nothing is queued.</summary>
    private sealed class DroppingLogger : ILogger
    {
        internal static readonly DroppingLogger Instance = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }
}
