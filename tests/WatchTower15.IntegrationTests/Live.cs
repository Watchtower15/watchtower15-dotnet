using System.Diagnostics;
using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WatchTower15.Ingest;
using WatchTower15.Models;
using Xunit;

namespace WatchTower15.IntegrationTests;

/// <summary>
/// What the live suite's cases share (§3.6): the environment the recipe's <c>integration</c> passes (the credentials SDK 10's script mints, the URLs,
/// the run's stamp), the client trusting the CA in <c>WT15_IT_CA_FILE</c> through <c>Transport</c> with verification on, the busy helper, log search,
/// and the IR and the lock V2 reads. Nothing here names a private host or path: every URL and file comes from the environment.
/// </summary>
internal static class Live
{
    /// <summary>The suite's stream (A14).</summary>
    internal const string ItStream = "sdk-it-dotnet";

    internal const string ZeroUuid = "00000000-0000-4000-8000-000000000000";

    private static readonly string[] OwnStream = { ItStream };

    private static readonly Lazy<SocketsHttpHandler> SharedHandler = new(NewHandler);

    internal static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A variable the recipe's env file sets; a missing one fails the case, naming it.</summary>
    internal static string Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value))
        {
            Assert.Fail($"{name} is not set: this suite runs only through make sdk-integration-tests LANG=dotnet.");
        }

        return value!;
    }

    /// <summary>The run's stamp (<c>WT15_IT_RUN</c>), which names every key and line the suite writes.</summary>
    internal static string Run => Environment.GetEnvironmentVariable("WT15_IT_RUN") is { Length: > 0 } run ? run : "local";

    /// <summary>One handler for every client: the stack's CA as the only root (CustomRootTrust), the chain and the name verified; no redirect followed.</summary>
    internal static SocketsHttpHandler Handler => SharedHandler.Value;

    private static SocketsHttpHandler NewHandler()
    {
        var file = Env("WT15_IT_CA_FILE");
        var roots = new X509Certificate2Collection();
        try
        {
            roots.ImportFromPemFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Assert.Fail($"WT15_IT_CA_FILE ({file}) cannot be read: {e.Message}");
        }

        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        policy.CustomTrustStore.AddRange(roots);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy },
        };
    }

    /// <summary>A client from the five <c>WT15_*</c> variables on the CA's handler, then <paramref name="configure"/>.</summary>
    internal static WatchTower15Client Client(Action<WatchTower15ClientOptions>? configure = null)
    {
        Env("WT15_API_KEY");
        return WatchTower15Client.FromEnvironment(o =>
        {
            o.Transport = Handler;
            configure?.Invoke(o);
        });
    }

    /// <summary>The first page of a list, or the refusal its first request answered.</summary>
    internal static async Task<Page<T>> FirstPageAsync<T>(AsyncPageable<T> pageable)
        where T : notnull
    {
        await foreach (var page in pageable.AsPages().WithCancellation(Ct))
        {
            return page;
        }

        throw new InvalidOperationException("The list answered no page.");
    }

    /// <summary>
    /// The busy helper (WT15-GEN-00082's D-OFT7 rule): a push that creates a key takes the organisation's row FOR UPDATE NOWAIT, and while another
    /// transaction holds it the key is refused <c>metric_create_busy</c> at once, by design. It pushes again under the same caller key while
    /// <c>Rejected</c> holds that reason, at most 30 pushes 2 s apart in real time, and writes one line when it had to; the case reads its last answer.
    /// </summary>
    internal static async Task<IngestResult> BusyAsync(string name, Func<Task<IngestResult>> push)
    {
        IngestResult? last = null;
        for (var n = 1; n <= 30; n++)
        {
            last = await push();
            if (!last.Rejected.TryGetValue(RejectionReason.MetricCreateBusy, out var busy) || busy == 0)
            {
                if (n > 1)
                {
                    Note($"{name}: metric_create_busy on {n - 1} push(es), sent again");
                }

                return last;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }

        Assert.Fail($"{name}: metric_create_busy on 30 pushes; the last Rejected {Describe(last!.Rejected)}");
        return last;
    }

    /// <summary>A line in the case's output, which the recipe's detailed run prints under the case (the busy helper's, V2's count).</summary>
    internal static void Note(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    internal static string Describe<TKey>(IReadOnlyDictionary<TKey, long> counts)
        where TKey : notnull
        => "{" + string.Join(", ", counts.Where(p => p.Value != 0).Select(p => $"{p.Key}: {p.Value.ToString(CultureInfo.InvariantCulture)}")) + "}";

    /// <summary>The messages log search finds on the suite's stream and the log source in the last hour.</summary>
    internal static async Task<IReadOnlyList<LogsSearchItem>> SearchAsync(WatchTower15Client client, string search)
    {
        var page = await FirstPageAsync(client.Logs.SearchAsync(
            new LogsSearchOptions
            {
                SourceUuids = new[] { Env("WT15_IT_LOG_SOURCE_UUID") },
                Streams = OwnStream,
                Search = search,
                Period = "1h",
            },
            cancellationToken: Ct));
        return page.Values;
    }

    /// <summary>Searches up to 15 times, 2 s apart, until <paramref name="enough"/> holds; the last answer.</summary>
    internal static async Task<IReadOnlyList<LogsSearchItem>> FindAsync(WatchTower15Client client, string search, Func<IReadOnlyList<LogsSearchItem>, bool> enough)
    {
        var found = await SearchAsync(client, search);
        for (var i = 1; i < 15 && !enough(found); i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            found = await SearchAsync(client, search);
        }

        return found;
    }

    internal static int Count(IEnumerable<LogsSearchItem> items, string word) => items.Count(i => i.Message.Contains(word, StringComparison.Ordinal));

    /// <summary>The IR the recipe names in <c>WT15_IT_IR</c> (the checkout's <c>generator/ir.json</c>); V2 fails, naming it, when it cannot be read.</summary>
    internal static JsonElement Ir()
    {
        var file = Environment.GetEnvironmentVariable("WT15_IT_IR");
        if (string.IsNullOrEmpty(file))
        {
            Assert.Fail("WT15_IT_IR is not set: V2 reads the IR from the file the recipe names there.");
        }

        return ReadJson(file!, "WT15_IT_IR (" + file + ")");
    }

    /// <summary>The .NET names, from the lock of the same checkout (<c>dotnet/src/WatchTower15/Generated/names.lock.json</c> beside the IR's <c>generator/</c>).</summary>
    internal static JsonElement Lock()
    {
        var ir = Environment.GetEnvironmentVariable("WT15_IT_IR");
        if (string.IsNullOrEmpty(ir))
        {
            Assert.Fail("WT15_IT_IR is not set: V2 reads the lock from the checkout the IR is in.");
        }

        var file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ir!)!, "..", "dotnet", "src", "WatchTower15", "Generated", "names.lock.json"));
        return ReadJson(file, "the lock " + file);
    }

    private static JsonElement ReadJson(string file, string what)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            return document.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Assert.Fail($"{what} cannot be read: {e.Message}");
            throw new UnreachableException();
        }
    }

    /// <summary>
    /// Where <paramref name="decoded"/> first fails to hold <paramref name="sent"/>, null when it holds it: every key and value the server sent is in
    /// it (a key the server sent as null may be absent), arrays row by row; two texts holding the same instant are equal, numbers by value.
    /// </summary>
    internal static string? Holds(JsonElement sent, JsonElement decoded, string path)
    {
        switch (sent.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.Object:
                if (decoded.ValueKind != JsonValueKind.Object)
                {
                    return $"{path}: the server sent an object, the model wrote {decoded.ValueKind}";
                }

                foreach (var property in sent.EnumerateObject())
                {
                    if (!decoded.TryGetProperty(property.Name, out var value))
                    {
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            continue;
                        }

                        return $"{path}/{property.Name}: missing from the model";
                    }

                    if (Holds(property.Value, value, path + "/" + property.Name) is { } difference)
                    {
                        return difference;
                    }
                }

                return null;
            case JsonValueKind.Array:
                if (decoded.ValueKind != JsonValueKind.Array)
                {
                    return $"{path}: the server sent an array, the model wrote {decoded.ValueKind}";
                }

                if (sent.GetArrayLength() != decoded.GetArrayLength())
                {
                    return $"{path}: {sent.GetArrayLength()} rows sent, {decoded.GetArrayLength()} in the model";
                }

                for (var i = 0; i < sent.GetArrayLength(); i++)
                {
                    if (Holds(sent[i], decoded[i], $"{path}[{i}]") is { } difference)
                    {
                        return difference;
                    }
                }

                return null;
            case JsonValueKind.String:
                if (decoded.ValueKind == JsonValueKind.String && (decoded.GetString() == sent.GetString() || SameInstant(sent.GetString()!, decoded.GetString()!)))
                {
                    return null;
                }

                return $"{path}: the server sent {sent.GetRawText()}, the model wrote {decoded.GetRawText()}";
            case JsonValueKind.Number:
                if (decoded.ValueKind == JsonValueKind.Number && SameNumber(sent, decoded))
                {
                    return null;
                }

                return $"{path}: the server sent {sent.GetRawText()}, the model wrote {decoded.GetRawText()}";
            default:
                return sent.ValueKind == decoded.ValueKind ? null : $"{path}: the server sent {sent.GetRawText()}, the model wrote {decoded.GetRawText()}";
        }
    }

    private static bool SameInstant(string a, string b)
        => DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var x)
            && DateTimeOffset.TryParse(b, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var y)
            && x == y;

    private static bool SameNumber(JsonElement a, JsonElement b)
        => a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) ? x == y : a.GetDouble().Equals(b.GetDouble());
}
