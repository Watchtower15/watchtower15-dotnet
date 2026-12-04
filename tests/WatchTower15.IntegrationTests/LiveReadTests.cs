using System.Text.Json;
using System.Text.Json.Nodes;
using WatchTower15.Internal;
using WatchTower15.Models;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>§3.6 V1, V3, V4, V7, V10, V15: the reads, the refusals, <c>RequestAsync</c>, a token in the key's slot and the <c>User-Agent</c>.</summary>
public class LiveReadTests
{
    [Fact]
    public async Task V1MeAnswersDemoOrgAndTheKeysScopes()
    {
        var me = (await Client().MeAsync(cancellationToken: Ct)).Value;

        Assert.Equal(Env("WT15_IT_ORGANISATION_UUID"), me.Organisation.Uuid);
        Assert.NotEmpty(me.Key.Scopes);
    }

    [Fact]
    public async Task V3AwaitForeachAtLimitTwoReadsTheSameFirstFiveServersAsOnePageOfFive()
    {
        var client = Client();
        var paged = new List<string>();
        await foreach (var server in client.Servers.ListAsync(new ServersListOptions { Limit = 2, Sort = ServersListSort.Name }, cancellationToken: Ct))
        {
            paged.Add(server.Uuid);
            if (paged.Count == 5)
            {
                break;
            }
        }

        var one = (await FirstPageAsync(client.Servers.ListAsync(new ServersListOptions { Limit = 5, Sort = ServersListSort.Name }, cancellationToken: Ct)))
            .Values.Select(s => s.Uuid).ToList();

        Assert.NotEmpty(paged);
        Assert.Equal(string.Join(",", one.Take(paged.Count)), string.Join(",", paged));
    }

    [Fact]
    public async Task V4TheApisRefusalsAreTheTypedExceptions()
    {
        var client = Client();
        var narrow = Client(o => o.ApiKey = Env("WT15_IT_NARROW_API_KEY"));

        await Assert.ThrowsAsync<PermissionException>(() => FirstPageAsync(narrow.Domains.ListAsync(cancellationToken: Ct)));
        await Assert.ThrowsAsync<InvalidRequestException>(() => FirstPageAsync(client.Servers.ListAsync(new ServersListOptions { Page = 0 }, cancellationToken: Ct)));
        var missing = await Assert.ThrowsAsync<NotFoundException>(() => client.Servers.ViewAsync("1b9d6bcd-bbfd-4b2d-9b5d-ab8dfbbd4bed", cancellationToken: Ct));
        Assert.Equal("not_found", missing.ErrorCode);
        Assert.False(string.IsNullOrEmpty(missing.RequestId));
    }

    [Fact]
    public async Task V7RequestAsyncAnswersWhatTheGeneratedMethodDoes()
    {
        var client = Client();
        var server = (await FirstPageAsync(client.Servers.ListAsync(new ServersListOptions { Limit = 1 }, cancellationToken: Ct))).Values is { Count: > 0 } servers ? servers[0].Uuid : null;
        Assert.False(string.IsNullOrEmpty(server), "the stack has no server");

        var envelope = (await client.RequestAsync(HttpMethod.Get, "/servers/{server_uuid}/ports", new JsonObject { ["server_uuid"] = server }, cancellationToken: Ct)).Value;
        var generated = await FirstPageAsync(client.Servers.PortsAsync(server!, cancellationToken: Ct));

        var rows = envelope.GetProperty("data");
        Assert.Equal(rows.GetArrayLength(), generated.Values.Count);
        for (var i = 0; i < generated.Values.Count; i++)
        {
            var written = JsonSerializer.SerializeToElement(generated.Values[i], WatchTower15JsonContext.Default.ServersPortsItem);
            Assert.Null(Holds(rows[i], written, $"data[{i}]"));
        }
    }

    [Fact]
    public void V10AnIngestTokenInTheApiKeySlotIsRefusedBeforeAnyRequest()
    {
        Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Env("WT15_METRICS_TOKEN"),
            Transport = Handler,
        }));
    }

    [Fact]
    public async Task V15TheUserAgentNamesWatchtower15Dotnet()
    {
        var client = Client();
        Assert.StartsWith("watchtower15-dotnet/", client.UserAgent, StringComparison.Ordinal);

        var me = await client.MeAsync(cancellationToken: Ct);
        Assert.Equal(200, me.Info.Status);
    }
}
