using System.Reflection;
using System.Text;
using System.Text.Json;
using WatchTower15.Internal;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.3 G1, G3, G4, G6, G14: the generated operations through the runner, the query encoder, the body writers, instants, the model factory and keys.</summary>
public class OperationTests
{
    private const string Uuid = "0e8f4c2a-5b1d-4f3e-9a7c-2d6b8e1f0a39";

    private static readonly string[] NameField = { "name" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WatchTower15Client Client, RecordingHandler Handler) Client(Func<RecordedRequest, int, HttpResponseMessage> answer)
    {
        var handler = new RecordingHandler(answer);
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            Transport = handler,
            TimeProvider = new RecordingClock(),
        });
        client.Pipeline.RandomFraction = () => 0;
        return (client, handler);
    }

    private static Func<RecordedRequest, int, HttpResponseMessage> Data(string json) => (_, _) => RecordingHandler.Json(200, "{\"data\":" + json + "}");

    private static string Query(Action<QueryBuilder> build)
    {
        var query = new QueryBuilder();
        build(query);
        return query.Build();
    }

    private static string QueryOf(IOperationOptions options) => Query(options.WriteQuery);

    private static string BodyOf(IOperationOptions options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            options.WriteBody(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool IsUuidV4(string? text)
        => text is not null && Guid.TryParseExact(text, "D", out _) && text.Length == 36 && text[14] == '4' && "89ab".Contains(text[19], StringComparison.Ordinal)
           && string.Equals(text, text.ToLowerInvariant(), StringComparison.Ordinal);

    [Fact]
    public async Task G1ViewDecodesTheModelAndEncodesThePath()
    {
        var (client, handler) = Client(Data("{\"uuid\":\"" + Uuid + "\",\"name\":\"web-1\",\"active\":true,\"archived_at\":1798761600000,\"cpu_cores\":4}"));
        ServersView server = await client.Servers.ViewAsync("a b/c~é", cancellationToken: Ct);
        Assert.Equal(Uuid, server.Uuid);
        Assert.Equal("web-1", server.Name);
        Assert.True(server.Active);
        Assert.Equal(4, server.CpuCores);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000), server.ArchivedAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://rest.example.test/v1/servers/a%20b%2Fc~%C3%A9", request.Url.OriginalString);
        Assert.Null(request.Header("Idempotency-Key"));
        Assert.Empty(request.Body);
    }

    [Fact]
    public async Task G1APathWithAnEnumIsItsText()
    {
        var (client, handler) = Client((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        var response = await client.Servers.ClearIndicatorPolicyAsync(Uuid, Indicator.TmpExecutable, cancellationToken: Ct);
        Assert.Equal(204, response.Info.Status);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"https://rest.example.test/v1/servers/{Uuid}/indicator-policies/tmp_executable", request.Url.OriginalString);
    }

    [Fact]
    public async Task G1AnEmptyPathValueIsRefusedBeforeAnyRequest()
    {
        var (client, handler) = Client(Data("{}"));
        var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Servers.ViewAsync(string.Empty, cancellationToken: Ct));
        Assert.Contains("server_uuid", e.Message, StringComparison.Ordinal);
        Assert.Contains("public.servers.view", e.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void G1TheGeneratedQueryIsSortedWithListsFlagsAndEncoding()
    {
        var options = new ServersListOptions
        {
            Search = "web 1~x&y",
            Archived = true,
            IncludeTotal = false,
            Health = new[] { Health.Critical, new Health("warning") },
            TagUuids = new[] { "t-2", "t-1" },
            PerPage = 50,
            Sort = new ServersListSort("name"),
        };
        Assert.Equal(
            "archived=1&health[]=critical&health[]=warning&include_total=0&per_page=50&search=web%201~x%26y&sort=name&tag_uuids[]=t-2&tag_uuids[]=t-1",
            QueryOf(options));
        Assert.Equal(string.Empty, QueryOf(new ServersListOptions()));
    }

    [Fact]
    public void G1TheEncoderFollowsPhpForEveryKind()
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_123);
        Assert.Equal(
            "a%20b=x&at=1798761600123&f=0&list[]=x%20y&list[]=%C3%A9&n=-42&r=0.1&t=1&when[]=1798761600123",
            Query(q =>
            {
                q.Add("t", true);
                q.Add("f", false);
                q.Add("n", -42L);
                q.Add("r", 0.1);
                q.Add("at", at);
                q.Add("unset", (string?)null);
                q.Add("unset_flag", (bool?)null);
                q.AddList("list", new[] { "x y", null, "é" });
                q.AddList("when", new[] { at });
                q.AddList("none", (IEnumerable<string?>?)null);
                q.Add("a b", "x");
            }));
        Assert.Equal("-._~AZaz09%21%2A%27%28%29", QueryBuilder.Encode("-._~AZaz09!*'()"));
    }

    [Fact]
    public void G3AnInstantIsEpochMillisecondsInUtc()
    {
        var model = JsonSerializer.Deserialize("{\"completed_at\":1798761600123,\"queued_at\":null}", WatchTower15JsonContext.Default.ScansView)!;
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_123), model.CompletedAt);
        Assert.Equal(TimeSpan.Zero, model.CompletedAt!.Value.Offset);
        Assert.Null(model.QueuedAt);
        Assert.Null(model.StartedAt);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("{\"completed_at\":\"yesterday\"}", WatchTower15JsonContext.Default.ScansView));

        var at = new DateTimeOffset(2027, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(2));
        var written = JsonSerializer.Serialize(WatchTower15ModelFactory.ScansView(completedAt: at), WatchTower15JsonContext.Default.ScansView);
        Assert.Contains("\"completed_at\":" + at.ToUnixTimeMilliseconds(), written, StringComparison.Ordinal);
        Assert.Contains("\"queued_at\":null", written, StringComparison.Ordinal);
    }

    [Fact]
    public void G3TheModelFactoryBuildsEachModelKind()
    {
        // A model, its unknown fields copied.
        var extra = new Dictionary<string, JsonElement> { ["region"] = JsonDocument.Parse("\"eu\"").RootElement };
        var view = WatchTower15ModelFactory.ServersView(uuid: Uuid, name: "web-1", active: true, cpuCores: 4, additionalProperties: extra);
        Assert.Equal(Uuid, view.Uuid);
        Assert.Equal("web-1", view.Name);
        Assert.True(view.Active);
        Assert.Equal(4, view.CpuCores);
        Assert.Equal("eu", view.AdditionalProperties["region"].GetString());
        extra.Clear();
        Assert.Single(view.AdditionalProperties);
        Assert.Empty(WatchTower15ModelFactory.ServersView().AdditionalProperties);

        // An open enum on a model.
        var created = WatchTower15ModelFactory.DomainsCreate(status: DomainsCreateStatus.Pending);
        Assert.Equal(DomainsCreateStatus.Pending, created.Status);

        // A tuple, written as its JSON array.
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000);
        var next = WatchTower15ModelFactory.DomainsCreateNextScans(
            WatchTower15ModelFactory.DomainsCreateNextScansDns(at: at),
            WatchTower15ModelFactory.DomainsCreateNextScansExpiry(),
            WatchTower15ModelFactory.DomainsCreateNextScansSsl());
        Assert.Equal(at, next.Dns.At);
        Assert.Equal(JsonValueKind.Array, next.RawJson.ValueKind);
        Assert.Equal(3, next.RawJson.GetArrayLength());
        Assert.Equal(1_798_761_600_000, next.RawJson[0].GetProperty("at").GetInt64());

        // A union holding one member.
        var item = WatchTower15ModelFactory.ServersSecurityFindingsItem(WatchTower15ModelFactory.ServersSecurityFindingsItemPosture(kev: true));
        Assert.Equal("ServersSecurityFindingsItemPosture", item.Variant);
        Assert.True(item.TryGetServersSecurityFindingsItemPosture(out var posture));
        Assert.True(posture.Kev);
        Assert.False(item.TryGetServersSecurityFindingsItemVulnerability(out _));
        Assert.Equal("posture", item.RawJson.GetProperty("kind").GetString());
    }

    [Fact]
    public void G4AnOptionalBodyFieldIsLeftOutUnsetWrittenAsNullOrAsItsValue()
    {
        Assert.Equal("{}", BodyOf(new DatabasesUpdateOptions()));
        Assert.Equal("{\"description\":null}", BodyOf(new DatabasesUpdateOptions { Description = null }));
        Assert.Equal("{\"endpoint_port\":0}", BodyOf(new DatabasesUpdateOptions { EndpointPort = 0 }));
        Assert.Equal("{\"storage\":{\"ceiling_gib\":null}}", BodyOf(new DatabasesUpdateOptions { Storage = new() { CeilingGib = null } }));
        Assert.Equal("{\"storage\":{}}", BodyOf(new DatabasesUpdateOptions { Storage = new() }));
    }

    [Fact]
    public void G4UnsetAndNullQueryInputsAreBothLeftOut()
    {
        Assert.Equal(string.Empty, QueryOf(new ServersListOptions { Search = null, Archived = null, Health = null }));
    }

    [Fact]
    public async Task G4ARequiredFalseIsWrittenAndANestedNullTooOnTheWire()
    {
        var (client, handler) = Client(Data("{\"uuid\":\"" + Uuid + "\"}"));
        await client.Domains.UpdateAsync(Uuid, new DomainsUpdateOptions(active: false), cancellationToken: Ct);
        await client.Databases.UpdateAsync(Uuid, new DatabasesUpdateOptions { Storage = new() { CeilingGib = null } }, cancellationToken: Ct);
        var requests = handler.Requests;
        Assert.Equal(HttpMethod.Put, requests[0].Method);
        Assert.Equal("{\"active\":false}", Encoding.UTF8.GetString(requests[0].Body));
        Assert.Equal("application/json", requests[0].Header("Content-Type"));
        Assert.Equal("{\"storage\":{\"ceiling_gib\":null}}", Encoding.UTF8.GetString(requests[1].Body));
        Assert.Equal($"https://rest.example.test/v1/databases/{Uuid}", requests[1].Url.OriginalString);
    }

    [Fact]
    public async Task G6AWriteIsKeyedWithOneUuidV4KeptAcrossRetries()
    {
        var (client, handler) = Client((_, n) => n < 2
            ? RecordingHandler.Json(503, "{\"type\":\"x\",\"title\":\"t\",\"status\":503,\"code\":\"service_unavailable\",\"detail\":\"Down.\"}")
            : RecordingHandler.Json(201, "{\"data\":{\"uuid\":\"" + Uuid + "\",\"name\":\"Team\"}}"));
        TagGroupsCreate group = await client.TagGroups.CreateAsync(new TagGroupsCreateOptions("Team"), cancellationToken: Ct);
        Assert.Equal("Team", group.Name);
        var requests = handler.Requests;
        Assert.Equal(3, requests.Count);
        var key = requests[0].Header("Idempotency-Key");
        Assert.True(IsUuidV4(key), key);
        Assert.All(requests, r => Assert.Equal(key, r.Header("Idempotency-Key")));
        Assert.All(requests, r => Assert.Equal("{\"name\":\"Team\"}", Encoding.UTF8.GetString(r.Body)));

        await client.TagGroups.CreateAsync(new TagGroupsCreateOptions("Team"), cancellationToken: Ct);
        Assert.NotEqual(key, handler.Requests[3].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task G6TheCallersKeyIsSentAndRefusedOnARead()
    {
        var (client, handler) = Client(Data("{\"uuid\":\"" + Uuid + "\"}"));
        await client.TagGroups.CreateAsync(new TagGroupsCreateOptions("Team"), new RequestOptions { IdempotencyKey = "order-1042" }, Ct);
        Assert.Equal("order-1042", Assert.Single(handler.Requests).Header("Idempotency-Key"));

        await Assert.ThrowsAsync<ClientConfigurationException>(
            () => client.Servers.ViewAsync(Uuid, requestOptions: new RequestOptions { IdempotencyKey = "k" }, cancellationToken: Ct));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task G6AnUnmarkedWriteIsKeyedUnderConnectOnly()
    {
        var (client, handler) = Client((_, _) => RecordingHandler.Json(503, "{\"type\":\"x\",\"title\":\"t\",\"status\":503,\"code\":\"service_unavailable\",\"detail\":\"Down.\"}"));
        var unmarked = new OperationSpec("public.tagGroups.create", "POST", "/tag-groups", Array.Empty<string>(), Array.Empty<string>(), NameField, true, false,
            PageForm.None, RetryPolicy.ConnectOnly, Array.Empty<string>(), 201, OperationShape.Data, false);
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.Runner.SendAsync(unmarked, Array.Empty<string>(), new TagGroupsCreateOptions("Team"),
            WatchTower15JsonContext.Default.TagGroupsCreate, null, Ct));
        var request = Assert.Single(handler.Requests);
        Assert.True(IsUuidV4(request.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task G6ABodyOperationWithNoPropertySetSendsAnEmptyObject()
    {
        var (client, handler) = Client(Data("{\"uuid\":\"" + Uuid + "\"}"));
        await client.Servers.UpdateAsync(Uuid, cancellationToken: Ct);
        await client.Servers.UpdateAsync(Uuid, new ServersUpdateOptions(), cancellationToken: Ct);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("{}", Encoding.UTF8.GetString(r.Body));
            Assert.Equal("application/json", r.Header("Content-Type"));
        });
    }

    [Fact]
    public async Task AnAnswerWithoutDataOrThatDoesNotDecodeIsUnexpected()
    {
        var (client, _) = Client((_, n) => n == 0
            ? RecordingHandler.Json(200, "{\"data\":null}", ("X-Request-Id", "req-1"))
            : RecordingHandler.Json(200, "{\"data\":{\"archived_at\":\"soon\"}}"));
        var e = await Assert.ThrowsAsync<UnexpectedResponseException>(() => client.Servers.ViewAsync(Uuid, cancellationToken: Ct));
        Assert.Equal("public.servers.view", e.Operation);
        Assert.Equal("req-1", e.RequestId);
        Assert.Equal(200, e.Status);
        await Assert.ThrowsAsync<UnexpectedResponseException>(() => client.Servers.ViewAsync(Uuid, cancellationToken: Ct));
    }

    [Fact]
    public async Task AMissingApiKeyIsRefusedBeforeAnyRequest()
    {
        var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, "{\"data\":{}}"));
        var client = new WatchTower15Client(new WatchTower15ClientOptions { LogsToken = Keys.Logs(), Transport = handler });
        var e = await Assert.ThrowsAsync<ClientConfigurationException>(() => client.Servers.ViewAsync(string.Empty, cancellationToken: Ct));
        Assert.Contains("ApiKey", e.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void G14NoPublicTypeNeedsCSharp11ToConstructOrCall()
    {
        var assembly = typeof(WatchTower15Client).Assembly;
        var problems = new List<string>();
        foreach (var type in assembly.GetExportedTypes())
        {
            if (type.GetCustomAttributesData().Any(a => a.AttributeType.Name == "RequiredMemberAttribute"))
            {
                problems.Add(type.FullName + " has required members");
            }

            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var member in type.GetMembers(All))
            {
                if (member.GetCustomAttributesData().Any(a => a.AttributeType.Name == "RequiredMemberAttribute"))
                {
                    problems.Add(type.FullName + "." + member.Name + " is required");
                }

                if (member is PropertyInfo { SetMethod: { } setter }
                    && setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit"))
                {
                    problems.Add(type.FullName + "." + member.Name + " has an init setter");
                }
            }

            foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var attribute in constructor.GetCustomAttributesData())
                {
                    if (attribute.AttributeType.Name == "CompilerFeatureRequiredAttribute")
                    {
                        problems.Add(type.FullName + " has a constructor needing a compiler feature");
                    }

                    if (attribute.AttributeType == typeof(ObsoleteAttribute) && attribute.ConstructorArguments.Count == 2 && attribute.ConstructorArguments[1].Value is true)
                    {
                        problems.Add(type.FullName + " has a constructor obsolete as an error");
                    }
                }
            }
        }

        Assert.Empty(problems);
        Assert.Contains(assembly.GetExportedTypes(), t => t == typeof(DomainsUpdateOptions));
    }

    [Fact]
    public void G14ARequiredReferenceInputGivenNullIsArgumentNullException()
    {
        var e = Assert.Throws<ArgumentNullException>(() => new TagGroupsCreateOptions(null!));
        Assert.Equal("name", e.ParamName);
    }
}
