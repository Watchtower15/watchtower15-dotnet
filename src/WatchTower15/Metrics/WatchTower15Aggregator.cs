using Microsoft.Extensions.Logging;
using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15.Metrics;

/// <summary>
/// Sums counts and keeps the last level of each metric key per minute, in memory, and sends the closed minutes to custom-metric ingest on a task of
/// its own (D17, D18; PHP's <c>Metrics\Aggregator</c>). Thread-safe: build one at start-up and share it.
/// </summary>
/// <remarks>
/// <see cref="Increment"/> and <see cref="Gauge"/> take a lock and touch a dictionary: they never block on I/O and never throw; what they refuse is
/// counted and read by the next <see cref="FlushReport"/>. The task starts at construction (unless <see cref="AggregatorOptions.ManualFlush"/>), so
/// the heartbeat flows before the first increment, and wakes at second 5 of every minute, through the client's <see cref="TimeProvider"/>, to send
/// the closed minutes. <see cref="CloseAsync"/> stops it and sends the open minute too; <see cref="DisposeAsync"/> is <see cref="CloseAsync"/>
/// bounded at 10 seconds, <see cref="Dispose()"/> blocks for at most 5. A crash loses what is in memory, up to a minute of counts.
/// Serverless (AWS Lambda, Azure Functions): set <see cref="AggregatorOptions.ManualFlush"/> and call <c>FlushAsync(final: true)</c> before
/// returning. Every member is virtual and the protected constructor serves mocking (D22).
/// </remarks>
public partial class WatchTower15Aggregator
{
    /// <summary>The category of the aggregator's own logs (under <c>WatchTower15</c>, which the SDK's log provider drops: D19).</summary>
    internal const string LogCategory = "WatchTower15.Metrics";

    private const int MaxKeyLength = 100;

    private readonly WatchTower15Client _client;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string _instance;
    private readonly Dictionary<string, MetricType>? _allow;
    private readonly string? _heartbeat;
    private readonly bool _enabled;
    private readonly int _maxBuckets;
    private readonly int _maxRequests;
    private readonly TimeSpan _timeout;
    private readonly IReadOnlyList<string> _problems;
    private readonly long _closeGrace;

    private readonly object _gate = new();
    private readonly Dictionary<long, Bucket> _buckets = new();
    private readonly SortedDictionary<string, long> _errors = new(StringComparer.Ordinal);
    private readonly Dictionary<long, int> _openSent = new();
    private long? _lastFlushed;

    private readonly SemaphoreSlim _run = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private int _closed;
    private TaskCompletionSource<FlushReport>? _closing;

    /// <summary>An aggregator on a client's metric token (or its provider, resolved only when sending) and clock; its task starts here.</summary>
    /// <param name="client">The client: its metric source token, its ingest URL, its <see cref="TimeProvider"/> and its logger factory.</param>
    /// <param name="options">The allow-list, the heartbeat and the bounds; null for the defaults.</param>
    public WatchTower15Aggregator(WatchTower15Client client, AggregatorOptions? options = null)
    {
        if (client is null)
        {
            throw new ArgumentNullException(nameof(client));
        }

        options ??= new AggregatorOptions();
        var house = HouseData.Aggregator;
        _client = client;
        _time = client.Core.Time;
        _logger = client.Core.LoggerFactory.CreateLogger(LogCategory);
        _instance = IngestWire.RandomHex(16);
        _enabled = options.Enabled;
        _maxBuckets = Math.Min(Math.Max(options.MaxBuckets, house.MaxBucketsMin), house.MaxBucketsMax);
        _maxRequests = Math.Min(Math.Max(options.MaxRequests, house.MaxRequestsMin), house.MaxRequestsMax);
        _timeout = TimeSpan.FromTicks(Math.Min(Math.Max(options.Timeout.Ticks, TimeSpan.FromMilliseconds(500).Ticks), TimeSpan.FromSeconds(10).Ticks));
        _closeGrace = (long)house.CloseGrace.TotalSeconds;

        var problems = new List<string>();
        if (options.AllowList is { } allowList)
        {
            _allow = new Dictionary<string, MetricType>(StringComparer.Ordinal);
            foreach (var entry in allowList)
            {
                if (!ValidKey(entry.Key))
                {
                    problems.Add($"allow-list entry `{entry.Key}` has an invalid key and is disabled");
                }
                else if (entry.Value != MetricType.Count && entry.Value != MetricType.Level)
                {
                    problems.Add($"allow-list entry `{entry.Key}` has a type that is not count or level and is disabled");
                }
                else
                {
                    _allow[entry.Key] = entry.Value;
                }
            }
        }

        if (options.Heartbeat is { } heartbeat)
        {
            if (ValidKey(heartbeat))
            {
                _heartbeat = heartbeat;
            }
            else
            {
                problems.Add($"the heartbeat key `{heartbeat}` is invalid and the heartbeat is disabled");
            }
        }

        problems.Sort(StringComparer.Ordinal);
        _problems = problems.AsReadOnly();
        Looping = _enabled && !options.ManualFlush;
        _loop = Looping ? LoopAsync(_stop.Token) : Task.CompletedTask;
    }

    /// <summary>For mocking: a substitute answers its own members.</summary>
    protected WatchTower15Aggregator()
    {
        _client = null!;
        _time = TimeProvider.System;
        _logger = null!;
        _instance = string.Empty;
        _problems = Array.Empty<string>();
        _loop = Task.CompletedTask;
    }

    /// <summary>
    /// The allow-list entries and the heartbeat key the aggregator refused at construction, and why (a bad key, a type other than <c>count</c> or
    /// <c>level</c>), so a misspelt entry is a message rather than silence; the good entries work.
    /// </summary>
    public virtual IReadOnlyList<string> ConfigProblems => _problems;

    /// <summary>Whether the aggregator stores and sends (<see cref="AggregatorOptions.Enabled"/>).</summary>
    public virtual bool IsEnabled => _enabled;

    /// <summary>Whether the loop task runs (enabled, not <see cref="AggregatorOptions.ManualFlush"/>).</summary>
    internal bool Looping { get; }

    /// <summary>This aggregator's instance id, 16 random bytes in hex: part of every frozen key, so two aggregators never share one.</summary>
    internal string InstanceId => _instance;

    /// <summary>
    /// Adds <paramref name="by"/> to the count of <paramref name="key"/> in the current minute. A key that is not 1 to 100 characters of letters,
    /// digits, <c>.</c>, <c>_</c> and <c>-</c> starting with a letter or digit, a negative <paramref name="by"/> and a key the allow-list does not
    /// hold as a count are refused and counted (<c>invalid_key</c>, <c>negative_count</c>, <c>not_allowed</c>); 0 is ignored. Never blocks on I/O,
    /// never throws.
    /// </summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="by">The amount, 1 by default.</param>
    public virtual void Increment(string key, long by = 1)
    {
        if (!_enabled || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        try
        {
            if (!ValidKey(key))
            {
                Count("invalid_key");
            }
            else if (by < 0)
            {
                Count("negative_count");
            }
            else if (by > 0 && !Allowed(key, MetricType.Count))
            {
                Count("not_allowed");
            }
            else if (by > 0)
            {
                Store(key, bucket => bucket.Counts[key] = (bucket.Counts.TryGetValue(key, out var sum) ? sum : 0) + by);
            }
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }

    /// <summary>
    /// Sets the level of <paramref name="key"/> in the current minute; the minute's last value is sent. A key refused as <see cref="Increment"/>
    /// refuses it, a value that is not finite (<c>invalid_value</c>) and a key the allow-list does not hold as a level (<c>not_allowed</c>) are
    /// counted and ignored. A key both incremented and gauged in one minute sends its count and counts <c>type_conflict</c>. Never blocks on I/O,
    /// never throws.
    /// </summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="value">The level.</param>
    public virtual void Gauge(string key, double value)
    {
        if (!_enabled || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        try
        {
            if (!ValidKey(key))
            {
                Count("invalid_key");
            }
            else if (double.IsNaN(value) || double.IsInfinity(value))
            {
                Count("invalid_value");
            }
            else if (!Allowed(key, MetricType.Level))
            {
                Count("not_allowed");
            }
            else
            {
                Store(key, bucket => bucket.Levels[key] = value);
            }
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }

    /// <summary>A metric key: 1 to 100 characters of letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, the first a letter or digit (PHP's pattern).</summary>
    internal static bool ValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key!.Length > MaxKeyLength)
        {
            return false;
        }

        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            var alphanumeric = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9');
            if (!alphanumeric && (i == 0 || c is not ('.' or '_' or '-')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The minute a time falls in, as whole minutes since the epoch.</summary>
    private static long Minute(long unixSeconds) => (long)Math.Floor(unixSeconds / 60d);

    private long Now() => _time.GetUtcNow().ToUnixTimeSeconds();

    private bool Allowed(string key, MetricType type)
    {
        if (_allow is null || (type == MetricType.Count && key == _heartbeat))
        {
            return true;
        }

        return _allow.TryGetValue(key, out var listed) && listed == type;
    }

    /// <summary>Changes the current minute's bucket under the lock; a write that lands after its minute closed counts <c>late_write</c>.</summary>
    private void Store(string key, Action<Bucket> change)
    {
        var minute = Minute(Now());
        lock (_gate)
        {
            change(BucketOf(minute));
        }

        if (Now() >= ((minute + 1) * 60) + _closeGrace)
        {
            Count("late_write");
        }
    }

    private Bucket BucketOf(long minute)
    {
        if (!_buckets.TryGetValue(minute, out var bucket))
        {
            bucket = new Bucket();
            _buckets[minute] = bucket;
        }

        return bucket;
    }

    private void Count(string reason)
    {
        lock (_gate)
        {
            _errors[reason] = (_errors.TryGetValue(reason, out var n) ? n : 0) + 1;
        }
    }

    /// <summary>Reads and resets the error counters.</summary>
    private Dictionary<string, long> TakeErrors()
    {
        lock (_gate)
        {
            var taken = new Dictionary<string, long>(_errors, StringComparer.Ordinal);
            _errors.Clear();
            return taken;
        }
    }

    /// <summary>
    /// The loop (D18): waits until second 5 of the next minute on the client's clock, runs a flush of the closed minutes away from the clock's
    /// thread, and again, until <see cref="CloseAsync"/> stops it. A run's failure never ends it.
    /// </summary>
    private async Task LoopAsync(CancellationToken stop)
    {
        while (true)
        {
            var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            var next = (((long)Math.Floor(now / 60_000d) + 1) * 60_000) + (_closeGrace * 1000);
            try
            {
                await _client.Pipeline.DelayAsync(TimeSpan.FromMilliseconds(next - now), stop).ConfigureAwait(false);
                await Task.Run(() => RunAsync(final: false, waitForRun: false, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // A run that throws is already counted; the loop goes on.
            }
        }
    }

    /// <summary>One minute's counts and levels.</summary>
    private sealed class Bucket
    {
        internal Dictionary<string, long> Counts { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, double> Levels { get; } = new(StringComparer.Ordinal);
    }
}
