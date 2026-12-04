using WatchTower15.Internal;

namespace WatchTower15.Testing;

/// <summary>
/// The log shipper's breaker is per process and logs token (D19): a stop or hold one test opens (a queued 503, a volume stop) would hold every later
/// test's lines on the same token, the fakes' placeholder included. <see cref="Reset"/> forgets them, as Go's <c>watchtower15test.ResetLogBreakers</c>.
/// </summary>
public static class LogBreakers
{
    /// <summary>Forgets every stop, hold and probe of this process's log breaker. For tests only.</summary>
    public static void Reset() => LogBreaker.Process.Reset();
}
