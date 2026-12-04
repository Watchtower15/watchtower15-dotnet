using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WatchTower15.Internal;

/// <summary>
/// The <c>User-Agent</c> (D7): <c>watchtower15-dotnet/&lt;version&gt; dotnet/&lt;maj.min&gt;[ &lt;framework&gt;/&lt;v&gt;][ &lt;appInfo&gt;]</c>, the version by
/// PHP's sanitising (<c>UserAgent.php</c>) cut to 44 characters (SDK 10 D30: 64 less the prefix).
/// </summary>
internal static class UserAgentHeader
{
    /// <summary>The product token's name.</summary>
    internal const string Product = "watchtower15-dotnet";

    /// <summary>The longest version the product token carries.</summary>
    internal const int MaxVersionLength = 44;

    private static readonly Regex Unsafe = new("[^0-9A-Za-z.+-]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex FrameworkName = new("^[a-z0-9-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex FrameworkVersion = new("^[0-9A-Za-z.+-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The header for an SDK version, a runtime token, a framework token and the application's name.</summary>
    internal static string Build(string sdkVersion, string runtime, string? framework, string? appInfo)
    {
        var version = Unsafe.Replace(sdkVersion.TrimStart('v'), "-");
        if (version.Length > MaxVersionLength)
        {
            version = version.Substring(0, MaxVersionLength);
        }

        if (version.Length == 0)
        {
            version = "dev";
        }

        var header = Product + "/" + version + " " + runtime;
        if (!string.IsNullOrEmpty(framework))
        {
            header += " " + framework;
        }

        if (!string.IsNullOrEmpty(appInfo))
        {
            header += " " + appInfo;
        }

        return header;
    }

    /// <summary>
    /// The runtime's token: <c>dotnet/&lt;maj.min&gt;</c> from <see cref="Environment.Version"/>; on .NET Framework <c>netfx/&lt;maj.min&gt;</c> from
    /// <see cref="RuntimeInformation.FrameworkDescription"/>, since <see cref="Environment.Version"/> reads 4.0.30319 whatever is installed.
    /// </summary>
    internal static string RuntimeToken() => RuntimeToken(RuntimeInformation.FrameworkDescription, Environment.Version);

    /// <summary>The runtime's token from a framework description and a runtime version.</summary>
    internal static string RuntimeToken(string frameworkDescription, Version environmentVersion)
    {
        const string netfx = ".NET Framework ";
        if (frameworkDescription.StartsWith(netfx, StringComparison.Ordinal))
        {
            var parts = frameworkDescription.Substring(netfx.Length).Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            {
                return "netfx/" + major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture);
            }

            return "netfx/4";
        }

        return "dotnet/" + environmentVersion.Major.ToString(CultureInfo.InvariantCulture) + "." + environmentVersion.Minor.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The framework token, refusing a name or version of another form (PHP's <c>setFramework</c>).</summary>
    internal static string FrameworkToken(string name, string version)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        if (version is null)
        {
            throw new ArgumentNullException(nameof(version));
        }

        if (!FrameworkName.IsMatch(name))
        {
            throw new ArgumentException("The framework name must be lower-case letters, digits and '-'.", nameof(name));
        }

        if (!FrameworkVersion.IsMatch(version))
        {
            throw new ArgumentException("The framework version must be letters, digits and '.+-'.", nameof(version));
        }

        return name + "/" + version;
    }
}
