// The published smoke (Plan WT15-SDK-00016 §3.6): a file-based app in no project, run by the recipe's `published-smoke` from a scratch copy, where it
// writes the three packages' `#:package` lines at the version it checks (and `#:property PublishAot=false`, since this reflects over the client) above
// this header, and a NuGet.config of the smoke's own: the registry alone, or the checkout's packed `.dist/dotnet/` for WatchTower15* beside it.
//
// Offline: a client with no credential; every /v1 area of the IR a property of WatchTower15Client by its lock name (`me` the method MeAsync,
// Scans.WaitUntilFinishedAsync a method); RequestAsync with no key refused naming WT15_API_KEY; a host with AddWatchTower15 and its fakes started and
// stopped; a Serilog logger with the sink closed. Only when WT15_API_KEY is set (the recipe passes the key from an env file by name): a read-only walk
// of the default API URL, statuses and counts only. The IR is read from the file WT15_SMOKE_IR names and the .NET names from the lock WT15_SMOKE_LOCK
// names, since the SDK's operation table is internal and the lock is in no package. Nothing here names a private host or path.
#:package Microsoft.Extensions.Hosting@10.0.15

using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using WatchTower15;
using WatchTower15.Metrics;
using WatchTower15.Testing;

try
{
    await Smoke.RunAsync();
    return 0;
}
catch (SmokeFailure failure)
{
    Console.WriteLine("FAIL " + failure.Message);
    return 1;
}
catch (Exception e)
{
    Console.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
    return 1;
}

internal sealed class SmokeFailure(string message) : Exception(message);

internal static class Smoke
{
    private static readonly string[] Variables = { "WT15_API_KEY", "WT15_METRICS_TOKEN", "WT15_LOGS_TOKEN", "WT15_API_URL", "WT15_INGEST_URL" };

    private static void Ok(string line) => Console.WriteLine("ok   " + line);

    internal static async Task RunAsync()
    {
        var ir = Read("WT15_SMOKE_IR");
        var names = Read("WT15_SMOKE_LOCK").GetProperty("operations");
        var key = Environment.GetEnvironmentVariable("WT15_API_KEY");
        foreach (var variable in Variables)
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        var client = new WatchTower15Client(new WatchTower15ClientOptions());
        Ok("a client with no credential builds");

        var areas = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;
        foreach (var op in V1(ir))
        {
            var id = op.GetProperty("id").GetString()!;
            if (!names.TryGetProperty(id, out var name))
            {
                throw new SmokeFailure($"{id}: the lock does not hold it");
            }

            var (area, method) = Split(name.GetString()!);
            if (area is null)
            {
                Require(typeof(WatchTower15Client).GetMethod(method) is not null, $"WatchTower15Client has no method {method}");
                areas.Add("me");
            }
            else
            {
                var property = typeof(WatchTower15Client).GetProperty(area);
                Require(property is not null && property.GetValue(client) is not null && property.PropertyType.GetMethod(method) is not null, $"WatchTower15Client lacks {area}.{method}");
                areas.Add(area);
            }

            total++;
        }

        Ok($"{total} operations in {areas.Count} areas");
        Require(client.Scans.GetType().GetMethod("WaitUntilFinishedAsync") is not null, "Scans.WaitUntilFinishedAsync is not a method");
        Ok("Scans.WaitUntilFinishedAsync is a method");

        try
        {
            await client.RequestAsync(HttpMethod.Get, "/me");
            throw new SmokeFailure("RequestAsync with no key was not refused");
        }
        catch (ClientConfigurationException e) when (e.Message.Contains("WT15_API_KEY", StringComparison.Ordinal))
        {
            Ok("RequestAsync with no key throws ClientConfigurationException naming WT15_API_KEY");
        }

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddWatchTower15(_ => { });
        builder.Services.AddWatchTower15Fakes();
        builder.Logging.AddWatchTower15(o => o.Stream = "smoke");
        using (var host = builder.Build())
        {
            await host.StartAsync();
            host.Services.GetRequiredService<WatchTower15Aggregator>().Increment("smoke.count");
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Smoke").Log(LogLevel.Information, "smoke from the host");
            await host.StopAsync();
            var transport = host.Services.GetRequiredService<FakeTransport>();
            var aggregator = host.Services.GetRequiredService<FakeAggregator>();
            var ours = transport.PushedLines.Count(l => l.TryGetProperty("message", out var m) && (m.GetString() ?? string.Empty).Contains("smoke from the host", StringComparison.Ordinal));
            Require(ours == 1 && aggregator.Increments.Count == 1, $"the host's fakes recorded {ours} line(s) of the smoke and {aggregator.Increments.Count} increment(s)");
            Ok($"a host with AddWatchTower15 and its fakes started and stopped: its line among {transport.PushedLines.Count} recorded and one increment, nothing sent");
        }

        var (fake, fakeTransport) = FakeClient.Create();
        using (var serilog = new LoggerConfiguration().WriteTo.WatchTower15(fake, "smoke").CreateLogger())
        {
            serilog.Information("smoke from serilog");
        }

        Require(fakeTransport.PushedLines.Count == 1, $"the Serilog sink pushed {fakeTransport.PushedLines.Count} line(s) at its close");
        Ok("a Serilog logger with the sink closed: one line pushed to the fake");
        Console.WriteLine("smoke: offline checks passed");

        if (string.IsNullOrEmpty(key))
        {
            Console.WriteLine("smoke: passed");
            return;
        }

        var live = new WatchTower15Client(key);
        var me = await live.MeAsync();
        Ok($"MeAsync: HTTP {me.Info.Status}");
        var lists = 0;
        foreach (var op in V1(ir))
        {
            if (op.GetProperty("method").GetString() != "GET" || !op.GetProperty("paged").GetBoolean() || op.GetProperty("path_params").GetArrayLength() > 0
                || op.GetProperty("query_params").EnumerateArray().Any(q => q.GetProperty("required").GetBoolean()))
            {
                continue;
            }

            var id = op.GetProperty("id").GetString()!;
            var (area, method) = Split(names.GetProperty(id).GetString()!);
            var rows = await FirstPageRowsAsync(typeof(WatchTower15Client).GetProperty(area!)!.GetValue(live)!, method);
            Ok($"{id}: {rows} row(s)");
            lists++;
        }

        Ok($"{lists} list operations read at Limit 1");
        var seen = 0;
        await foreach (var _ in live.Servers.ListAsync(new ServersListOptions { Limit = 1 }))
        {
            if (++seen == 3)
            {
                break;
            }
        }

        Ok($"await foreach over Servers.ListAsync at Limit 1 gave {seen} item(s)");
        var envelope = await live.RequestAsync(HttpMethod.Get, "/me");
        Require(envelope.Value.TryGetProperty("data", out _), "RequestAsync GET /me answered no data");
        Ok($"RequestAsync GET /me: HTTP {envelope.Info.Status}, data present");
        Console.WriteLine("smoke: passed");
    }

    /// <summary>A file named by a variable the recipe sets, as JSON; a failure names the variable.</summary>
    private static JsonElement Read(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path))
        {
            throw new SmokeFailure($"{variable} is not set: the smoke reads it from the file the recipe names there");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            return document.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new SmokeFailure($"{variable} ({path}) cannot be read: the smoke needs it ({e.Message})");
        }
    }

    private static IEnumerable<JsonElement> V1(JsonElement ir)
        => ir.GetProperty("operations").EnumerateArray().Where(op => op.GetProperty("document").GetString() == "v1");

    /// <summary>A lock name, <c>Area.MethodAsync</c> or a method of the client itself (<c>MeAsync</c>).</summary>
    private static (string? Area, string Method) Split(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? (null, name) : (name[..dot], name[(dot + 1)..]);
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
        {
            throw new SmokeFailure(failure);
        }
    }

    /// <summary>Calls a list by reflection with its options at Limit 1 and answers the rows of its first page.</summary>
    private static async Task<int> FirstPageRowsAsync(object area, string method)
    {
        var info = area.GetType().GetMethod(method) ?? throw new SmokeFailure($"{area.GetType().Name} has no method {method}");
        var args = info.GetParameters().Select(p =>
        {
            if (p.ParameterType == typeof(CancellationToken))
            {
                return (object?)CancellationToken.None;
            }

            if (p.ParameterType == typeof(RequestOptions))
            {
                return null;
            }

            var options = Activator.CreateInstance(p.ParameterType)!;
            var limit = p.ParameterType.GetProperty("Limit") ?? throw new SmokeFailure($"{p.ParameterType.Name} has no Limit");
            limit.SetValue(options, 1L);
            return options;
        }).ToArray();
        var pageable = info.Invoke(area, args)!;
        var item = pageable.GetType();
        while (!(item.IsGenericType && item.GetGenericTypeDefinition() == typeof(AsyncPageable<>)))
        {
            item = item.BaseType ?? throw new SmokeFailure($"{method} answers no list");
        }

        var first = typeof(Smoke).GetMethod(nameof(RowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(item.GetGenericArguments()[0]);
        return await (Task<int>)first.Invoke(null, new[] { pageable })!;
    }

    private static async Task<int> RowsAsync<T>(AsyncPageable<T> pageable)
        where T : notnull
    {
        await foreach (var page in pageable.AsPages())
        {
            return page.Values.Count;
        }

        return 0;
    }
}
