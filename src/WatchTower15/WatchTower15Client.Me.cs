using WatchTower15.Internal;
using WatchTower15.Models;

namespace WatchTower15;

public partial class WatchTower15Client
{
    /// <summary>The API key's own facts: its name, scopes, organisation and expiry (<c>public.me.view</c>, D15).</summary>
    /// <param name="requestOptions">This call's timeout and retries.</param>
    /// <param name="cancellationToken">Cancels the call; its cancellation surfaces unchanged.</param>
    /// <returns>The key's facts, with the answer's status, headers and rate limit.</returns>
    public virtual Task<Response<MeView>> MeAsync(RequestOptions? requestOptions = null, CancellationToken cancellationToken = default)
        => Runner.SendAsync(OperationTable.MeView, Array.Empty<string>(), null, WatchTower15JsonContext.Default.MeView, requestOptions, cancellationToken);
}
