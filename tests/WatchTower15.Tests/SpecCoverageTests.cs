using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using WatchTower15.Ingest;
using WatchTower15.Internal;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>
/// §3.4's coverage test and §9.3 G11, run when <c>WT15_SDK_SPEC_DIR</c> and <c>WT15_SDK_IR</c> are set (the recipe sets them; skipped in the public
/// repository, where neither exists). It proves every operation of the pinned spec is a method, its .NET name read from the lock's <c>operations</c>
/// group and found on the public types; the lock names no operation the spec lacks; the ingest operations map to their publishers, found by
/// reflection; the hand-written ingest types hold every property of their IR models by wire name (D16); every IR enum is open and every lock enum
/// an open struct; every <c>tests/fixtures/v1/&lt;operationId&gt;/*.json</c> answer decodes with no field lost; and
/// <see cref="WatchTower15Client.SpecVersion"/> is the pinned spec's <c>info.version</c>. The check is data in, problems out, so G11 feeds it
/// broken inputs.
/// </summary>
public class SpecCoverageTests
{
    /// <summary>The ingest operations and the publishers that serve them (D16, row 5.x); a new ingest operation is missing here, which fails.</summary>
    internal static readonly IReadOnlyDictionary<string, string> IngestPublishers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["metricSources.ingest"] = "Ingest.Metrics.PushAsync",
        ["metricSources.metricsList"] = "Ingest.Metrics.ListAsync",
        ["logSources.ingest"] = "Ingest.Logs.PushAsync",
    };

    private static readonly string[] ClosedValues = { "a", "b" };

    private static readonly string[] FlagValues = { "true", "false" };

    [Fact]
    public void TheSpecIsCoveredByTheSurface()
    {
        var input = Load();
        Assert.Empty(CoverageProblems(input));
        Assert.True(input.Operations.Count(o => o.Document == "v1") >= 195);
        Assert.NotEmpty(Directory.GetDirectories(input.Fixtures!));
    }

    [Fact]
    public void G11AnOperationMissingFromTheLockFails()
    {
        var input = Load();
        var lockWithout = input.Lock.Where(p => p.Key != "public.servers.view").ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        Assert.Contains("the lock holds no name for the operation public.servers.view", CoverageProblems(input with { Lock = lockWithout }));

        var renamed = input.Lock.ToDictionary(p => p.Key, p => p.Key == "public.servers.view" ? "Servers.LookAsync" : p.Value, StringComparer.Ordinal);
        Assert.Contains("the operation public.servers.view has no method Servers.LookAsync", CoverageProblems(input with { Lock = renamed }));
    }

    [Fact]
    public void G11ALockNamingAnOperationTheSpecLacksFails()
    {
        var input = Load();
        var lockWithMore = new Dictionary<string, string>(input.Lock, StringComparer.Ordinal) { ["public.servers.teleport"] = "Servers.TeleportAsync" };
        Assert.Contains("the lock names the operation public.servers.teleport, which the spec lacks", CoverageProblems(input with { Lock = lockWithMore }));
    }

    [Fact]
    public void G11AnIngestOperationUnmappedFails()
    {
        var input = Load();
        var operations = input.Operations.Append(new IrOperation("metricSources.purge", "ingest", false)).ToArray();
        Assert.Contains("the ingest operation metricSources.purge is not mapped to a publisher", CoverageProblems(input with { Operations = operations }));
    }

    [Fact]
    public void G11AFixtureWithAFieldTheModelLacksFails()
    {
        var input = Load();
        var folder = Path.Combine(Path.GetTempPath(), "wt15-coverage-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "public.servers.view"));
            File.WriteAllText(Path.Combine(folder, "public.servers.view", "extra.json"),
                "{\"data\":{\"uuid\":\"s-1\",\"name\":\"web\",\"warp_drive\":true,\"disks\":[{\"device\":\"sda\",\"spin\":1}]}}");
            Directory.CreateDirectory(Path.Combine(folder, "public.domains.view"));
            File.WriteAllText(Path.Combine(folder, "public.domains.view", "short.json"), "{\"data\":{\"uuid\":\"d-1\",\"next_scans\":[{},{}]}}");
            var problems = CoverageProblems(input with { Fixtures = folder });
            Assert.Contains(problems, p => p.Contains("extra.json has the field .warp_drive, which ServersView lacks", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Contains("extra.json has the field .disks[0].spin, which ServersView lacks", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Contains("short.json does not decode into DomainsView", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void G11AClosedEnumAndAnotherSpecVersionFail()
    {
        var input = Load();
        var enums = input.Enums.Append(new IrEnum("Closed", "v1", false, ClosedValues)).ToArray();
        Assert.Contains("the enum Closed is not open", CoverageProblems(input with { Enums = enums }));
        Assert.DoesNotContain(CoverageProblems(input with { Enums = input.Enums.Append(new IrEnum("Flag", "v1", false, FlagValues)).ToArray() }),
            p => p.Contains("Flag", StringComparison.Ordinal));
        Assert.Contains("SpecVersion 1.0.0+sha.5eb88f02d657 is not the spec's info.version 2.0.0", CoverageProblems(input with { Pinned = "2.0.0" }));
        var lockEnums = new Dictionary<string, string>(input.LockEnums, StringComparer.Ordinal) { ["NoSuchEnum"] = "a,b" };
        Assert.Contains("the lock's enum NoSuchEnum is not an open struct of WatchTower15.Models", CoverageProblems(input with { LockEnums = lockEnums }));
    }

    /// <summary>The hand-written ingest types and the IR's ingest models they stand for, held to them property by property, by wire name (D16).</summary>
    private static readonly (string Model, Type Type)[] IngestTypes =
    {
        ("MetricPoint", typeof(MetricPoint)),
        ("LogLine", typeof(LogLine)),
        ("MetricSourcesMetricsList", typeof(MetricSourceListing)),
        ("MetricSourcesMetricsListLimits", typeof(MetricSourceLimits)),
        ("MetricSourcesMetricsListMetricsItem", typeof(SourceMetric)),
    };

    /// <summary><see cref="IngestResult"/> folds the chunks' answers, so each property of the IR's answers maps to its property by name.</summary>
    private static readonly Dictionary<string, string> IngestFold = new(StringComparer.Ordinal)
    {
        ["accepted"] = nameof(IngestResult.Accepted),
        ["batch_id"] = nameof(IngestResult.BatchIds),
        ["points"] = nameof(IngestResult.Count),
        ["lines"] = nameof(IngestResult.Count),
        ["rejected"] = nameof(IngestResult.Rejected),
    };

    [Fact]
    public void G11AnIngestOperationWhosePublisherMethodIsMissingFails()
    {
        var input = Load();
        var publishers = new Dictionary<string, string>(input.Publishers, StringComparer.Ordinal)
        {
            ["logSources.ingest"] = "Ingest.Logs.SendAsync",
            ["metricSources.metricsList"] = "Ingest.Gauges.ListAsync",
        };
        var problems = CoverageProblems(input with { Publishers = publishers });
        Assert.Equal(
            "the ingest operation logSources.ingest has no publisher method Ingest.Logs.SendAsync\n"
            + "the ingest operation metricSources.metricsList has no publisher method Ingest.Gauges.ListAsync",
            string.Join("\n", problems));
    }

    [Fact]
    public void G11AnIngestPropertyTheHandWrittenTypesLackFails()
    {
        var input = Load();
        var models = input.IngestModels.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        models["MetricPoint"] = models["MetricPoint"].Append("brand_new").ToArray();
        models["LogSourcesIngest"] = models["LogSourcesIngest"].Append("lines_dropped").ToArray();
        models["MetricSourcesIngestRejected"] = models["MetricSourcesIngestRejected"].Append("brand_new_reason").ToArray();
        models.Remove("MetricSourcesMetricsListLimits");
        var problems = CoverageProblems(input with { IngestModels = models });
        Assert.Equal(
            "IngestResult has no property for the property lines_dropped of the IR's LogSourcesIngest\n"
            + "MetricPoint lacks the property brand_new of the IR's MetricPoint\n"
            + "RejectionReason lacks brand_new_reason of the IR's MetricSourcesIngestRejected\n"
            + "the IR has no ingest model MetricSourcesMetricsListLimits",
            string.Join("\n", problems));
    }

    internal sealed record IrOperation(string Id, string Document, bool Paged);

    internal sealed record IrEnum(string Name, string Document, bool Open, IReadOnlyList<string> Values);

    internal sealed record CoverageInput(
        IReadOnlyList<IrOperation> Operations,
        IReadOnlyList<IrEnum> Enums,
        IReadOnlyDictionary<string, string> Lock,
        IReadOnlyDictionary<string, string> LockEnums,
        IReadOnlyCollection<string> Table,
        IReadOnlyDictionary<string, string> Publishers,
        string? Fixtures,
        string SpecVersion,
        string Pinned,
        IReadOnlyDictionary<string, IReadOnlyList<string>> IngestModels);

    /// <summary>The whole check: an empty result means every claim holds.</summary>
    internal static List<string> CoverageProblems(CoverageInput input)
    {
        var problems = new List<string>();
        var inIr = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in input.Operations)
        {
            inIr.Add(operation.Id);
            if (operation.Document == "ingest")
            {
                if (!input.Publishers.TryGetValue(operation.Id, out var publisher))
                {
                    problems.Add($"the ingest operation {operation.Id} is not mapped to a publisher");
                }
                else if (PublisherMethod(publisher) is null)
                {
                    problems.Add($"the ingest operation {operation.Id} has no publisher method {publisher}");
                }

                continue;
            }

            if (!input.Table.Contains(operation.Id))
            {
                problems.Add($"the operation {operation.Id} is not in the operation table");
            }

            if (!input.Lock.TryGetValue(operation.Id, out var name))
            {
                problems.Add($"the lock holds no name for the operation {operation.Id}");
                continue;
            }

            var method = MethodOf(name);
            if (method is null)
            {
                problems.Add($"the operation {operation.Id} has no method {name}");
                continue;
            }

            if (input.Fixtures is not null)
            {
                problems.AddRange(FixtureProblems(input.Fixtures, operation.Id, method));
            }
        }

        foreach (var id in input.Lock.Keys)
        {
            if (!inIr.Contains(id))
            {
                problems.Add($"the lock names the operation {id}, which the spec lacks");
            }
        }

        foreach (var e in input.Enums)
        {
            if (e.Document == "v1" && !e.Open && !BooleanLike(e.Values))
            {
                problems.Add($"the enum {e.Name} is not open");
            }
        }

        foreach (var name in input.LockEnums.Keys)
        {
            var type = typeof(WatchTower15Client).Assembly.GetType("WatchTower15.Models." + name);
            var open = type is { IsValueType: true, IsPublic: true }
                && type.GetMethod("op_Implicit", new[] { typeof(string) }) is not null
                && type.GetCustomAttribute<JsonConverterAttribute>() is not null;
            if (!open)
            {
                problems.Add($"the lock's enum {name} is not an open struct of WatchTower15.Models");
            }
        }

        problems.AddRange(IngestProblems(input.IngestModels));

        if (input.SpecVersion != input.Pinned)
        {
            problems.Add($"SpecVersion {input.SpecVersion} is not the spec's info.version {input.Pinned}");
        }

        problems.Sort(StringComparer.Ordinal);
        return problems;
    }

    /// <summary>
    /// The hand-written ingest types against the IR's ingest models, by wire name (<see cref="JsonPropertyNameAttribute"/>), and
    /// <see cref="IngestResult"/>'s fold and the known <see cref="RejectionReason"/>s against the answers' properties: a property the spec adds fails.
    /// </summary>
    private static IEnumerable<string> IngestProblems(IReadOnlyDictionary<string, IReadOnlyList<string>> models)
    {
        foreach (var (model, type) in IngestTypes)
        {
            if (!models.TryGetValue(model, out var properties))
            {
                yield return "the IR has no ingest model " + model;
                continue;
            }

            var wire = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
                .Where(n => n is not null)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var property in properties.Where(p => !wire.Contains(p)))
            {
                yield return $"{type.Name} lacks the property {property} of the IR's {model}";
            }
        }

        foreach (var model in new[] { "MetricSourcesIngest", "LogSourcesIngest" })
        {
            foreach (var property in models.TryGetValue(model, out var properties) ? properties : Array.Empty<string>())
            {
                if (!IngestFold.TryGetValue(property, out var name))
                {
                    yield return $"IngestResult has no property for the property {property} of the IR's {model}";
                }
                else if (typeof(IngestResult).GetProperty(name) is null)
                {
                    yield return $"IngestResult lacks the property {name} for the property {property}";
                }
            }
        }

        var reasons = House.RejectionReasons.ToHashSet(StringComparer.Ordinal);
        foreach (var property in models.TryGetValue("MetricSourcesIngestRejected", out var rejected) ? rejected : Array.Empty<string>())
        {
            if (!reasons.Contains(property))
            {
                yield return $"RejectionReason lacks {property} of the IR's MetricSourcesIngestRejected";
            }
        }
    }

    /// <summary>A publisher's method, <c>Ingest.&lt;Group&gt;.&lt;Method&gt;</c>: the client's property, its group's property, a virtual method there.</summary>
    private static MethodInfo? PublisherMethod(string name)
    {
        var parts = name.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        var holder = typeof(WatchTower15Client).GetProperty(parts[0], BindingFlags.Public | BindingFlags.Instance);
        var group = holder?.PropertyType.GetProperty(parts[1], BindingFlags.Public | BindingFlags.Instance);
        var method = group?.PropertyType.GetMethod(parts[2], BindingFlags.Public | BindingFlags.Instance);
        return method is { IsVirtual: true } ? method : null;
    }

    /// <summary>A lock name's method: <c>MeAsync</c> on the client, or <c>&lt;Area&gt;.&lt;Method&gt;</c> on the type of the client's area property.</summary>
    private static MethodInfo? MethodOf(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return typeof(WatchTower15Client).GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        }

        var area = typeof(WatchTower15Client).GetProperty(name[..dot], BindingFlags.Public | BindingFlags.Instance);
        var method = area?.PropertyType.GetMethod(name[(dot + 1)..], BindingFlags.Public | BindingFlags.Instance);
        return method is { IsVirtual: true } ? method : null;
    }

    /// <summary>The type a fixture's <c>data</c> decodes into: a data answer's model, a list's item array, none for an empty answer.</summary>
    private static Type? AnswerType(MethodInfo method)
    {
        var type = method.ReturnType;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            type = type.GetGenericArguments()[0];
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Response<>))
        {
            return type.GetGenericArguments()[0];
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(AsyncPageable<>))
            {
                return t.GetGenericArguments()[0].MakeArrayType();
            }
        }

        return null;
    }

    private static IEnumerable<string> FixtureProblems(string fixtures, string operation, MethodInfo method)
    {
        var folder = Path.Combine(fixtures, operation);
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var answer = AnswerType(method);
            if (answer is null)
            {
                continue;
            }

            var problem = string.Empty;
            List<string> lost = new();
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(file));
                var data = document.RootElement.GetProperty("data");
                var itemType = answer.IsArray ? answer.GetElementType()! : answer;
                var typeInfo = WatchTower15JsonContext.Default.GetTypeInfo(itemType) ?? throw new NotSupportedException("The JSON context has no type " + itemType.Name + ".");
                foreach (var item in answer.IsArray ? data.EnumerateArray().ToArray() : new[] { data })
                {
                    item.Deserialize(typeInfo);
                }

                lost.AddRange(LostFields(data, answer, string.Empty));
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or NotSupportedException)
            {
                problem = $"the fixture {file} does not decode into {Name(answer)}: {e.Message}";
            }

            if (problem.Length > 0)
            {
                yield return problem;
                continue;
            }

            foreach (var path in lost)
            {
                yield return $"the fixture {file} has the field {path}, which {Name(answer)} lacks";
            }
        }
    }

    private static string Name(Type type) => type.IsArray ? type.GetElementType()!.Name + "[]" : type.Name;

    /// <summary>The keys of a JSON value that its .NET type has no property for, by path; a union, a tuple, an enum or an untyped value is taken whole.</summary>
    internal static IEnumerable<string> LostFields(JsonElement value, Type type, string path)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value.ValueKind == JsonValueKind.Array)
        {
            var item = type.IsArray ? type.GetElementType()
                : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) ? type.GetGenericArguments()[0] : null;
            if (item is null)
            {
                yield break;
            }

            var i = 0;
            foreach (var element in value.EnumerateArray())
            {
                foreach (var lost in LostFields(element, item, $"{path}[{i}]"))
                {
                    yield return lost;
                }

                i++;
            }

            yield break;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            foreach (var property in value.EnumerateObject())
            {
                foreach (var lost in LostFields(property.Value, type.GetGenericArguments()[1], path + "." + property.Name))
                {
                    yield return lost;
                }
            }

            yield break;
        }

        var known = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => (Property: p, Name: p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name))
            .Where(p => p.Name is not null)
            .ToDictionary(p => p.Name!, p => p.Property.PropertyType, StringComparer.Ordinal);
        if (known.Count == 0)
        {
            yield break;
        }

        foreach (var property in value.EnumerateObject())
        {
            if (!known.TryGetValue(property.Name, out var propertyType))
            {
                yield return path + "." + property.Name;
                continue;
            }

            foreach (var lost in LostFields(property.Value, propertyType, path + "." + property.Name))
            {
                yield return lost;
            }
        }
    }

    private static bool BooleanLike(IReadOnlyList<string> values)
        => values.Count > 0 && values.All(v => v is "true" or "false" or "1" or "0");

    /// <summary>The real inputs: the IR, the lock, the pinned spec's version, the operation table and the fixtures; skipped outside the monorepo.</summary>
    private static CoverageInput Load()
    {
        var specDir = Environment.GetEnvironmentVariable("WT15_SDK_SPEC_DIR");
        var irPath = Environment.GetEnvironmentVariable("WT15_SDK_IR");
        if (string.IsNullOrEmpty(specDir) || string.IsNullOrEmpty(irPath))
        {
            Assert.Skip("WT15_SDK_SPEC_DIR and WT15_SDK_IR are not set: the coverage test runs in the monorepo only.");
        }

        var root = Path.GetFullPath(Path.Combine(specDir!, ".."));
        using var ir = JsonDocument.Parse(File.ReadAllBytes(irPath!));
        var operations = ir.RootElement.GetProperty("operations").EnumerateArray()
            .Select(o => new IrOperation(o.GetProperty("id").GetString()!, o.GetProperty("document").GetString()!, o.GetProperty("paged").GetBoolean()))
            .ToArray();
        var enums = ir.RootElement.GetProperty("enums").EnumerateArray()
            .Select(e => new IrEnum(e.GetProperty("name").GetString()!, e.GetProperty("document").GetString()!, e.GetProperty("open").GetBoolean(),
                e.GetProperty("values").EnumerateArray().Select(v => EnumText(v.GetProperty("value"))).ToArray()))
            .ToArray();
        using var lockFile = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "dotnet", "src", "WatchTower15", "Generated", "names.lock.json")));
        var lockOperations = lockFile.RootElement.GetProperty("operations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        var lockEnums = lockFile.RootElement.GetProperty("enums").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
        using var spec = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(specDir!, "openapi-v1.json")));
        var pinned = spec.RootElement.GetProperty("info").GetProperty("version").GetString()!;
        var table = OperationTable.All.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var ingestModels = ir.RootElement.GetProperty("models").EnumerateArray()
            .Where(m => m.GetProperty("document").GetString() == "ingest")
            .ToDictionary(
                m => m.GetProperty("name").GetString()!,
                m => (IReadOnlyList<string>)(m.TryGetProperty("properties", out var properties) ? properties.EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray() : Array.Empty<string>()),
                StringComparer.Ordinal);
        return new CoverageInput(operations, enums, lockOperations, lockEnums, table, IngestPublishers, Path.Combine(root, "dotnet", "tests", "fixtures", "v1"),
            WatchTower15Client.SpecVersion, pinned, ingestModels);
    }

    private static string EnumText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Null => "null",
        _ => value.GetRawText(),
    };
}
