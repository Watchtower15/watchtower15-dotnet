using System.Diagnostics;
using WatchTower15.Internal;

namespace WatchTower15;

[DebuggerDisplay("{ToString(),nq}")]
public partial class WatchTower15Client
{
    /// <summary>The resolved configuration: credentials, URLs, bounds, the clock and the logger factory (D6). Null on a mock.</summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal ClientCore Core { get; }

    /// <summary>The client's configuration with every credential masked (the prefix, <c>…</c> and four characters).</summary>
    /// <returns>A description that never holds a credential.</returns>
    public override string ToString() => Core?.Describe() ?? nameof(WatchTower15Client);
}
