using System.Text;
using WatchTower15.Internal;

namespace WatchTower15.Testing;

/// <summary>
/// A <see cref="WatchTower15Client"/> that never reaches a network (D22): valid placeholder credentials and a <see cref="FakeTransport"/>, which answers
/// an ingest push itself and any other operation from what was queued for it, and records every request.
/// </summary>
/// <example>
/// <code>
/// var (client, transport) = FakeClient.Create();
/// transport.Queue("public.me.view", 200, """{"data": {…}}""");
/// await new MyService(client).RunAsync();
/// transport.AssertCalled("public.me.view", times: 1);
/// </code>
/// </example>
public static class FakeClient
{
    /// <summary>The placeholder metric source token every fake client carries.</summary>
    public const string MetricsToken = "wt15ms_0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The placeholder log source token every fake client carries.</summary>
    public const string LogsToken = "wt15ls_0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The placeholder API key every fake client carries: 64 zeros and its checksum, so the client's own checks pass.</summary>
    public static string ApiKey { get; } = PlaceholderApiKey();

    /// <summary>A client on a new <see cref="FakeTransport"/>.</summary>
    /// <param name="configure">Changes the options (a <see cref="WatchTower15ClientOptions.TimeProvider"/>, say); the transport stays the fake's.</param>
    /// <returns>The client and the transport that answers and records its requests.</returns>
    public static (WatchTower15Client Client, FakeTransport Transport) Create(Action<WatchTower15ClientOptions>? configure = null)
    {
        var transport = new FakeTransport();
        var options = new WatchTower15ClientOptions { ApiKey = ApiKey, MetricsToken = MetricsToken, LogsToken = LogsToken };
        configure?.Invoke(options);
        options.Transport = transport;
        return (new WatchTower15Client(options), transport);
    }

    private static string PlaceholderApiKey()
    {
        const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        var body = new string('0', 64);
        var n = Crc32.Compute(Encoding.ASCII.GetBytes(body));
        var checksum = new StringBuilder();
        while (n > 0)
        {
            checksum.Insert(0, Alphabet[(int)(n % 62)]);
            n /= 62;
        }

        return "wt15ak_" + body + checksum.ToString().PadLeft(6, '0');
    }
}
