namespace WatchTower15.Metrics;

public partial class WatchTower15Aggregator : IDisposable, IAsyncDisposable
{
    /// <summary>How long <see cref="DisposeAsync"/> waits for the final flush.</summary>
    internal static readonly TimeSpan DisposeAsyncBound = TimeSpan.FromSeconds(10);

    /// <summary>How long <see cref="Dispose()"/> blocks for the final flush.</summary>
    internal static readonly TimeSpan DisposeBound = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <see cref="CloseAsync"/>, bounded at 10 seconds: a final flush that has not finished by then is cancelled (what it did not send is lost with the
    /// process). After a <see cref="CloseAsync"/> it does nothing. Never throws.
    /// </summary>
    /// <returns>A task that completes when the final flush has ended or the bound has passed.</returns>
    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// <see cref="CloseAsync"/>, blocking the calling thread for at most 5 seconds: a final flush that has not finished by then is cancelled. Prefer
    /// <see cref="CloseAsync"/> or <see cref="DisposeAsync"/>. Never throws.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs the bounded final flush when <paramref name="disposing"/>.</summary>
    /// <param name="disposing">True from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _client is null)
        {
            return;
        }

        var bound = new CancellationTokenSource(DisposeBound);
        try
        {
            var close = Task.Run(() => CloseAsync(bound.Token), CancellationToken.None);
            if (close.Wait(DisposeBound))
            {
                bound.Dispose();
            }
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }

    /// <summary>The bounded final flush of <see cref="DisposeAsync"/>.</summary>
    /// <returns>A task that completes when the final flush has ended or the bound has passed.</returns>
    protected virtual async ValueTask DisposeAsyncCore()
    {
        if (_client is null)
        {
            return;
        }

        var bound = new CancellationTokenSource(DisposeAsyncBound);
        try
        {
            using var wait = new CancellationTokenSource();
            var close = CloseAsync(bound.Token);
            if (await Task.WhenAny(close, Task.Delay(DisposeAsyncBound, wait.Token)).ConfigureAwait(false) == close)
            {
                wait.Cancel();
                bound.Dispose();
            }
        }
        catch (Exception)
        {
            // Nothing reaches the application.
        }
    }
}
