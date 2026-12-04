using WatchTower15.Ingest;
using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15.Metrics;

public partial class WatchTower15Aggregator
{
    /// <summary>The most points one request carries.</summary>
    private const int ChunkPoints = 1000;

    /// <summary>
    /// Sends the closed minutes now, oldest first, and with <paramref name="final"/> the open minute too, and answers the run's report at once. A run
    /// already in flight makes this one report <c>locked</c>; a disabled or closed aggregator sends nothing and reports <c>disabled</c>.
    /// </summary>
    /// <param name="final">Also send the open minute (before a serverless handler returns).</param>
    /// <param name="cancellationToken">Ends the run early; what it did not send is kept.</param>
    /// <returns>What the run did.</returns>
    public virtual Task<FlushReport> FlushAsync(bool final = false, CancellationToken cancellationToken = default)
        => Volatile.Read(ref _closed) != 0 ? Task.FromResult(Disabled()) : RunAsync(final, waitForRun: false, cancellationToken);

    /// <summary>Stops the loop and runs a final flush, which sends the open minute too; later increments, gauges and flushes do nothing.</summary>
    /// <param name="cancellationToken">Ends the final run early; what it did not send is lost with the process.</param>
    /// <returns>The final flush's report.</returns>
    public virtual async Task<FlushReport> CloseAsync(CancellationToken cancellationToken = default)
    {
        var mine = new TaskCompletionSource<FlushReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Interlocked.CompareExchange(ref _closing, mine, null);
        if (first is not null)
        {
            return await first.Task.ConfigureAwait(false);
        }

        Volatile.Write(ref _closed, 1);
        _stop.Cancel();
        await _loop.ConfigureAwait(false);
        mine.SetResult(await RunAsync(final: true, waitForRun: true, cancellationToken).ConfigureAwait(false));
        return await mine.Task.ConfigureAwait(false);
    }

    private FlushReport Disabled() => new("disabled", configProblems: _problems);

    /// <summary>One run: the run lock (taken at once, or waited for by <see cref="CloseAsync"/>), the work, the counters read, the report.</summary>
    private async Task<FlushReport> RunAsync(bool final, bool waitForRun, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return Disabled();
        }

        if (waitForRun)
        {
            await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (!_run.Wait(0, CancellationToken.None))
        {
            return new FlushReport("locked", errors: TakeErrors(), configProblems: _problems);
        }

        var run = new FlushRun();
        try
        {
            await WorkAsync(run, final, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            run.Stop = "internal";
            Count("internal");
        }
        finally
        {
            _run.Release();
        }

        return new FlushReport("flushed", run.BucketsSent, run.BucketsEmpty, 0, 0, run.Requests, run.Points, run.Rejected, run.Stop, TakeErrors(),
            _problems, run.HeartbeatAdded);
    }

    /// <summary>The heartbeat, then each minute after the last one flushed, oldest first: the closed ones, and with a final run the open one.</summary>
    private async Task WorkAsync(FlushRun run, bool final, CancellationToken cancellationToken)
    {
        var startedAt = Now();
        var current = Minute(startedAt);
        if (_heartbeat is not null)
        {
            lock (_gate)
            {
                var bucket = BucketOf(current);
                bucket.Counts[_heartbeat] = (bucket.Counts.TryGetValue(_heartbeat, out var n) ? n : 0) + 1;
            }

            run.HeartbeatAdded = true;
        }

        long? last;
        lock (_gate)
        {
            last = _lastFlushed;
        }

        var closedNewest = Minute(startedAt - 60 - _closeGrace);
        var newest = final ? current : closedNewest;
        var from = current - _maxBuckets;
        if (last is { } flushed && flushed + 1 > from)
        {
            from = flushed + 1;
        }

        for (var minute = from; minute <= newest; minute++)
        {
            var points = Points(minute);
            if (points.Count == 0)
            {
                Forget(minute, closed: minute <= closedNewest);
                run.BucketsEmpty++;
                continue;
            }

            for (var index = 0; index * ChunkPoints < points.Count; index++)
            {
                var chunk = points.Skip(index * ChunkPoints).Take(ChunkPoints).ToArray();
                run.Requests++;
                IngestResult result;
                try
                {
                    result = await _client.Ingest.Metrics.PushAsync(chunk, new RequestOptions { MaxRetries = 0, Timeout = _timeout }, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    run.Stop = "internal";
                    Count("internal");
                    return;
                }

                run.Points += result.Count;
                foreach (var reason in result.Rejected.Where(r => r.Value > 0))
                {
                    run.Rejected[reason.Key.ToString()] = (run.Rejected.TryGetValue(reason.Key.ToString(), out var n) ? n : 0) + reason.Value;
                }
            }

            Forget(minute, closed: minute <= closedNewest);
            run.BucketsSent++;
        }
    }

    /// <summary>
    /// A minute's points sorted by key (ordinal): a count's sum when not 0, typed by the allow-list or <c>count</c>; a level's last value, typed by the
    /// allow-list or <c>level</c>; <c>recorded_at</c> the minute's start. A key both counted and gauged sends its count and counts
    /// <c>type_conflict</c>.
    /// </summary>
    private List<MetricPoint> Points(long minute)
    {
        Dictionary<string, long> counts;
        Dictionary<string, double> levels;
        lock (_gate)
        {
            if (!_buckets.TryGetValue(minute, out var bucket))
            {
                return new List<MetricPoint>();
            }

            counts = new Dictionary<string, long>(bucket.Counts, StringComparer.Ordinal);
            levels = new Dictionary<string, double>(bucket.Levels, StringComparer.Ordinal);
        }

        var at = DateTimeOffset.FromUnixTimeMilliseconds(minute * 60_000);
        var byKey = new SortedDictionary<string, MetricPoint>(StringComparer.Ordinal);
        foreach (var count in counts.Where(c => c.Value != 0))
        {
            byKey[count.Key] = new MetricPoint { Metric = count.Key, Value = count.Value, MetricType = TypeOf(count.Key, MetricType.Count), RecordedAt = at };
        }

        foreach (var level in levels)
        {
            if (counts.ContainsKey(level.Key))
            {
                Count("type_conflict");
                continue;
            }

            byKey[level.Key] = new MetricPoint { Metric = level.Key, Value = level.Value, MetricType = TypeOf(level.Key, MetricType.Level), RecordedAt = at };
        }

        return byKey.Values.ToList();
    }

    private MetricType TypeOf(string key, MetricType fallback) => _allow is not null && _allow.TryGetValue(key, out var listed) ? listed : fallback;

    /// <summary>Drops a minute's bucket once sent; a closed minute becomes the last one flushed, an open one counts a send.</summary>
    private void Forget(long minute, bool closed)
    {
        lock (_gate)
        {
            _buckets.Remove(minute);
            if (closed)
            {
                _lastFlushed = minute;
            }
            else
            {
                _openSent[minute] = (_openSent.TryGetValue(minute, out var n) ? n : 0) + 1;
            }
        }
    }

    /// <summary>What one run did, folded into its <see cref="FlushReport"/>.</summary>
    private sealed class FlushRun
    {
        internal int BucketsSent { get; set; }

        internal int BucketsEmpty { get; set; }

        internal int Requests { get; set; }

        internal long Points { get; set; }

        internal Dictionary<string, long> Rejected { get; } = new(StringComparer.Ordinal);

        internal string? Stop { get; set; }

        internal bool HeartbeatAdded { get; set; }
    }
}
