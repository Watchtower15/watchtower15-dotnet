using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15.Metrics;

/// <summary>A <see cref="WatchTower15Aggregator"/>'s settings (D17): each out of its bounds is clamped, never refused.</summary>
public sealed class AggregatorOptions
{
    /// <summary>
    /// The metric keys the aggregator takes, each with its type (<see cref="MetricType.Count"/> or <see cref="MetricType.Level"/>); null switches the
    /// check off. An entry with an invalid key or another type is left out and named by <see cref="WatchTower15Aggregator.ConfigProblems"/>.
    /// </summary>
    public IReadOnlyDictionary<string, MetricType>? AllowList { get; set; }

    /// <summary>A count key incremented once in every flush run, so a stopped pipe shows as silence; null for none.</summary>
    public string? Heartbeat { get; set; }

    /// <summary>False makes every call a no-op: nothing is stored and nothing is sent.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// True starts no loop task: buckets wait for <see cref="WatchTower15Aggregator.FlushAsync"/> or <see cref="WatchTower15Aggregator.CloseAsync"/>
    /// (AWS Lambda and Azure Functions, where a frozen task sends nothing; tests).
    /// </summary>
    public bool ManualFlush { get; set; }

    /// <summary>The closed minutes kept for sending, 60 by default, clamped from 2 to 1,440; older ones are dropped.</summary>
    public int MaxBuckets { get; set; } = HouseData.Aggregator.MaxBuckets;

    /// <summary>The most requests one flush run makes, 10 by default, clamped from 1 to 60.</summary>
    public int MaxRequests { get; set; } = HouseData.Aggregator.MaxRequests;

    /// <summary>The time one request may take, 3 seconds by default, clamped from 0.5 to 10 seconds; a flush never retries.</summary>
    public TimeSpan Timeout { get; set; } = HouseData.Aggregator.Timeout;
}
