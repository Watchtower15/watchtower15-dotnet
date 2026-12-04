namespace WatchTower15.Internal;

/// <summary>
/// The log shipper's stops and holds, per process and logs token hash (D19; PHP's <c>InMemoryBreakerStore</c>, Go's <c>internal/breaker</c>), on epoch
/// milliseconds the caller reads from its client's clock: a stop opened by the log volume limit or a hold after a failure keeps lines from being sent
/// until it ends, and when it has ended one flush is let through as a probe. It also remembers when each standing condition was last reported. Every
/// provider and sink on one token shares <see cref="Process"/>.
/// </summary>
internal sealed class LogBreaker
{
    /// <summary>The longest a stop or a hold lasts, and how often a standing condition is reported again.</summary>
    internal const long HourMs = 3_600_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _reported = new(StringComparer.Ordinal);

    /// <summary>The process-wide store every shipper uses unless a test gives its own.</summary>
    internal static LogBreaker Process { get; } = new();

    /// <summary>
    /// Whether lines may be sent for <paramref name="hash"/> now, atomically: an entry that has not ended answers its reason (<c>volume_limit</c>, else
    /// <c>held</c>) and nothing is written; an entry that has ended is replaced, when <paramref name="probe"/>, by a probe ending
    /// <paramref name="probeMs"/> from now (so a second flush meanwhile waits), and its end is answered for <see cref="Clear"/>.
    /// </summary>
    internal Admission Admit(string hash, long nowMs, bool probe, long probeMs)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(hash, out var entry))
            {
                return new Admission(null, null);
            }

            // An entry ending more than an hour ahead is read as ending in an hour (PHP's read()).
            if (entry.UntilMs > nowMs + HourMs)
            {
                entry = new Entry(nowMs + HourMs, entry.Reason);
                _entries[hash] = entry;
            }

            if (entry.UntilMs > nowMs)
            {
                return new Admission(entry.Reason == "volume_limit" ? "volume_limit" : "held", null);
            }

            if (!probe)
            {
                return new Admission(null, null);
            }

            var probeUntil = nowMs + probeMs;
            _entries[hash] = new Entry(probeUntil, entry.Reason);
            return new Admission(null, probeUntil);
        }
    }

    /// <summary>Opens a stop or hold until <paramref name="untilMs"/>, capped at an hour from now; never shortens an entry that ends later.</summary>
    internal void Open(string hash, long untilMs, string reason, long nowMs)
    {
        untilMs = Math.Min(untilMs, nowMs + HourMs);
        lock (_gate)
        {
            if (_entries.TryGetValue(hash, out var current) && current.UntilMs > untilMs)
            {
                return;
            }

            _entries[hash] = new Entry(untilMs, reason);
        }
    }

    /// <summary>Removes the entry only while it is still the probe ending at <paramref name="probeUntilMs"/>: a stop or hold opened meanwhile stays.</summary>
    internal void Clear(string hash, long probeUntilMs)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(hash, out var entry) && entry.UntilMs == probeUntilMs)
            {
                _entries.Remove(hash);
            }
        }
    }

    /// <summary>
    /// Whether a standing reason is due for a report for <paramref name="key"/> (never reported, or not within the hour), marking it reported now when
    /// it is.
    /// </summary>
    internal bool TakeReport(string key, string reason, long nowMs)
    {
        var at = key + "|" + reason;
        lock (_gate)
        {
            if (_reported.TryGetValue(at, out var last) && nowMs - last < HourMs)
            {
                return false;
            }

            _reported[at] = nowMs;
            return true;
        }
    }

    /// <summary>Forgets every stop, hold and report: a test or a conformance scenario starts with none.</summary>
    internal void Reset()
    {
        lock (_gate)
        {
            _entries.Clear();
            _reported.Clear();
        }
    }

    /// <summary>What <see cref="Admit"/> found: the reason lines wait, or null; and the probe written, or null.</summary>
    internal readonly struct Admission
    {
        internal Admission(string? waitReason, long? probeUntilMs)
        {
            WaitReason = waitReason;
            ProbeUntilMs = probeUntilMs;
        }

        /// <summary><c>volume_limit</c> or <c>held</c> while a stop or hold has not ended; null when lines may be sent.</summary>
        internal string? WaitReason { get; }

        /// <summary>The end of the probe written for this flush, or null.</summary>
        internal long? ProbeUntilMs { get; }
    }

    private readonly struct Entry
    {
        internal Entry(long untilMs, string reason)
        {
            UntilMs = untilMs;
            Reason = reason;
        }

        internal long UntilMs { get; }

        internal string Reason { get; }
    }
}
