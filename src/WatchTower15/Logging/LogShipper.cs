using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WatchTower15.Ingest;
using WatchTower15.Internal;

namespace WatchTower15.Logging;

/// <summary>
/// Everything after the mapping of a log record to a <see cref="LogLine"/>, shared by <see cref="WatchTower15LoggerProvider"/> and the Serilog sink
/// (D19, D21; PHP's <c>LogShipper</c>): the client, the token's hash, the process-wide breaker, the bounds of a push, the counts by reason, the stop or
/// hold a failure opens and the one report. It never throws. For WatchTower15's own packages; an application uses the provider or the sink.
/// </summary>
/// <remarks>
/// Each push is one call of <c>client.Ingest.Logs.PushAsync</c>, cut into chunks there, with a 3-second attempt timeout, one retry, a 2-second
/// longest retry wait and no caller key (so the per-call nonce). A line with a blank message is dropped (<c>invalid_payload</c>) and a stream name
/// that does not match <c>^[A-Za-z0-9._/@:+-]{1,255}$</c> is left out. The breaker is per process and logs token: the log volume limit stops
/// sending until <c>Retry-After</c>, else <c>resumes_at</c>, else an hour (an hour at most); a connection failure, a 5xx after its retry and a 403
/// hold it 60 seconds, a throttle <c>Retry-After</c> else 60 seconds; when one ends, a single flush probes for 10 seconds while the others wait. A
/// flush with lines not sent writes at most one <c>Warning</c> through the client's logger factory, category <c>WatchTower15.Logs</c>, with
/// <c>wt15_report</c>, <c>wt15_lines</c> and <c>wt15_until</c>; a standing condition (no token, a configuration error, a held or stopped token, a
/// misdirected URL) is reported at most hourly.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LogShipper
{
    /// <summary>The category of the shipper's report: under <c>WatchTower15</c>, which the SDK's provider and sink drop (D19).</summary>
    internal const string LogCategory = "WatchTower15.Logs";

    private const long HoldMs = 60_000;
    private const long ProbeMs = 10_000;

    private static readonly Regex StreamName = new("^[A-Za-z0-9._/@:+-]{1,255}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly EventId ReportEvent = new(4, "LogsNotSent");

    private readonly Func<WatchTower15Client> _resolve;
    private readonly LogBreaker _breaker;
    private WatchTower15Client? _client;

    /// <summary>A shipper on a client: its log source token, its ingest URL, its clock and its logger factory.</summary>
    /// <param name="client">The client.</param>
    public LogShipper(WatchTower15Client client)
        : this(Known(client), LogBreaker.Process)
    {
    }

    /// <summary>
    /// A shipper that resolves its client at its first push, not before (a host's logging is built before its services: D20). A resolution that throws
    /// <see cref="ClientConfigurationException"/> counts the lines <c>config</c> and is tried again at the next push.
    /// </summary>
    /// <param name="client">Answers the client.</param>
    public LogShipper(Func<WatchTower15Client> client)
        : this(client ?? throw new ArgumentNullException(nameof(client)), LogBreaker.Process)
    {
    }

    internal LogShipper(Func<WatchTower15Client> client, LogBreaker breaker)
    {
        _resolve = client;
        _breaker = breaker;
    }

    /// <summary>
    /// Sends the lines in one push (cut into chunks by the publisher) and answers what was sent and what was not, by reason. Never throws: a failure
    /// is counted, opens the stop or hold it asks for, and is reported once.
    /// </summary>
    /// <param name="lines">The lines, in order; null or empty sends nothing.</param>
    /// <param name="cancellationToken">Ends the push early; the lines not sent are counted <c>connection</c>.</param>
    /// <returns>The lines sent and the lines not sent, by reason.</returns>
    public Task<LogFlushReport> ShipAsync(IReadOnlyList<LogLine>? lines, CancellationToken cancellationToken = default)
        => ShipAsync(lines, null, cancellationToken);

    /// <summary>
    /// <see cref="ShipAsync(IReadOnlyList{LogLine}?, CancellationToken)"/> with the lines a front door dropped before the shipper (<c>overflow</c>,
    /// <c>closed</c>, <c>internal</c>), which join the counts and the report but not the lines sent.
    /// </summary>
    internal async Task<LogFlushReport> ShipAsync(IReadOnlyList<LogLine>? lines, IReadOnlyDictionary<string, int>? pending, CancellationToken cancellationToken)
    {
        var total = lines?.Count ?? 0;
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (pending is not null)
        {
            foreach (var entry in pending)
            {
                Add(counts, entry.Key, entry.Value);
            }
        }

        if (total == 0 && counts.Count == 0)
        {
            return new LogFlushReport(0);
        }

        var run = new Run(counts);
        try
        {
            if (total > 0)
            {
                await RunAsync(lines!, run, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            run.AddLines("internal", total - run.LineCounts);
        }

        try
        {
            Report(run);
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }

        return new LogFlushReport(Math.Max(0, total - run.LineCounts), new Dictionary<string, int>(counts, StringComparer.Ordinal));
    }

    /// <summary>
    /// Writes one log value by D19's rule, with no reflection: a string as a string, numbers as numbers (a non-finite one as its text), a boolean, null,
    /// a <see cref="DateTimeOffset"/> or <see cref="DateTime"/> as ISO 8601, bytes as base64, a <see cref="JsonElement"/> as itself, anything else as its
    /// invariant text. For WatchTower15's own packages (the Serilog sink's scalars).
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    public static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        if (writer is null)
        {
            throw new ArgumentNullException(nameof(writer));
        }

        LogValues.Write(writer, value);
    }

    private static Func<WatchTower15Client> Known(WatchTower15Client client)
    {
        if (client is null)
        {
            throw new ArgumentNullException(nameof(client));
        }

        return () => client;
    }

    private static void Add(SortedDictionary<string, int> counts, string reason, int lines)
    {
        if (lines > 0)
        {
            counts[reason] = (counts.TryGetValue(reason, out var n) ? n : 0) + lines;
        }
    }

    private static int Unsent(ApiException e, int total) => Math.Max(0, total - ((e.PartialResult as IngestResult)?.Sent ?? 0));

    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    private async Task RunAsync(IReadOnlyList<LogLine> lines, Run run, CancellationToken cancellationToken)
    {
        WatchTower15Client client;
        try
        {
            client = _client ?? _resolve();
        }
        catch (ClientConfigurationException)
        {
            run.AddLines("config", lines.Count);
            run.Standing.Add("config");
            return;
        }

        if (client?.Core is not { } core)
        {
            // A client built for mocking has nothing to send with.
            run.AddLines("internal", lines.Count);
            return;
        }

        _client = client;
        run.Core = core;
        if (!core.Has(CredentialKind.LogsToken))
        {
            run.AddLines("missing_token", lines.Count);
            run.Standing.Add("missing_token");
            return;
        }

        var hash = IngestWire.Sha256Hex(await core.CredentialAsync(CredentialKind.LogsToken, cancellationToken).ConfigureAwait(false));
        run.Key = hash;

        var send = new List<LogLine>(lines.Count);
        var blank = 0;
        foreach (var line in lines)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.Message))
            {
                blank++;
                continue;
            }

            send.Add(line.StreamName is { } stream && !StreamName.IsMatch(stream) ? WithoutStream(line) : line);
        }

        var admission = _breaker.Admit(hash, Ms(core.Time.GetUtcNow()), send.Count > 0, ProbeMs);
        if (admission.WaitReason is { } waiting)
        {
            run.AddLines(waiting, lines.Count);
            run.Standing.Add(waiting);
            return;
        }

        run.AddLines("invalid_payload", blank);
        if (send.Count == 0)
        {
            return;
        }

        var opened = await PushAsync(client, core, send, hash, run, cancellationToken).ConfigureAwait(false);
        if (!opened && admission.ProbeUntilMs is { } probeUntil)
        {
            _breaker.Clear(hash, probeUntil);
        }
    }

    private static LogLine WithoutStream(LogLine line) => new()
    {
        Message = line.Message,
        LogLevel = line.LogLevel,
        LogSource = line.LogSource,
        RawLine = line.RawLine,
        LoggedAt = line.LoggedAt,
    };

    /// <summary>Pushes the lines and counts what fails; answers whether a stop or a hold was written.</summary>
    private async Task<bool> PushAsync(WatchTower15Client client, ClientCore core, List<LogLine> send, string hash, Run run, CancellationToken cancellationToken)
    {
        var bounds = HouseData.Logs;
        var options = new RequestOptions { Timeout = bounds.Timeout, MaxRetries = bounds.MaxRetries, MaxRetryWait = bounds.MaxRetryWait };
        try
        {
            await client.Ingest.Logs.PushAsync(send, options, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception e)
        {
            return Failed(e, send.Count, core, hash, run);
        }
    }

    /// <summary>Counts a failed push by reason (PHP's table, SDK 05 §3.4) and writes the stop or hold it asks for; answers whether one was written.</summary>
    private bool Failed(Exception e, int total, ClientCore core, string hash, Run run)
    {
        var now = Ms(core.Time.GetUtcNow());
        switch (e)
        {
            case InvalidPayloadException:
                run.AddLines("invalid_payload", total);
                return false;
            case ClientConfigurationException:
                run.AddLines("config", total);
                run.Standing.Add("config");
                return false;
            case LogVolumeLimitException stop:
                run.AddLines("volume_limit", Unsent(stop, total));
                var until = stop.RetryAfter is { } retry
                    ? now + (long)retry.TotalMilliseconds
                    : stop.ResumesAt is { } resumes ? Ms(resumes) : now + LogBreaker.HourMs;
                Open(hash, Math.Min(until, now + LogBreaker.HourMs), "volume_limit", now, run);
                return true;
            case RateLimitException throttle:
                run.AddLines("rate_limited", Unsent(throttle, total));
                Open(hash, now + (throttle.RetryAfter is { } wait ? (long)wait.TotalMilliseconds : HoldMs), "held", now, run);
                return true;
            case ApiConnectionException connection:
                run.AddLines("connection", Unsent(connection, total));
                Open(hash, now + HoldMs, "held", now, run);
                return true;
            case ApiException api when api.Status > 0:
                var reason = "rejected_" + api.Status.ToString(CultureInfo.InvariantCulture);
                run.AddLines(reason, Unsent(api, total));
                if (api.Status == 403 || api.Status >= 500)
                {
                    Open(hash, now + HoldMs, "held", now, run);
                    return true;
                }

                if (api is UnexpectedResponseException || api.Status < 400 || api.Status == 404)
                {
                    // A misdirected ingest URL or path prefix, or an answer the SDK cannot read: no hold, reported once an hour.
                    run.Standing.Add(reason);
                }

                return false;
            case OperationCanceledException:
                // The flush was ended early (a bounded close, a host's token): as Go's context error, a connection failure.
                run.AddLines("connection", total);
                Open(hash, now + HoldMs, "held", now, run);
                return true;
            default:
                run.AddLines("internal", total);
                return false;
        }
    }

    private void Open(string hash, long untilMs, string reason, long nowMs, Run run)
    {
        _breaker.Open(hash, untilMs, reason, nowMs);
        run.UntilMs = Math.Min(untilMs, nowMs + LogBreaker.HourMs);
    }

    /// <summary>At most one record per flush: the delivery failures, and the standing conditions not reported within the hour.</summary>
    private void Report(Run run)
    {
        if (run.Counts.Count == 0)
        {
            return;
        }

        var core = run.Core ?? (_client ?? TryResolve())?.Core;
        if (core is null)
        {
            return;
        }

        var now = Ms(core.Time.GetUtcNow());
        var due = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in run.Counts)
        {
            if (!run.Standing.Contains(entry.Key) || _breaker.TakeReport(run.Key, entry.Key, now))
            {
                due[entry.Key] = entry.Value;
            }
        }

        if (due.Count == 0)
        {
            return;
        }

        var logger = core.LoggerFactory.CreateLogger(LogCategory);
        if (!logger.IsEnabled(LogLevel.Warning))
        {
            return;
        }

        var until = run.UntilMs is { } ms ? LogLine.FormatTime(DateTimeOffset.FromUnixTimeMilliseconds(ms)) : null;
        logger.Log(LogLevel.Warning, ReportEvent, new ReportState(due, until), null, (state, _) => state.ToString());
    }

    private WatchTower15Client? TryResolve()
    {
        try
        {
            return _resolve();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>One flush's counts by reason, the standing ones, the token's hash and the end of the stop or hold it opened.</summary>
    private sealed class Run
    {
        internal Run(SortedDictionary<string, int> counts)
        {
            Counts = counts;
        }

        internal SortedDictionary<string, int> Counts { get; }

        internal HashSet<string> Standing { get; } = new(StringComparer.Ordinal);

        /// <summary>The lines counted, the pending ones excepted.</summary>
        internal int LineCounts { get; private set; }

        internal string Key { get; set; } = "none";

        internal long? UntilMs { get; set; }

        internal ClientCore? Core { get; set; }

        internal void AddLines(string reason, int lines)
        {
            if (lines > 0)
            {
                Add(Counts, reason, lines);
                LineCounts += lines;
            }
        }
    }

    /// <summary>The report's state: <c>wt15_report</c>, <c>wt15_lines</c> (reason to lines) and, when a stop or hold was opened, <c>wt15_until</c>.</summary>
    private sealed class ReportState : IReadOnlyList<KeyValuePair<string, object?>>
    {
        private readonly KeyValuePair<string, object?>[] _pairs;
        private readonly string _message;

        internal ReportState(IReadOnlyDictionary<string, int> lines, string? until)
        {
            var pairs = new List<KeyValuePair<string, object?>>
            {
                new("wt15_report", true),
                new("wt15_lines", new Dictionary<string, int>(lines.ToDictionary(e => e.Key, e => e.Value), StringComparer.Ordinal)),
            };
            if (until is not null)
            {
                pairs.Add(new("wt15_until", until));
            }

            _pairs = pairs.ToArray();
            _message = "WatchTower15 logs: lines not sent: "
                + string.Join(", ", lines.Select(e => e.Key + " " + e.Value.ToString(CultureInfo.InvariantCulture)))
                + (until is null ? string.Empty : "; until " + until);
        }

        public int Count => _pairs.Length;

        public KeyValuePair<string, object?> this[int index] => _pairs[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)_pairs).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => _message;
    }
}
