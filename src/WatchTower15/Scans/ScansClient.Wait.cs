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
    public virtual Task<Response<ScansView>> WaitUntilFinishedAsync(string scanUuid, TimeSpan? timeout = null, TimeSpan? poll = null,
        CancellationToken cancellationToken = default) => throw new NotImplementedException();
}
