using System.Text;
using System.Text.Json;
using WatchTower15.Internal;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.3 G2, G13: unknown fields and enum values kept, tuples and unions decoded by D8's rule and written back as received.</summary>
public class DecodingTests
{
    private const string Uuid = "0e8f4c2a-5b1d-4f3e-9a7c-2d6b8e1f0a39";

    private const string Dns = "{\"at\":1798761600000}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WatchTower15Client Client, RecordingHandler Handler) Client(string body)
    {
        var handler = new RecordingHandler((_, _) => RecordingHandler.Json(200, body));
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            Transport = handler,
            TimeProvider = new RecordingClock(),
        });
        return (client, handler);
    }

    private static string NextScans(int count)
        => "[" + string.Join(",", Enumerable.Range(0, count).Select(i => i switch { 0 => Dns, 1 => "{\"at\":null}", 2 => "{}", _ => "{\"extra\":" + i + "}" })) + "]";

    [Fact]
    public async Task G2AnUnknownFieldAndAnUnknownEnumValueAreKept()
    {
        var body = "{\"data\":{\"uuid\":\"" + Uuid + "\",\"name\":\"example.com\",\"status\":\"archived\",\"zone\":{\"id\":7},\"next_scans\":" + NextScans(3) + "}}";
        var (client, _) = Client(body);
        var response = await client.Domains.ViewAsync(Uuid, cancellationToken: Ct);
        DomainsView view = response;
        Assert.Equal("archived", view.Status.ToString());
        Assert.True(view.Status == new DomainsCreateStatus("archived"));
        Assert.True(view.Status != DomainsCreateStatus.Active);
        Assert.Equal(7, view.AdditionalProperties["zone"].GetProperty("id").GetInt32());
        Assert.False(view.AdditionalProperties.ContainsKey("name"));
        Assert.Equal(body, Encoding.UTF8.GetString(response.Info.Body.ToArray()));

        // Written back, the unknown field and value go out as received.
        var written = JsonSerializer.Serialize(view, WatchTower15JsonContext.Default.DomainsView);
        Assert.Contains("\"status\":\"archived\"", written, StringComparison.Ordinal);
        Assert.Contains("\"zone\":{\"id\":7}", written, StringComparison.Ordinal);
    }

    [Fact]
    public void G2AnEnumsValuesAreTheirJsonText()
    {
        Assert.Equal(Authorised.Value1, JsonSerializer.Deserialize("1", WatchTower15JsonContext.Default.Authorised));
        Assert.Equal(Authorised.Value1, JsonSerializer.Deserialize("\"1\"", WatchTower15JsonContext.Default.Authorised));
        Assert.Equal(Authorised.True, JsonSerializer.Deserialize("true", WatchTower15JsonContext.Default.Authorised));
        Assert.Equal("2.50", JsonSerializer.Deserialize("2.50", WatchTower15JsonContext.Default.Authorised).ToString());
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("{}", WatchTower15JsonContext.Default.Authorised));
        Authorised taken = "anything";
        Assert.Equal("\"anything\"", JsonSerializer.Serialize(taken, WatchTower15JsonContext.Default.Authorised));
    }

    [Fact]
    public async Task G13ATupleReadsItsPositionsKeepsALongerAnswerAndRefusesAShorter()
    {
        var (three, _) = Client("{\"data\":{\"uuid\":\"" + Uuid + "\",\"next_scans\":" + NextScans(3) + "}}");
        var scans = (await three.Domains.ViewAsync(Uuid, cancellationToken: Ct)).Value.NextScans;
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000), scans.Dns.At);
        Assert.Null(scans.Expiry.At);
        Assert.NotNull(scans.Ssl);
        Assert.Equal(3, scans.RawJson.GetArrayLength());
        Assert.Equal(NextScans(3), JsonSerializer.Serialize(scans, WatchTower15JsonContext.Default.DomainsViewNextScans));

        var (four, _) = Client("{\"data\":{\"uuid\":\"" + Uuid + "\",\"next_scans\":" + NextScans(4) + "}}");
        var longer = (await four.Domains.ViewAsync(Uuid, cancellationToken: Ct)).Value.NextScans;
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000), longer.Dns.At);
        Assert.Equal(4, longer.RawJson.GetArrayLength());
        Assert.Equal(3, longer.RawJson[3].GetProperty("extra").GetInt32());

        var (two, _) = Client("{\"data\":{\"uuid\":\"" + Uuid + "\",\"next_scans\":" + NextScans(2) + "}}");
        var e = await Assert.ThrowsAsync<UnexpectedResponseException>(() => two.Domains.ViewAsync(Uuid, cancellationToken: Ct));
        Assert.Contains("DomainsViewNextScans", e.Message, StringComparison.Ordinal);
        Assert.Equal("public.domains.view", e.Operation);
    }

    [Fact]
    public void G13AUnionIsChosenByItsConstForThatMemberOnly()
    {
        var json = "{\"kind\":\"vulnerability\",\"uuid\":\"f-1\",\"kev\":true}";
        var item = JsonSerializer.Deserialize(json, WatchTower15JsonContext.Default.ServersSecurityFindingsItem)!;
        Assert.Equal("ServersSecurityFindingsItemVulnerability", item.Variant);
        Assert.True(item.TryGetServersSecurityFindingsItemVulnerability(out var vulnerability));
        Assert.Equal("vulnerability", vulnerability.Kind);
        Assert.False(item.TryGetServersSecurityFindingsItemPosture(out _));
        Assert.False(item.TryGetServersSecurityFindingsItemIndicator(out _));
        Assert.Equal(json, JsonSerializer.Serialize(item, WatchTower15JsonContext.Default.ServersSecurityFindingsItem));
    }

    [Fact]
    public void G13AnObjectNoMemberFitsDecodesAsItself()
    {
        var json = "{\"kind\":\"secret_leak\",\"uuid\":\"f-2\"}";
        var item = JsonSerializer.Deserialize(json, WatchTower15JsonContext.Default.ServersSecurityFindingsItem)!;
        Assert.Null(item.Variant);
        Assert.False(item.TryGetServersSecurityFindingsItemPosture(out _));
        Assert.False(item.TryGetServersSecurityFindingsItemVulnerability(out _));
        Assert.False(item.TryGetServersSecurityFindingsItemIndicator(out _));
        Assert.Equal("secret_leak", item.RawJson.GetProperty("kind").GetString());
        Assert.Equal(json, JsonSerializer.Serialize(item, WatchTower15JsonContext.Default.ServersSecurityFindingsItem));
    }

    [Fact]
    public async Task G13AUnionWithoutAConstIsChosenByItsRequiredProperties()
    {
        var (client, _) = Client("{\"data\":{\"status\":\"done\",\"requested_at\":1798761600000,\"completed_at\":null,\"results\":[]}}");
        ServicesParameterTestResult result = await client.Services.ParameterTestResultAsync(Uuid, cancellationToken: Ct);
        Assert.Equal("ServicesParameterTestResult1", result.Variant);
        Assert.True(result.TryGetServicesParameterTestResult1(out var first));
        Assert.Equal("done", first.Status);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000), first.RequestedAt);

        var (partial, _) = Client("{\"data\":{\"status\":\"queued\"}}");
        ServicesParameterTestResult unknown = await partial.Services.ParameterTestResultAsync(Uuid, cancellationToken: Ct);
        Assert.Null(unknown.Variant);
        Assert.False(unknown.TryGetServicesParameterTestResult1(out _));
        Assert.Equal("queued", unknown.RawJson.GetProperty("status").GetString());
    }

    [Fact]
    public async Task G13AValueThatIsNotAnObjectFailsTheCallNamingTheUnion()
    {
        var (client, _) = Client("{\"data\":\"done\"}");
        var e = await Assert.ThrowsAsync<UnexpectedResponseException>(() => client.Services.ParameterTestResultAsync(Uuid, cancellationToken: Ct));
        Assert.Contains("ServicesParameterTestResult", e.Message, StringComparison.Ordinal);
        Assert.Equal(200, e.Status);

        var thrown = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("\"x\"", WatchTower15JsonContext.Default.ServersSecurityFindingsItem));
        Assert.Contains("ServersSecurityFindingsItem", thrown.Message, StringComparison.Ordinal);
    }
}
