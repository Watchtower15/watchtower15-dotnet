using WatchTower15.Models;
using Xunit;
using static WatchTower15.IntegrationTests.Live;

namespace WatchTower15.IntegrationTests;

/// <summary>
/// §3.6 V5, V6: writes that consume nothing the seed or the other suites hold. V5 a tag group and a tag of its own; V6 a <c>dns</c> scan walking the
/// domains from the last, where Node's walks from the first.
/// </summary>
public class LiveWriteTests
{
    private static readonly string[] Unfinished = { "queued", "running" };

    [Fact]
    public async Task V5ATagGroupAndATagAreCreatedKeyedRepeatedUpdatedAndDeleted()
    {
        var client = Client();
        var name = "sdk-it-dotnet-" + Run;
        var group = (await client.TagGroups.CreateAsync(new TagGroupsCreateOptions(name), new RequestOptions { IdempotencyKey = name + "-group" }, Ct)).Value;
        string? groupUuid = group.Uuid;
        string? tag = null;
        try
        {
            var created = (await client.Tags.CreateAsync(new TagsCreateOptions(name, group.Uuid), new RequestOptions { IdempotencyKey = name + "-tag" }, Ct)).Value;
            tag = created.Uuid;
            var again = await client.Tags.CreateAsync(new TagsCreateOptions(name, group.Uuid), new RequestOptions { IdempotencyKey = name + "-tag" }, Ct);
            Assert.True(again.Info.Replayed, "the repeated create was not replayed");
            Assert.Equal(created.Uuid, again.Value.Uuid);

            Assert.Equal(name + "-b", (await client.Tags.UpdateAsync(created.Uuid, new TagsUpdateOptions(name + "-b"), cancellationToken: Ct)).Value.Name);
            Assert.Equal(name + "-b", (await client.TagGroups.UpdateAsync(group.Uuid, new TagGroupsUpdateOptions(name + "-b"), cancellationToken: Ct)).Value.Name);

            await client.Tags.DeleteAsync(created.Uuid, cancellationToken: Ct);
            tag = null;
            await client.TagGroups.DeleteAsync(group.Uuid, cancellationToken: Ct);
            groupUuid = null;
        }
        finally
        {
            // A case that failed half way leaves nothing behind.
            if (tag is not null)
            {
                await Quietly(() => client.Tags.DeleteAsync(tag, cancellationToken: Ct));
            }

            if (groupUuid is not null)
            {
                await Quietly(() => client.TagGroups.DeleteAsync(groupUuid, cancellationToken: Ct));
            }
        }
    }

    [Fact]
    public async Task V6ADnsScanIsKeyedRepeatedRefusedWithAFreshKeyAndWaitedFor()
    {
        var client = Client();
        var domains = new List<DomainsListItem>();
        await foreach (var domain in client.Domains.ListAsync(cancellationToken: Ct))
        {
            domains.Add(domain);
        }

        DomainsRunScan? scan = null;
        string? uuid = null;
        var cooling = 0;
        for (var i = domains.Count - 1; i >= 0 && scan is null; i--)
        {
            if (!domains[i].Active)
            {
                continue;
            }

            uuid = domains[i].Uuid;
            try
            {
                scan = (await client.Domains.RunScanAsync(uuid, ScanType.Dns, requestOptions: new RequestOptions { IdempotencyKey = Key(uuid) }, cancellationToken: Ct)).Value;
            }
            catch (RateLimitException)
            {
                cooling++;
            }
        }

        if (scan is null)
        {
            Assert.Fail($"every domain is cooling from an earlier run ({cooling}): wait ten minutes or re-seed");
        }

        var again = await client.Domains.RunScanAsync(uuid!, ScanType.Dns, requestOptions: new RequestOptions { IdempotencyKey = Key(uuid!) }, cancellationToken: Ct);
        Assert.True(again.Info.Replayed, "the repeat with the key was not replayed");
        Assert.Equal(scan!.ScanUuid, again.Value.ScanUuid);

        var refused = await Assert.ThrowsAsync<RateLimitException>(() =>
            client.Domains.RunScanAsync(uuid!, ScanType.Dns, requestOptions: new RequestOptions { IdempotencyKey = Key(uuid!) + "-fresh" }, cancellationToken: Ct));
        Assert.InRange(refused.RetryAfter ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(600));

        var done = (await client.Scans.WaitUntilFinishedAsync(scan.ScanUuid, TimeSpan.FromSeconds(180), cancellationToken: Ct)).Value;
        Assert.DoesNotContain(done.Status, Unfinished);
    }

    private static string Key(string domain) => $"sdk-it-dotnet-{Run}-{domain}";

    private static async Task Quietly(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ApiException)
        {
            // Already gone, or the stack refused: the case's own failure is the one to report.
        }
    }
}
