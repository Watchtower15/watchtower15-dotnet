using System.Globalization;
using WatchTower15.Metrics;

namespace WatchTower15.Testing;

/// <summary>
/// A <see cref="WatchTower15Aggregator"/> for tests (D22): it records every <see cref="Increment"/> and <see cref="Gauge"/> and sends nothing, so code
/// that counts can be asserted on with no client. Thread-safe. Assertions throw <see cref="InvalidOperationException"/>.
/// </summary>
public class FakeAggregator : WatchTower15Aggregator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _increments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _gauges = new(StringComparer.Ordinal);

    /// <summary>A recording aggregator.</summary>
    public FakeAggregator()
    {
    }

    /// <summary>Always enabled.</summary>
    public override bool IsEnabled => true;

    /// <summary>Each key's sum of increments.</summary>
    public IReadOnlyDictionary<string, long> Increments
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, long>(_increments, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>Each key's last gauge.</summary>
    public IReadOnlyDictionary<string, double> Gauges
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, double>(_gauges, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>Records the increment; never checks or throws, as the real one.</summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="by">The amount.</param>
    public override void Increment(string key, long by = 1)
    {
        if (key is null)
        {
            return;
        }

        lock (_gate)
        {
            _increments[key] = (_increments.TryGetValue(key, out var sum) ? sum : 0) + by;
        }
    }

    /// <summary>Records the gauge.</summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="value">The level.</param>
    public override void Gauge(string key, double value)
    {
        if (key is null)
        {
            return;
        }

        lock (_gate)
        {
            _gauges[key] = value;
        }
    }

    /// <summary>Sends nothing: a <c>flushed</c> report with nothing sent.</summary>
    /// <param name="final">Ignored.</param>
    /// <param name="cancellationToken">Ignored.</param>
    /// <returns>The report.</returns>
    public override Task<FlushReport> FlushAsync(bool final = false, CancellationToken cancellationToken = default) => Task.FromResult(new FlushReport("flushed"));

    /// <summary>Sends nothing: a <c>flushed</c> report with nothing sent; the recordings stay readable.</summary>
    /// <param name="cancellationToken">Ignored.</param>
    /// <returns>The report.</returns>
    public override Task<FlushReport> CloseAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FlushReport("flushed"));

    /// <summary>Throws unless the key was incremented, and, with <paramref name="by"/>, by exactly that sum.</summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="by">The sum expected; null for any.</param>
    public void AssertIncremented(string key, long? by = null)
    {
        var found = Increments.TryGetValue(key, out var sum);
        if (!found || (by is { } expected && sum != expected))
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "Expected {0} to be incremented{1}; it was {2}.",
                key,
                by is { } b ? " by " + b.ToString(CultureInfo.InvariantCulture) : string.Empty,
                found ? "by " + sum.ToString(CultureInfo.InvariantCulture) : "not"));
        }
    }

    /// <summary>Throws if the key was incremented.</summary>
    /// <param name="key">The metric's key.</param>
    public void AssertNotIncremented(string key)
    {
        if (Increments.TryGetValue(key, out var sum))
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Expected {0} not to be incremented; it was by {1}.", key, sum));
        }
    }

    /// <summary>Throws unless the gauge was set, and, with <paramref name="value"/>, last to that value.</summary>
    /// <param name="key">The metric's key.</param>
    /// <param name="value">The level expected; null for any.</param>
    public void AssertGaugeSet(string key, double? value = null)
    {
        var found = Gauges.TryGetValue(key, out var last);
        if (!found || (value is { } expected && !last.Equals(expected)))
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "Expected gauge {0} to be set{1}; it was {2}.",
                key,
                value is { } v ? " to " + v.ToString(CultureInfo.InvariantCulture) : string.Empty,
                found ? "set to " + last.ToString(CultureInfo.InvariantCulture) : "not set"));
        }
    }

    /// <summary>Throws if anything was incremented or gauged.</summary>
    public void AssertNothingRecorded()
    {
        var increments = Increments;
        var gauges = Gauges;
        if (increments.Count > 0 || gauges.Count > 0)
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "Expected nothing to be recorded; {0} increment key(s) and {1} gauge key(s) were: {2}.",
                increments.Count,
                gauges.Count,
                string.Join(", ", increments.Keys.Concat(gauges.Keys))));
        }
    }
}
