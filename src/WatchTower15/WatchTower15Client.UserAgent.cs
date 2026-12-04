using System.ComponentModel;
using WatchTower15.Internal;

namespace WatchTower15;

public partial class WatchTower15Client
{
    /// <summary>The client's pipeline: settings, credentials, headers, attempts. Null on a mock.</summary>
    internal HttpPipeline Pipeline { get; }

    /// <summary>
    /// The <c>User-Agent</c> this client sends: <c>watchtower15-dotnet/&lt;version&gt; dotnet/&lt;maj.min&gt;</c>, then the framework's token and
    /// <see cref="WatchTower15ClientOptions.AppInfo"/> when set.
    /// </summary>
    public virtual string UserAgent => Pipeline.UserAgent;

    /// <summary>
    /// Names the framework a WatchTower15 package runs the client in (<c>aspnetcore/10.0.0</c>), once; a second call throws
    /// <see cref="InvalidOperationException"/>. For WatchTower15's own packages.
    /// </summary>
    /// <param name="name">The framework's name: lower-case letters, digits and <c>-</c>.</param>
    /// <param name="version">Its version: letters, digits and <c>.+-</c>.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public virtual void UseFramework(string name, string version) => Pipeline.UseFramework(name, version);
}
