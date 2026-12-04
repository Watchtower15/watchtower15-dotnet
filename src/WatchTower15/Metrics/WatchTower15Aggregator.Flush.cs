using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15.Metrics;

public partial class WatchTower15Aggregator
{
    /// <summary>The most points one request carries.</summary>
    private const int ChunkPoints = 1000;

    private static readonly Action<ILogger, string, string, string, string, int, long, Exception?> AttentionLog =
        LoggerMessage.Define<string, string, string, string, int, long>(
            LogLevel.Warning,
            new EventId(3, "MetricsFlush"),
            "WatchTower15 metrics flush needs attention: stop reason {StopReason}; errors {Errors}; rejected {Rejected}; config problems {ConfigProblems}; "
            + "{Requests} requests, {Points} points.");

    /// <summary>A chunk's outcome that lets the run go on; any other is the reason it stops.</summary>
    private const string Done = "done";

    private const string Dropped = "dropped";

    /// <summary>
    /// Sends the closed minutes now, oldest first, and with <paramref name="final"/> the open minute too, and answers the run's report. A run already
    /// in flight makes this one report <c>locked</c>; a disabled or closed aggregator sends nothing and reports <c>disabled</c>. Never throws: a
    /// failure is in the report (and one <c>Warning</c> log record), and what was not sent is kept for the next run.
    /// </summary>
    /// <remarks>
    /// Each chunk goes once, with no retry, under a key frozen by the token, this aggregator's instance id, the minute, the chunk's index and its body,
    /// so a resend after a lost answer is the same request; an open minute sent by a final flush adds how many times this process sent it open, so a
    /// later delta never repeats an earlier body's key. A run makes at most <see cref="AggregatorOptions.MaxRequests"/> requests and starts none
    /// after 90 seconds.
    /// </remarks>
    /// <param name="final">Also send the open minute (before a serverless handler returns); the loop keeps running.</param>
    /// <param name="cancellationToken">Ends the run early; what it did not send is kept.</param>
    /// <returns>What the run did.</returns>
    public virtual Task<FlushReport> FlushAsync(bool final = false, CancellationToken cancellationToken = default)
        => Volatile.Read(ref _closed) != 0 ? Task.FromResult(Disabled()) : RunAsync(final, waitForRun: false, cancellationToken);

    /// <summary>
    /// Stops the loop and runs a final flush, which sends the open minute too, and answers its report. Later increments, gauges and flushes do
    /// nothing, and a later <see cref="CloseAsync"/> sends nothing and answers this same report. Never throws.
    /// </summary>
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

        FlushReport report;
        try
        {
            Volatile.Write(ref _closed, 1);
            _stop.Cancel();
            await _loop.ConfigureAwait(false);
            report = await RunAsync(final: true, waitForRun: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            report = new FlushReport("flushed", stopReason: "internal", errors: TakeErrors(), configProblems: _problems);
        }

        mine.SetResult(report);
        return report;
    }

    private FlushReport Disabled() => new("disabled", configProblems: _problems);

    /// <summary>
    /// One run (PHP's <c>Flusher::flush</c>): the run lock, taken at once (or waited for by <see cref="CloseAsync"/>, else <c>locked</c>); the work,
    /// any exception caught and counted <c>internal</c>; the counters read and reset; one <c>Warning</c> when anything needs attention; the report.
    /// </summary>
    private async Task<FlushReport> RunAsync(bool final, bool waitForRun, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return Disabled();
        }

        var taken = false;
        try
        {
            taken = waitForRun ? await TakeRunAsync(cancellationToken).ConfigureAwait(false) : _run.Wait(0, CancellationToken.None);
        }
        catch (Exception)
        {
            taken = false;
        }

        if (!taken)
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

        var report = new FlushReport("flushed", run.BucketsSent, run.BucketsEmpty, run.BucketsDropped, run.ChunksDropped, run.Requests, run.Points,
            run.Rejected, run.Stop, TakeErrors(), _problems, run.HeartbeatAdded);
        Warn(report);
        return report;
    }

    private async Task<bool> TakeRunAsync(CancellationToken cancellationToken)
    {
        await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// PHP's <c>Flusher::work</c>: the heartbeat in the current minute; the minutes below the window (older than <see cref="AggregatorOptions.MaxBuckets"/>)
    /// dropped and counted <c>dropped_age</c>; then each minute after the last one flushed, oldest first, the closed ones and with a final run the
    /// open one, one request per chunk of 1,000 points, within the request budget and the 90-second deadline.
    /// </summary>
    private async Task WorkAsync(FlushRun run, bool final, CancellationToken cancellationToken)
    {
        var startedAt = Now();
        var deadline = (long)HouseData.Aggregator.Deadline.TotalSeconds;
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

        // Below the window: minutes older than MaxBuckets are dropped, never sent (those an hour further back as PHP's store's TTL would have).
        var lowTo = current - _maxBuckets - 1;
        var lowFrom = current - _maxBuckets - 60;
        if (last is { } flushed && flushed + 1 > lowFrom)
        {
            lowFrom = flushed + 1;
        }

        lock (_gate)
        {
            foreach (var minute in _buckets.Keys.Where(m => m <= lowTo).OrderBy(m => m).ToArray())
            {
                if (minute >= lowFrom && (_buckets[minute].Counts.Count > 0 || _buckets[minute].Levels.Count > 0))
                {
                    _errors["dropped_age"] = (_errors.TryGetValue("dropped_age", out var n) ? n : 0) + 1;
                    run.BucketsDropped++;
                }

                _buckets.Remove(minute);
                _openSent.Remove(minute);
            }

            if (lowFrom <= lowTo)
            {
                _lastFlushed = lowTo;
                last = lowTo;
            }
        }

        var from = current - _maxBuckets;
        if (last is { } after && after + 1 > from)
        {
            from = after + 1;
        }

        for (var minute = from; minute <= newest; minute++)
        {
            var snapshot = Snapshot(minute);
            var points = Points(minute, snapshot);
            if (points.Count == 0)
            {
                Forget(minute, snapshot, closed: minute <= closedNewest, sent: false);
                run.BucketsEmpty++;
                continue;
            }

            if (run.Requests >= _maxRequests || Now() - startedAt >= deadline)
            {
                run.Stop = "max_requests";
                return;
            }

            var open = minute > closedNewest;
            var sent = false;
            for (var index = 0; index * ChunkPoints < points.Count; index++)
            {
                if (Now() - startedAt >= deadline)
                {
                    run.Stop = "max_requests";
                    return;
                }

                var chunk = points.Skip(index * ChunkPoints).Take(ChunkPoints).ToArray();
                var outcome = await SendAsync(run, minute, index, chunk, open, cancellationToken).ConfigureAwait(false);
                if (outcome == Done)
                {
                    sent = true;
                }
                else if (outcome != Dropped)
                {
                    run.Stop = outcome;
                    return;
                }
            }

            Forget(minute, snapshot, closed: !open, sent: true);
            if (sent)
            {
                run.BucketsSent++;
            }
        }
    }

    /// <summary>
    /// Pushes one chunk of a minute with its frozen key and no retry (PHP's <c>Flusher::send</c>), and answers <c>done</c>, <c>dropped</c> or the
    /// reason the run stops. The key is <c>wt15agg-</c> + SHA-256 of <c>sha256(token) | sha256(instance id) | 60 | minute | chunk | sha256(chunk JSON)</c>,
    /// plus <c>|o&lt;n&gt;</c> for an open minute sent the n-th time.
    /// </summary>
    private async Task<string> SendAsync(FlushRun run, long minute, int index, MetricPoint[] chunk, bool open, CancellationToken cancellationToken)
    {
        try
        {
            var json = new StringBuilder("[");
            for (var i = 0; i < chunk.Length; i++)
            {
                json.Append(i == 0 ? string.Empty : ",").Append(Encoding.UTF8.GetString(MetricsIngestClient.Encode(i, chunk[i])));
            }

            json.Append(']');
            var token = await _client.Core.CredentialAsync(CredentialKind.MetricsToken, cancellationToken).ConfigureAwait(false);
            var material = string.Join("|", IngestWire.Sha256Hex(token), IngestWire.Sha256Hex(_instance), "60", minute.ToString(CultureInfo.InvariantCulture),
                index.ToString(CultureInfo.InvariantCulture), IngestWire.Sha256Hex(json.ToString()));
            if (open)
            {
                int times;
                lock (_gate)
                {
                    times = _openSent.TryGetValue(minute, out var n) ? n : 0;
                }

                material += "|o" + times.ToString(CultureInfo.InvariantCulture);
            }

            var key = "wt15agg-" + IngestWire.Sha256Hex(material);
            run.Requests++;
            var result = await _client.Ingest.Metrics.PushAsync(chunk, new RequestOptions { IdempotencyKey = key, MaxRetries = 0, Timeout = _timeout },
                cancellationToken).ConfigureAwait(false);
            run.Points += result.Count;
            foreach (var reason in result.Rejected.Where(r => r.Value > 0))
            {
                var name = reason.Key.ToString();
                run.Rejected[name] = (run.Rejected.TryGetValue(name, out var sum) ? sum : 0) + reason.Value;
            }

            return Done;
        }
        catch (Exception e)
        {
            return Outcome(run, e);
        }
    }

    /// <summary>
    /// SDK 03 D13's status table, first match winning: a chunk that cannot be encoded, or that the API refuses with a 4xx other than 401, 403 and
    /// 408, is dropped (<c>dropped_rejected</c>) and the run goes on; any other failure keeps the minute and stops the run, counted by its reason:
    /// <c>auth</c>, <c>config</c>, <c>redirect</c>, <c>transport</c> (no answer, a timeout, a cancellation, 408, 429, 5xx, an answer that is not
    /// WatchTower15's) or <c>internal</c>.
    /// </summary>
    private string Outcome(FlushRun run, Exception e)
    {
        string reason;
        switch (e)
        {
            case InvalidPayloadException:
                return Drop(run);
            case ApiAuthenticationException:
                reason = "auth";
                break;
            case ClientConfigurationException:
                reason = "config";
                break;
            case UnexpectedResponseException { Status: >= 300 and <= 399 }:
                reason = "redirect";
                break;
            case UnexpectedResponseException or ApiConnectionException or RateLimitException or ServerException or ServiceUnavailableException
                or ApiException { Status: 408 } or OperationCanceledException:
                reason = "transport";
                break;
            case ApiException { Status: >= 400 and <= 499 }:
                return Drop(run);
            default:
                reason = "internal";
                break;
        }

        Count(reason);
        return reason;
    }

    private string Drop(FlushRun run)
    {
        Count("dropped_rejected");
        run.ChunksDropped++;
        return Dropped;
    }

    /// <summary>One <c>Warning</c> when anything needs attention: counts and reasons only, never a value, a token or a body. A logger that throws is ignored.</summary>
    private void Warn(FlushReport report)
    {
        if (report.Errors.Count == 0 && report.StopReason is null && report.Rejected.Count == 0 && report.ConfigProblems.Count == 0)
        {
            return;
        }

        try
        {
            AttentionLog(_logger, report.StopReason ?? "none", Pairs(report.Errors), Pairs(report.Rejected), string.Join("; ", report.ConfigProblems),
                report.Requests, report.Points, null);
        }
        catch (Exception)
        {
            // A logger that throws is ignored.
        }
    }

    private static string Pairs(IReadOnlyDictionary<string, long> counts)
        => counts.Count == 0 ? "none" : string.Join(", ", counts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>A copy of a minute's counts and levels, taken under the lock; null when the minute holds nothing.</summary>
    private Bucket? Snapshot(long minute)
    {
        lock (_gate)
        {
            if (!_buckets.TryGetValue(minute, out var bucket))
            {
                return null;
            }

            var copy = new Bucket();
            foreach (var count in bucket.Counts)
            {
                copy.Counts[count.Key] = count.Value;
            }

            foreach (var level in bucket.Levels)
            {
                copy.Levels[level.Key] = level.Value;
            }

            return copy;
        }
    }

    /// <summary>
    /// A minute's points sorted by key (ordinal): a count's sum when not 0, typed by the allow-list or <c>count</c>; a level's last value, typed by the
    /// allow-list or <c>level</c>; <c>recorded_at</c> the minute's start. A key both counted and gauged sends its count and counts
    /// <c>type_conflict</c>.
    /// </summary>
    private List<MetricPoint> Points(long minute, Bucket? snapshot)
    {
        var points = new List<MetricPoint>();
        if (snapshot is null)
        {
            return points;
        }

        var at = DateTimeOffset.FromUnixTimeMilliseconds(minute * 60_000);
        var byKey = new SortedDictionary<string, MetricPoint>(StringComparer.Ordinal);
        foreach (var count in snapshot.Counts.Where(c => c.Value != 0))
        {
            byKey[count.Key] = new MetricPoint { Metric = count.Key, Value = count.Value, MetricType = TypeOf(count.Key, MetricType.Count), RecordedAt = at };
        }

        foreach (var level in snapshot.Levels)
        {
            if (snapshot.Counts.ContainsKey(level.Key))
            {
                Count("type_conflict");
                continue;
            }

            byKey[level.Key] = new MetricPoint { Metric = level.Key, Value = level.Value, MetricType = TypeOf(level.Key, MetricType.Level), RecordedAt = at };
        }

        points.AddRange(byKey.Values);
        return points;
    }

    private MetricType TypeOf(string key, MetricType fallback) => _allow is not null && _allow.TryGetValue(key, out var listed) ? listed : fallback;

    /// <summary>
    /// Forgets what a minute's snapshot held once it is sent (or found empty): a closed minute is dropped and becomes the last one flushed; from an open
    /// one, sent by a final flush, only the snapshot is taken away (its counts subtracted, its levels removed when unchanged), so what was counted
    /// while it was sent goes in the next send, and its sends are counted for the next key.
    /// </summary>
    private void Forget(long minute, Bucket? snapshot, bool closed, bool sent)
    {
        lock (_gate)
        {
            if (closed)
            {
                _buckets.Remove(minute);
                _openSent.Remove(minute);
                _lastFlushed = minute;
                return;
            }

            if (snapshot is not null && _buckets.TryGetValue(minute, out var bucket))
            {
                foreach (var count in snapshot.Counts)
                {
                    var left = (bucket.Counts.TryGetValue(count.Key, out var now) ? now : 0) - count.Value;
                    if (left == 0)
                    {
                        bucket.Counts.Remove(count.Key);
                    }
                    else
                    {
                        bucket.Counts[count.Key] = left;
                    }
                }

                foreach (var level in snapshot.Levels)
                {
                    if (bucket.Levels.TryGetValue(level.Key, out var now) && now.Equals(level.Value))
                    {
                        bucket.Levels.Remove(level.Key);
                    }
                }

                if (bucket.Counts.Count == 0 && bucket.Levels.Count == 0)
                {
                    _buckets.Remove(minute);
                }
            }

            if (sent)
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

        internal int BucketsDropped { get; set; }

        internal int ChunksDropped { get; set; }

        internal int Requests { get; set; }

        internal long Points { get; set; }

        internal Dictionary<string, long> Rejected { get; } = new(StringComparer.Ordinal);

        internal string? Stop { get; set; }

        internal bool HeartbeatAdded { get; set; }
    }
}
