using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WatchTower15.Internal;
using WatchTower15.Models;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>
/// §3.6 V2: every GET operation of the pinned spec, by PHP's I2 rule (tests/integration/LiveSuiteTest.php), read from the IR (<c>WT15_IT_IR</c>) and
/// called by reflection with its .NET names from the lock (D34; Review 1, B9): what the model holds is what the server sent.
/// </summary>
public class LiveSurfaceTests
{
    /// <summary>PHP's LISTS map: a path parameter, and the area whose first row it takes.</summary>
    private static readonly Dictionary<string, string> Lists = new(StringComparer.Ordinal)
    {
        ["server_uuid"] = "servers",
        ["domain_uuid"] = "domains",
        ["service_uuid"] = "services",
        ["incident_uuid"] = "incidents",
        ["custom_metric_uuid"] = "customMetrics",
        ["database_uuid"] = "databases",
        ["server_profile_uuid"] = "serverProfiles",
        ["metric_source_uuid"] = "metricSources",
        ["log_source_uuid"] = "logSources",
        ["tag_group_uuid"] = "tagGroups",
    };

    private static readonly MethodInfo FirstPageMethod = typeof(LiveSurfaceTests).GetMethod(nameof(FirstPageObjectAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Dictionary<string, string> _first = new(StringComparer.Ordinal);

    private WatchTower15Client _client = null!;

    private Dictionary<string, string> _areas = null!;

    [Fact]
    public async Task V2EveryGetOperationAnswersWhatTheServerSent()
    {
        var ir = Ir();
        var names = Lock();
        _client = Client();
        _areas = names.GetProperty("clients").EnumerateObject()
            .ToDictionary(c => c.Value.GetProperty("area").GetString()!, c => c.Value.GetProperty("property").GetString()!, StringComparer.Ordinal);
        var operations = names.GetProperty("operations");
        var enums = ir.GetProperty("enums").EnumerateArray().ToDictionary(
            e => e.GetProperty("name").GetString()!,
            e => e.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("value").ToString()).FirstOrDefault() ?? string.Empty,
            StringComparer.Ordinal);
        string FirstEnum(JsonElement type)
            => type.TryGetProperty("kind", out var kind) && kind.GetString() == "enum" && enums.TryGetValue(type.GetProperty("enum").GetString()!, out var value)
                ? value
                : string.Empty;

        var expected = 0;
        var checkedCount = 0;
        var zeroCount = 0;
        foreach (var op in ir.GetProperty("operations").EnumerateArray())
        {
            if (op.GetProperty("document").GetString() != "v1" || op.GetProperty("method").GetString() != "GET")
            {
                continue;
            }

            expected++;
            var id = op.GetProperty("id").GetString()!;
            var paged = op.GetProperty("paged").GetBoolean();
            var zero = false;
            var pathValues = new List<string>();
            foreach (var parameter in op.GetProperty("path_params").EnumerateArray())
            {
                var name = parameter.GetProperty("name").GetString()!;
                var value = name switch
                {
                    "tag_uuid" => await FirstTagAsync(),
                    "finding_uuid" => await FirstFindingAsync(),
                    "line_uuid" => (await FirstLogLineAsync()).Uuid,
                    "scan_uuid" => await FirstScanAsync(),
                    _ when Lists.TryGetValue(name, out var area) => await FirstUuidAsync(area),
                    _ => FirstEnum(parameter.GetProperty("type")),
                };
                if (value.Length == 0)
                {
                    value = ZeroUuid;
                    zero = true;
                }

                pathValues.Add(value);
            }

            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var parameter in op.GetProperty("query_params").EnumerateArray())
            {
                if (!parameter.GetProperty("required").GetBoolean())
                {
                    continue;
                }

                var name = parameter.GetProperty("name").GetString()!;
                if (name == "entity_type")
                {
                    query[name] = "server";
                }
                else if (name == "uuid" && id == "public.logs.context")
                {
                    var line = (await FirstLogLineAsync()).Uuid;
                    zero |= line.Length == 0;
                    query[name] = line.Length > 0 ? line : ZeroUuid;
                }
                else if (name == "at" && id.StartsWith("public.logs.", StringComparison.Ordinal))
                {
                    var at = (await FirstLogLineAsync()).Time;
                    query[name] = at.Length > 0 ? at : DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                }
                else if (name == "entity_uuid")
                {
                    var server = await FirstUuidAsync("servers");
                    zero |= server.Length == 0;
                    query[name] = server.Length > 0 ? server : ZeroUuid;
                }
                else
                {
                    var value = FirstEnum(parameter.GetProperty("type"));
                    Assert.True(value.Length > 0, $"{id}: the required parameter {name} has no rule");
                    query[name] = value;
                }
            }

            if (!operations.TryGetProperty(id, out var dotnetName))
            {
                Assert.Fail($"{id}: the lock's operations group does not hold it");
            }

            Task<object?> Call() => CallAsync(id, dotnetName.GetString()!, pathValues, query, paged);
            if (zero)
            {
                var refused = await Assert.ThrowsAsync<NotFoundException>(Call);
                Assert.Equal("not_found", refused.ErrorCode);
                checkedCount++;
                zeroCount++;
                continue;
            }

            var result = await Call();
            if (Compare(result) is { } difference)
            {
                Assert.Fail($"{id} {difference}");
            }

            checkedCount++;
        }

        Assert.True(expected >= 50 && checkedCount == expected, $"checked {checkedCount} GET operations, the IR's v1 holds {expected}");
        Note($"V2: {checkedCount} GET operations checked of the IR's {expected}: {checkedCount - zeroCount} answers held by their models, {zeroCount} refused not_found for the zero uuid");
    }

    /// <summary>Calls the operation by its lock name (<c>Area.MethodAsync</c>, or <c>MeAsync</c> on the client): a response, or a list's first page.</summary>
    private async Task<object?> CallAsync(string id, string dotnetName, IReadOnlyList<string> pathValues, IReadOnlyDictionary<string, string> query, bool paged)
    {
        object target = _client;
        var method = dotnetName;
        var dot = dotnetName.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            var property = typeof(WatchTower15Client).GetProperty(dotnetName[..dot]) ?? throw new InvalidOperationException($"{id}: WatchTower15Client has no property {dotnetName[..dot]}");
            target = property.GetValue(_client)!;
            method = dotnetName[(dot + 1)..];
        }

        var info = target.GetType().GetMethod(method) ?? throw new InvalidOperationException($"{id}: {target.GetType().Name} has no method {method}");
        var parameters = info.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (i < pathValues.Count)
            {
                args[i] = Convert(pathValues[i], type);
            }
            else if (type == typeof(RequestOptions))
            {
                args[i] = null;
            }
            else if (type == typeof(CancellationToken))
            {
                args[i] = Ct;
            }
            else
            {
                args[i] = Options(id, type, query, paged);
            }
        }

        object? answer;
        try
        {
            answer = info.Invoke(target, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }

        if (answer is Task task)
        {
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        var pageable = PageableItem(answer!.GetType()) ?? throw new InvalidOperationException($"{id} answered {answer.GetType().Name}");
        var first = (Task<object>)FirstPageMethod.MakeGenericMethod(pageable).Invoke(null, new[] { answer })!;
        return await first;
    }

    private static async Task<object> FirstPageObjectAsync<T>(AsyncPageable<T> pageable)
        where T : notnull
        => await FirstPageAsync(pageable);

    private static Type? PageableItem(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(AsyncPageable<>))
            {
                return t.GetGenericArguments()[0];
            }
        }

        return null;
    }

    /// <summary>The options a call takes: the required query parameters by its constructor (wire names), and a paged list at <c>Limit</c> 1.</summary>
    private static object Options(string id, Type type, IReadOnlyDictionary<string, string> query, bool paged)
    {
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = constructor.GetParameters().Select(p =>
        {
            var wire = Snake(p.Name!);
            if (!query.TryGetValue(wire, out var value))
            {
                throw new InvalidOperationException($"{id}: {type.Name} requires {wire}, which V2 has no value for");
            }

            return Convert(value, p.ParameterType);
        }).ToArray();
        var options = constructor.Invoke(args);
        if (paged && type.GetProperty("Limit") is { CanWrite: true } limit)
        {
            limit.SetValue(options, 1L);
        }

        return options;
    }

    private static string Snake(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsUpper(c))
            {
                text.Append('_').Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private static object Convert(string value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return value;
        }

        if (type == typeof(long))
        {
            return long.Parse(value, CultureInfo.InvariantCulture);
        }

        if (type == typeof(bool))
        {
            return bool.Parse(value);
        }

        // An enum of the SDK: a struct built from its wire value.
        return Activator.CreateInstance(type, value)!;
    }

    /// <summary>Where the model fails to hold what the server sent (<see cref="Holds"/>), for a response or a page and its meta; null when it holds.</summary>
    private static string? Compare(object? result)
    {
        switch (result)
        {
            case Response response when response.GetType().GetProperty("Value") is { } valueProperty:
                {
                    using var envelope = JsonDocument.Parse(response.Info.Body);
                    return Holds(envelope.RootElement.GetProperty("data"), Written(valueProperty.GetValue(response)), "data");
                }

            case Response:
                return null;
            default:
                {
                    var page = result ?? throw new InvalidOperationException("no answer");
                    var info = (ResponseInfo)page.GetType().GetProperty("Info")!.GetValue(page)!;
                    using var envelope = JsonDocument.Parse(info.Body);
                    var rows = envelope.RootElement.GetProperty("data");
                    var values = ((System.Collections.IEnumerable)page.GetType().GetProperty("Values")!.GetValue(page)!).Cast<object?>().ToList();
                    if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != values.Count)
                    {
                        return $"data: {rows.ValueKind} with {(rows.ValueKind == JsonValueKind.Array ? rows.GetArrayLength() : 0)} rows sent, {values.Count} in the page";
                    }

                    for (var i = 0; i < values.Count; i++)
                    {
                        if (Holds(rows[i], Written(values[i]), $"data[{i}]") is { } difference)
                        {
                            return difference;
                        }
                    }

                    if (page.GetType().GetProperty("Meta") is { } meta && envelope.RootElement.TryGetProperty("meta", out var sentMeta))
                    {
                        return Holds(sentMeta, Written(meta.GetValue(page)), "meta");
                    }

                    return null;
                }
        }
    }

    /// <summary>A decoded value written back through the SDK's own JSON context.</summary>
    private static JsonElement Written(object? value)
    {
        if (value is null)
        {
            return JsonDocument.Parse("null").RootElement.Clone();
        }

        if (value is JsonElement element)
        {
            return element;
        }

        var typeInfo = WatchTower15JsonContext.Default.GetTypeInfo(value.GetType()) ?? throw new InvalidOperationException($"the JSON context has no type {value.GetType().Name}");
        return JsonSerializer.SerializeToElement(value, typeInfo);
    }

    /// <summary>The uuid of the first row of an area's list (by the lock's area property), empty when the list is.</summary>
    private async Task<string> FirstUuidAsync(string area)
    {
        if (!_first.TryGetValue(area, out var uuid))
        {
            var property = _areas.TryGetValue(area, out var p) ? p : throw new InvalidOperationException($"the lock's clients group has no area {area}");
            var page = await CallAsync("public." + area + ".list", property + ".ListAsync", Array.Empty<string>(), new Dictionary<string, string>(), paged: true);
            uuid = FirstOf(page);
            _first[area] = uuid;
        }

        return uuid;
    }

    /// <summary>The uuid of a page's first row, empty when it has none.</summary>
    private static string FirstOf(object? page)
    {
        var values = ((System.Collections.IEnumerable)page!.GetType().GetProperty("Values")!.GetValue(page)!).Cast<object?>().ToList();
        return values.Count > 0 && Written(values[0]).TryGetProperty("uuid", out var uuid) ? uuid.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>The first tag of the first group that has one (the tags list answers groups, each with its tags).</summary>
    private async Task<string> FirstTagAsync()
    {
        if (!_first.TryGetValue("tag", out var uuid))
        {
            var page = await FirstPageAsync(_client.Tags.ListAsync(new TagsListOptions { Limit = 100 }, cancellationToken: Ct));
            uuid = page.Values.SelectMany(g => g.Tags).Select(t => t.Uuid).FirstOrDefault(u => !string.IsNullOrEmpty(u)) ?? string.Empty;
            _first["tag"] = uuid;
        }

        return uuid;
    }

    /// <summary>The first row of the first server's security findings.</summary>
    private async Task<string> FirstFindingAsync()
    {
        if (!_first.TryGetValue("finding", out var uuid))
        {
            var server = await FirstUuidAsync("servers");
            uuid = server.Length == 0 ? string.Empty
                : FirstOf(await FirstPageAsync(_client.Servers.SecurityFindingsAsync(server, new ServersSecurityFindingsOptions { Limit = 1 }, cancellationToken: Ct)));
            _first["finding"] = uuid;
        }

        return uuid;
    }

    /// <summary>The first <c>dns</c> scan of the first domain.</summary>
    private async Task<string> FirstScanAsync()
    {
        if (!_first.TryGetValue("scan", out var uuid))
        {
            var domain = await FirstUuidAsync("domains");
            uuid = domain.Length == 0 ? string.Empty
                : FirstOf(await FirstPageAsync(_client.Domains.ScansAsync(domain, new DomainsScansOptions(DomainsScanType.Dns) { Limit = 1 }, cancellationToken: Ct)));
            _first["scan"] = uuid;
        }

        return uuid;
    }

    /// <summary>The first line of the log search: its uuid and its time (WT15-API-00028: a line's reads take its uuid and the at bounding its lookup).</summary>
    private async Task<(string Uuid, string Time)> FirstLogLineAsync()
    {
        if (!_first.TryGetValue("line", out var uuid))
        {
            var page = await FirstPageAsync(_client.Logs.SearchAsync(new LogsSearchOptions { Limit = 1 }, cancellationToken: Ct));
            var first = page.Values.Count > 0 ? page.Values[0] : null;
            uuid = first is { Uuid: { Length: > 0 }, Time: { Length: > 0 } } ? first.Uuid : string.Empty;
            _first["line"] = uuid;
            _first["lineAt"] = uuid.Length > 0 ? first!.Time! : string.Empty;
        }

        return (uuid, _first["lineAt"]);
    }
}
