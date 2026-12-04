using System.Globalization;
using NSubstitute;
using WatchTower15.Models;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.3 G5, G9, G10 (and G1's list, G13's list item, C19's page): both list forms, page access, pacing and the in-memory pageables (D13, D22).</summary>
public class PagingTests
{
    private const string ServerUuid = "0e8f4c2a-5b1d-4f3e-9a7c-2d6b8e1f0a39";

    private static readonly long ResetBase = 1_798_761_600;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WatchTower15Client Client, RecordingHandler Handler, RecordingClock Clock) Client(Func<RecordedRequest, int, HttpResponseMessage> answer)
    {
        var handler = new RecordingHandler(answer);
        var clock = new RecordingClock();
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            ApiKey = Keys.ApiKey(),
            ApiUrl = new Uri("https://rest.example.test/v1"),
            Transport = handler,
            TimeProvider = clock,
        });
        return (client, handler, clock);
    }

    private static string Servers(params string[] names) => string.Join(",", names.Select(n => "{\"uuid\":\"" + n + "\",\"name\":\"" + n + "\"}"));

    /// <summary>A page list's answer: page <paramref name="current"/> of <paramref name="last"/>.</summary>
    private static string PageList(int current, int last, string items, string extra = "")
        => $"{{\"data\":[{items}],\"current_page\":{current},\"per_page\":2,\"last_page\":{last}{extra}}}";

    /// <summary>A time list's answer, its next cursor <paramref name="next"/> (null on the last).</summary>
    private static string TimeList(string? next, string items)
        => $"{{\"data\":[{items}],\"next_cursor\":{(next is null ? "null" : "\"" + next + "\"")},\"meta\":{{\"window\":{{\"from\":1798761000000,\"to\":1798761600000}}}}}}";

    private static string Lines(params string[] messages) => string.Join(",", messages.Select(m => "{\"message\":\"" + m + "\",\"time_source\":\"agent\"}"));

    private static Func<RecordedRequest, int, HttpResponseMessage> ByPage(params string[] pages)
        => (r, n) => RecordingHandler.Json(200, pages[Math.Min(n, pages.Length - 1)]);

    private static string QueryOf(RecordedRequest request) => request.Url.Query.TrimStart('?');

    [Fact]
    public async Task G5APageListIsWalkedByPageWithTheCallsOtherParametersAndNoCursor()
    {
        var (client, handler, _) = Client(ByPage(PageList(1, 3, Servers("a", "b")), PageList(2, 3, Servers("c", "d")), PageList(3, 3, Servers("e"))));
        var names = new List<string>();
        await foreach (var server in client.Servers.ListAsync(new ServersListOptions { Search = "web 1", PerPage = 2, Archived = false }, cancellationToken: Ct))
        {
            names.Add(server.Name);
        }

        Assert.Equal("a,b,c,d,e", string.Join(",", names));
        var requests = handler.Requests;
        Assert.Equal(3, requests.Count);
        Assert.Equal("archived=0&per_page=2&search=web%201", QueryOf(requests[0]));
        Assert.Equal("archived=0&page=2&per_page=2&search=web%201", QueryOf(requests[1]));
        Assert.Equal("archived=0&page=3&per_page=2&search=web%201", QueryOf(requests[2]));
        Assert.All(requests, r => Assert.Equal("/v1/servers", r.Url.AbsolutePath));
    }

    [Fact]
    public async Task G5ATimeListIsWalkedByCursorAndNoPage()
    {
        var (client, handler, _) = Client(ByPage(TimeList("c1", Lines("one", "two")), TimeList("c2", Lines("three")), TimeList(null, Lines("four"))));
        var messages = new List<string>();
        await foreach (var line in client.Logs.SearchAsync(new LogsSearchOptions { Search = "error", PerPage = 2 }, cancellationToken: Ct))
        {
            messages.Add(line.Message);
        }

        Assert.Equal("one,two,three,four", string.Join(",", messages));
        var requests = handler.Requests;
        Assert.Equal(3, requests.Count);
        Assert.Equal("per_page=2&search=error", QueryOf(requests[0]));
        Assert.Equal("cursor=c1&per_page=2&search=error", QueryOf(requests[1]));
        Assert.Equal("cursor=c2&per_page=2&search=error", QueryOf(requests[2]));
    }

    [Fact]
    public async Task G5EachPageFillsItsOwnFormAndItsTokens()
    {
        var (pageClient, _, _) = Client(ByPage(PageList(1, 2, Servers("a"), ",\"total\":2"), PageList(2, 2, Servers("b"), ",\"total\":2")));
        var pages = new List<Page<ServersListItem>>();
        await foreach (var page in pageClient.Servers.ListAsync(new ServersListOptions { IncludeTotal = true }, cancellationToken: Ct).AsPages().WithCancellation(Ct))
        {
            pages.Add(page);
        }

        Assert.Equal(2, pages.Count);
        Assert.Equal((1L, 2L, 2L, 2L), (pages[0].CurrentPage!.Value, pages[0].PerPage!.Value, pages[0].LastPage!.Value, pages[0].Total!.Value));
        Assert.Null(pages[0].NextCursor);
        Assert.True(pages[0].HasNextPage);
        Assert.Equal("2", pages[0].ContinuationToken);
        Assert.False(pages[1].HasNextPage);
        Assert.Null(pages[1].ContinuationToken);
        Assert.Equal(200, pages[0].Info!.Status);

        var (timeClient, _, _) = Client(ByPage(TimeList("c1", Lines("one")), TimeList(null, Lines("two"))));
        var times = new List<Page<LogsSearchItem>>();
        await foreach (var page in timeClient.Logs.SearchAsync(cancellationToken: Ct).AsPages().WithCancellation(Ct))
        {
            times.Add(page);
        }

        Assert.Equal("c1", times[0].NextCursor);
        Assert.Null(times[0].CurrentPage);
        Assert.Null(times[0].PerPage);
        Assert.Null(times[0].LastPage);
        Assert.True(times[0].HasNextPage);
        Assert.Equal("c1", times[0].ContinuationToken);
        Assert.False(times[1].HasNextPage);
        Assert.Null(times[1].ContinuationToken);
    }

    [Fact]
    public async Task G5AsPagesResumesEachFormFromItsTokenWithASizeHint()
    {
        var (pageClient, pageHandler, _) = Client(ByPage(PageList(3, 3, Servers("e"))));
        var resumed = new List<Page<ServersListItem>>();
        await foreach (var page in pageClient.Servers.ListAsync(new ServersListOptions { Limit = 100 }, cancellationToken: Ct).AsPages("3", 5).WithCancellation(Ct))
        {
            resumed.Add(page);
        }

        Assert.Single(resumed);
        Assert.Equal("page=3&per_page=5", QueryOf(Assert.Single(pageHandler.Requests)));

        var (timeClient, timeHandler, _) = Client(ByPage(TimeList(null, Lines("x"))));
        await foreach (var page in timeClient.Logs.SearchAsync(new LogsSearchOptions { Cursor = "old" }, cancellationToken: Ct).AsPages("c9", 50).WithCancellation(Ct))
        {
            Assert.Equal("x", Assert.Single(page.Values).Message);
        }

        Assert.Equal("cursor=c9&per_page=50", QueryOf(Assert.Single(timeHandler.Requests)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("x")]
    [InlineData("-1")]
    public async Task G5APageListTokenThatIsNotAPositiveIntegerIsRefusedBeforeSending(string token)
    {
        var (client, handler, _) = Client(ByPage(PageList(1, 1, Servers("a"))));
        await Assert.ThrowsAsync<ClientConfigurationException>(async () =>
        {
            await foreach (var page in client.Servers.ListAsync(cancellationToken: Ct).AsPages(token).WithCancellation(Ct))
            {
                Assert.Fail("No page: " + page.CurrentPage);
            }
        });
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G5GetNextPageAsyncOnEachFormsLastPageThrowsBeforeSending()
    {
        var (pageClient, pageHandler, _) = Client(ByPage(PageList(1, 2, Servers("a")), PageList(2, 2, Servers("b"))));
        var first = await FirstPage(pageClient.Servers.ListAsync(cancellationToken: Ct));
        var second = await first.GetNextPageAsync(Ct);
        Assert.Equal("b", Assert.Single(second.Values).Name);
        Assert.Equal("page=2", QueryOf(pageHandler.Requests[1]));
        var e = await Assert.ThrowsAsync<WatchTower15Exception>(() => second.GetNextPageAsync(Ct));
        Assert.Contains("no next page", e.Message, StringComparison.Ordinal);
        Assert.Equal(2, pageHandler.Requests.Count);

        var (timeClient, timeHandler, _) = Client(ByPage(TimeList(null, Lines("only"))));
        var last = await FirstPage(timeClient.Logs.SearchAsync(cancellationToken: Ct));
        await Assert.ThrowsAsync<WatchTower15Exception>(() => last.GetNextPageAsync(Ct));
        Assert.Single(timeHandler.Requests);
    }

    [Fact]
    public async Task G5AnEmptyPageListIsOneCallAndNoItem()
    {
        var (client, handler, _) = Client(ByPage("{\"data\":[],\"current_page\":1,\"per_page\":25,\"last_page\":1,\"total\":0}"));
        var count = 0;
        await foreach (var unused in client.Servers.ListAsync(cancellationToken: Ct))
        {
            count++;
        }

        Assert.Equal(0, count);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task G5ASpentRateLimitIsWaitedOutWhenTheResetIsNear()
    {
        var (client, handler, clock) = Client((_, n) => RecordingHandler.Json(200, PageList(n + 1, 2, Servers("s" + n)),
            ("X-RateLimit-Limit", "60"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", (ResetBase + 2).ToString(CultureInfo.InvariantCulture))));
        var names = new List<string>();
        await foreach (var server in client.Servers.ListAsync(cancellationToken: Ct))
        {
            names.Add(server.Name);
        }

        Assert.Equal("s0,s1", string.Join(",", names));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, clock.Waits.ToArray());
    }

    [Fact]
    public async Task G5ASpentRateLimitFarAwayIsRateLimitExceptionWithoutSending()
    {
        var (client, handler, clock) = Client((_, n) => RecordingHandler.Json(200, PageList(1, 2, Servers("a")),
            ("X-RateLimit-Limit", "60"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", (ResetBase + 120).ToString(CultureInfo.InvariantCulture)),
            ("X-Request-Id", "req-9")));
        var first = await FirstPage(client.Servers.ListAsync(cancellationToken: Ct));

        // C19: a page's Info carries its rate limit.
        Assert.Equal(60, first.Info!.RateLimit!.Limit);
        Assert.Equal(0, first.Info.RateLimit.Remaining);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(ResetBase + 120), first.Info.RateLimit.ResetAt);
        var e = await Assert.ThrowsAsync<RateLimitException>(() => first.GetNextPageAsync(Ct));
        Assert.Equal("rate_limited", e.ErrorCode);
        Assert.Equal(429, e.Status);
        Assert.Equal(TimeSpan.FromSeconds(120), e.RetryAfter);
        Assert.Equal("public.servers.list", e.Operation);
        Assert.Equal("req-9", e.RequestId);
        Assert.Single(handler.Requests);
        Assert.Empty(clock.Waits);

        // A call's own MaxRetryWait above the reset waits it out instead.
        var (patient, patientHandler, patientClock) = Client((_, n) => RecordingHandler.Json(200, PageList(n + 1, 2, Servers("a")),
            ("X-RateLimit-Limit", "60"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", (ResetBase + 120).ToString(CultureInfo.InvariantCulture))));
        await foreach (var unused in patient.Servers.ListAsync(requestOptions: new RequestOptions { MaxRetryWait = TimeSpan.FromMinutes(3) }, cancellationToken: Ct))
        {
        }

        Assert.Equal(2, patientHandler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(120) }, patientClock.Waits.ToArray());
    }

    [Fact]
    public void G5BuildingAPageableSendsNothing()
    {
        var (client, handler, _) = Client(ByPage(PageList(1, 1, Servers("a"))));
        var pageable = client.Servers.ListAsync(new ServersListOptions { Search = "x" }, cancellationToken: Ct);
        _ = client.Logs.SearchAsync(cancellationToken: Ct).AsPages("c1");
        Assert.NotNull(pageable);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task G5AnItemThatDoesNotDecodeFailsTheCallNamingIt()
    {
        var (client, _, _) = Client(ByPage("{\"data\":[\"not a finding\"],\"current_page\":1,\"per_page\":25,\"last_page\":1}"));
        var e = await Assert.ThrowsAsync<UnexpectedResponseException>(async () =>
        {
            await foreach (var unused in client.Servers.SecurityFindingsAsync(ServerUuid, cancellationToken: Ct))
            {
            }
        });
        Assert.Contains("ServersSecurityFindingsItem", e.Message, StringComparison.Ordinal);
        Assert.Equal("public.servers.securityFindings", e.Operation);
    }

    [Fact]
    public async Task G9MetaIsTypedOnAPageListAndOnATimeList()
    {
        var (pageClient, _, _) = Client(ByPage(PageList(1, 1, "{\"uuid\":\"al-1\",\"name\":\"CPU\"}",
            ",\"meta\":{\"entity\":{\"type\":\"server\",\"uuid\":\"" + ServerUuid + "\",\"name\":\"web-1\"}}")));
        await foreach (var page in pageClient.Servers.AlarmsAsync(ServerUuid, cancellationToken: Ct).AsPagesWithMeta().WithCancellation(Ct))
        {
            Assert.Equal("server", page.Meta!.Entity.Type);
            Assert.Equal("web-1", page.Meta.Entity.Name);
            Assert.Equal(1, page.CurrentPage);
            Assert.Equal("CPU", Assert.Single(page.Values).Name);
        }

        var (timeClient, _, _) = Client(ByPage(TimeList("c1", Lines("one")), TimeList(null, Lines("two"))));
        var metas = new List<Page<LogsSearchItem, LogsSearchMeta>>();
        await foreach (var page in timeClient.Logs.SearchAsync(cancellationToken: Ct).AsPagesWithMeta().WithCancellation(Ct))
        {
            metas.Add(page);
        }

        Assert.Equal(2, metas.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_798_761_600_000), metas[1].Meta!.Window.To);
        Assert.Equal("c1", metas[0].NextCursor);
        Assert.Null(metas[0].CurrentPage);

        // GetNextPageAsync on a page with meta answers a page with meta.
        var (again, _, _) = Client(ByPage(TimeList("c1", Lines("one")), TimeList(null, Lines("two"))));
        var first = await FirstPage(again.Logs.SearchAsync(cancellationToken: Ct));
        var next = Assert.IsType<Page<LogsSearchItem, LogsSearchMeta>>(await first.GetNextPageAsync(Ct), exactMatch: false);
        Assert.NotNull(next.Meta);
    }

    [Fact]
    public async Task G10MocksAnswerAndInMemoryPageablesYieldTheirItems()
    {
        var items = new[] { WatchTower15ModelFactory.ServersListItem(name: "a"), WatchTower15ModelFactory.ServersListItem(name: "b"), WatchTower15ModelFactory.ServersListItem(name: "c") };
        var pageable = AsyncPageable<ServersListItem>.FromPages(new[]
        {
            Page<ServersListItem>.FromValues(items[..2], currentPage: 1, perPage: 2, lastPage: 2),
            Page<ServersListItem>.FromValues(items[2..], currentPage: 2, perPage: 2, lastPage: 2),
        });
        var servers = Substitute.For<ServersClient>();
        servers.ListAsync(Arg.Any<ServersListOptions?>(), Arg.Any<RequestOptions?>(), Arg.Any<CancellationToken>()).Returns(pageable);
        servers.ViewAsync("s-1", Arg.Any<ServersViewOptions?>(), Arg.Any<RequestOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(WatchTower15ModelFactory.ServersView(uuid: "s-1", name: "web-1")));
        var client = Substitute.For<WatchTower15Client>();
        client.Servers.Returns(servers);

        var names = new List<string>();
        await foreach (var server in client.Servers.ListAsync(cancellationToken: Ct))
        {
            names.Add(server.Name);
        }

        Assert.Equal("a,b,c", string.Join(",", names));
        ServersView view = await client.Servers.ViewAsync("s-1", cancellationToken: Ct);
        Assert.Equal("web-1", view.Name);

        // In memory, GetNextPageAsync answers the next page given, AsPages resumes after a token, and a meta page keeps its meta.
        var first = await FirstPage(pageable);
        Assert.Equal("c", Assert.Single((await first.GetNextPageAsync(Ct)).Values).Name);
        var resumed = new List<Page<ServersListItem>>();
        await foreach (var page in pageable.AsPages("2").WithCancellation(Ct))
        {
            resumed.Add(page);
        }

        Assert.Equal(2, Assert.Single(resumed).CurrentPage);
        var meta = WatchTower15ModelFactory.ServersAlarmsMeta(entity: WatchTower15ModelFactory.ServersAlarmsMetaEntity(type: "server"));
        var withMeta = AsyncPageable<ServersAlarmsItem, ServersAlarmsMeta>.FromPages(new[]
        {
            Page<ServersAlarmsItem, ServersAlarmsMeta>.FromValues(new[] { WatchTower15ModelFactory.ServersAlarmsItem(name: "CPU") }, meta, nextCursor: null),
        });
        await foreach (var page in withMeta.AsPagesWithMeta().WithCancellation(Ct))
        {
            Assert.Same(meta, page.Meta);
        }
    }

    private static async Task<Page<T>> FirstPage<T>(AsyncPageable<T> pageable)
        where T : notnull
    {
        await foreach (var page in pageable.AsPages().WithCancellation(Ct))
        {
            return page;
        }

        throw new InvalidOperationException("No page.");
    }
}
