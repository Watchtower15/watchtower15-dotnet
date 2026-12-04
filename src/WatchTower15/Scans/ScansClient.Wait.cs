using System.Globalization;
using WatchTower15.Models;

namespace WatchTower15;

public partial class ScansClient
{
    /// <summary>Polls a scan until its status is neither <c>queued</c> nor <c>running</c> (D15).</summary>
    /// <param name="scanUuid">The scan.</param>
    /// <param name="timeout">How long to poll, 120 seconds by default; past it, a WaiterTimeoutException with the last poll.</param>
    /// <param name="poll">The wait between polls, 5 seconds by default, at least 1 second.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The finished scan.</returns>
    /// <exception cref="ClientConfigurationException"><paramref name="poll"/> is below 1 second or <paramref name="timeout"/> is negative, before the first poll.</exception>
    /// <exception cref="WaiterTimeoutException">The scan was still queued or running when the next poll would pass the timeout.</exception>
    public virtual async Task<Response<ScansView>> WaitUntilFinishedAsync(string scanUuid, TimeSpan? timeout = null, TimeSpan? poll = null,
        CancellationToken cancellationToken = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(120);
        var every = poll ?? TimeSpan.FromSeconds(5);
        if (every < TimeSpan.FromSeconds(1))
        {
            throw new ClientConfigurationException("`poll` must be at least 1 second.");
        }

        if (limit < TimeSpan.Zero)
        {
            throw new ClientConfigurationException("`timeout` must not be negative.");
        }

        var clock = _runner.Core.Time;
        var deadline = clock.GetUtcNow() + limit;
        while (true)
        {
            var response = await ViewAsync(scanUuid, cancellationToken: cancellationToken).ConfigureAwait(false);
            var scan = response.Value;
            if (scan.Status is not "queued" and not "running")
            {
                return response;
            }

            if (clock.GetUtcNow() + every > deadline)
            {
                var info = response.Info;
                throw new WaiterTimeoutException(string.Format(CultureInfo.InvariantCulture, "WatchTower15 API: the scan {0} was still {1} after {2} seconds (HTTP {3}, waiter_timeout{4}).",
                    scanUuid, scan.Status, limit.TotalSeconds, info.Status, info.RequestId is null ? string.Empty : ", request " + info.RequestId))
                {
                    Status = info.Status,
                    ErrorCode = "waiter_timeout",
                    RequestId = info.RequestId,
                    Headers = info.Headers,
                    Operation = "public.scans.view",
                    Scan = scan,
                };
            }

#if NET
            await Task.Delay(every, clock, cancellationToken).ConfigureAwait(false);
#else
            await clock.Delay(every, cancellationToken).ConfigureAwait(false);
#endif
        }
    }
}
