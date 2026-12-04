using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WatchTower15.Internal;

/// <summary>What asks for one page: the cursor of a time list, or the page's number on a page list, and the page size the caller hinted.</summary>
internal readonly struct PageAsk
{
    internal PageAsk(string? cursor, long? page, int? sizeHint)
    {
        Cursor = cursor;
        Page = page;
        SizeHint = sizeHint;
    }

    internal string? Cursor { get; }

    internal long? Page { get; }

    internal int? SizeHint { get; }
}

/// <summary>One page's envelope as read, before its items' type is chosen: the paging fields of both forms and the raw <c>meta</c>.</summary>
internal sealed class PageRead<T>
{
    internal PageRead(IReadOnlyList<T> items, string? nextCursor, long? currentPage, long? perPage, long? lastPage, long? total, JsonElement? meta, ResponseInfo info)
    {
        Items = items;
        NextCursor = nextCursor;
        CurrentPage = currentPage;
        PerPage = perPage;
        LastPage = lastPage;
        Total = total;
        Meta = meta;
        Info = info;
    }

    internal IReadOnlyList<T> Items { get; }

    internal string? NextCursor { get; }

    internal long? CurrentPage { get; }

    internal long? PerPage { get; }

    internal long? LastPage { get; }

    internal long? Total { get; }

    internal JsonElement? Meta { get; }

    internal ResponseInfo Info { get; }
}

/// <summary>
/// One call of a paged operation (D13, WT15-API-00031 D8; Go's <c>go/page.go</c>): its operation, path values, options and request options, read
/// again for every page. The next page is asked for by <c>cursor</c> when the answer carried <c>next_cursor</c> (a time list), else by <c>page</c>
/// (a page list), so the form is the answer's; each next fetch is paced by the last answer's rate limit.
/// </summary>
internal sealed class PagedCall<T>
    where T : notnull
{
    private readonly OperationRunner _runner;
    private readonly OperationSpec _operation;
    private readonly string[] _pathValues;
    private readonly IOperationOptions? _options;
    private readonly JsonTypeInfo<T> _itemTypeInfo;
    private readonly RequestOptions? _requestOptions;
    private readonly CancellationToken _callToken;

    internal PagedCall(OperationRunner runner, OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> itemTypeInfo,
        RequestOptions? requestOptions, CancellationToken callToken)
    {
        _runner = runner;
        _operation = operation;
        _pathValues = pathValues;
        _options = options;
        _itemTypeInfo = itemTypeInfo;
        _requestOptions = requestOptions;
        _callToken = callToken;
    }

    /// <summary>
    /// What <c>AsPages(token, hint)</c> asks for first: nothing changed without a token; a time list's token as its cursor; a page list's token as the
    /// page number, refused unless it is a positive integer (<see cref="ClientConfigurationException"/>, before anything is sent).
    /// </summary>
    internal PageAsk First(string? continuationToken, int? pageSizeHint)
    {
        if (pageSizeHint is <= 0)
        {
            throw new ClientConfigurationException("`pageSizeHint` must be above 0.");
        }

        if (continuationToken is null)
        {
            return new PageAsk(null, null, pageSizeHint);
        }

        if (ByCursor)
        {
            if (continuationToken.Length == 0)
            {
                throw new ClientConfigurationException("`continuationToken` must not be empty: it is a page's next cursor.");
            }

            return new PageAsk(continuationToken, null, pageSizeHint);
        }

        if (!long.TryParse(continuationToken, NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page < 1)
        {
            throw new ClientConfigurationException(
                $"`continuationToken` of {_operation.Id} must be a page number, a positive integer: a page list's token is the next page's number.");
        }

        return new PageAsk(null, page, pageSizeHint);
    }

    /// <summary>Whether a token resumes this list by cursor: a time list, or a list of no marked form that takes a cursor and no page.</summary>
    private bool ByCursor => _operation.PageForm == PageForm.Cursor
        || (_operation.PageForm != PageForm.Page && _operation.QueryParams.Contains("cursor") && !_operation.QueryParams.Contains("page"));

    /// <summary>Fetches and reads one page, first pacing on <paramref name="previous"/> (the answer before it), the call's token linked in.</summary>
    internal async Task<PageRead<T>> ReadAsync(PageAsk ask, ResponseInfo? previous, CancellationToken cancellationToken)
    {
        using var linked = Link(cancellationToken, out var token);
        if (previous is not null)
        {
            await _runner.PaceAsync(_operation.Id, previous, _requestOptions, token).ConfigureAwait(false);
        }

        var request = _runner.Build(_operation, _pathValues, _options, query => Adjust(query, ask));
        var info = await _runner.Pipeline.SendAsync(request, _requestOptions, token).ConfigureAwait(false);
        return Decode(info);
    }

    /// <summary>The next page's ask after <paramref name="read"/>, the same size hint kept: its cursor, else its next page number; null on the last page.</summary>
    internal static PageAsk? NextAsk(PageRead<T> read, int? sizeHint)
    {
        if (!string.IsNullOrEmpty(read.NextCursor))
        {
            return new PageAsk(read.NextCursor, null, sizeHint);
        }

        return read.CurrentPage is { } current && read.LastPage is { } last && current < last ? new PageAsk(null, current + 1, sizeHint) : null;
    }

    /// <summary>The query of one page: the call's own pairs, then the cursor (and no page) or the page (and no cursor), and the size hint.</summary>
    private void Adjust(QueryBuilder query, PageAsk ask)
    {
        if (ask.Cursor is not null)
        {
            query.Remove("page");
            query.Set("cursor", ask.Cursor);
        }
        else if (ask.Page is { } page)
        {
            query.Remove("cursor");
            query.Set("page", page.ToString(CultureInfo.InvariantCulture));
        }

        if (ask.SizeHint is { } size)
        {
            var name = _operation.QueryParams.Contains("per_page") ? "per_page" : _operation.QueryParams.Contains("limit") ? "limit" : null;
            if (name is not null)
            {
                query.Remove("per_page");
                query.Remove("limit");
                query.Set(name, size.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>The envelope read: <c>data</c> an array of items, the page fields of either form, <c>total</c> and <c>meta</c>.</summary>
    private PageRead<T> Decode(ResponseInfo info)
    {
        try
        {
            using var document = JsonDocument.Parse(info.Body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                throw OperationRunner.Unexpected(_operation.Id, info, "the answer holds no list", null);
            }

            var items = new List<T>(data.GetArrayLength());
            var index = 0;
            foreach (var element in data.EnumerateArray())
            {
                T? item;
                try
                {
                    item = element.Deserialize(_itemTypeInfo);
                }
                catch (JsonException e)
                {
                    throw OperationRunner.Unexpected(_operation.Id, info, $"item {index} does not decode: {e.Message}", e);
                }

                if (item is null)
                {
                    throw OperationRunner.Unexpected(_operation.Id, info, $"item {index} is null", null);
                }

                items.Add(item);
                index++;
            }

            JsonElement? meta = root.TryGetProperty("meta", out var m) && m.ValueKind != JsonValueKind.Null ? m.Clone() : null;
            var cursor = root.TryGetProperty("next_cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return new PageRead<T>(items, string.IsNullOrEmpty(cursor) ? null : cursor, Long(root, "current_page"), Long(root, "per_page"),
                Long(root, "last_page"), Long(root, "total"), meta, info);
        }
        catch (JsonException e)
        {
            throw OperationRunner.Unexpected(_operation.Id, info, "the answer does not decode: " + e.Message, e);
        }
    }

    private static long? Long(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private CancellationTokenSource? Link(CancellationToken cancellationToken, out CancellationToken token)
    {
        if (_callToken.CanBeCanceled && cancellationToken.CanBeCanceled)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(_callToken, cancellationToken);
            token = linked.Token;
            return linked;
        }

        token = cancellationToken.CanBeCanceled ? cancellationToken : _callToken;
        return null;
    }
}

/// <summary>The pageable a generated list answers (D13): nothing is sent until it is enumerated.</summary>
internal sealed class ApiPageable<T> : AsyncPageable<T>
    where T : notnull
{
    private readonly PagedCall<T> _call;

    internal ApiPageable(PagedCall<T> call)
    {
        _call = call;
    }

    public override IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
        => Walk(continuationToken, pageSizeHint, default);

    private async IAsyncEnumerable<Page<T>> Walk(string? continuationToken, int? pageSizeHint, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var ask = _call.First(continuationToken, pageSizeHint);
        Page<T> page = Build(await _call.ReadAsync(ask, null, cancellationToken).ConfigureAwait(false), pageSizeHint);
        yield return page;
        while (page.HasNextPage)
        {
            page = await page.GetNextPageAsync(cancellationToken).ConfigureAwait(false);
            yield return page;
        }
    }

    private Page<T> Build(PageRead<T> read, int? sizeHint)
    {
        var page = new Page<T>(read.Items, read.NextCursor, read.CurrentPage, read.PerPage, read.LastPage, read.Total, read.Info);
        if (PagedCall<T>.NextAsk(read, sizeHint) is { } next)
        {
            page.Next = async ct => Build(await _call.ReadAsync(next, read.Info, ct).ConfigureAwait(false), sizeHint);
        }

        return page;
    }
}

/// <summary>The pageable of a list whose answers carry a typed <c>meta</c>.</summary>
internal sealed class ApiPageable<T, TMeta> : AsyncPageable<T, TMeta>
    where T : notnull
{
    private readonly PagedCall<T> _call;
    private readonly JsonTypeInfo<TMeta> _metaTypeInfo;
    private readonly string _operation;

    internal ApiPageable(PagedCall<T> call, JsonTypeInfo<TMeta> metaTypeInfo, string operation)
    {
        _call = call;
        _metaTypeInfo = metaTypeInfo;
        _operation = operation;
    }

    public override IAsyncEnumerable<Page<T, TMeta>> AsPagesWithMeta(string? continuationToken = null, int? pageSizeHint = null)
        => Walk(continuationToken, pageSizeHint, default);

    private async IAsyncEnumerable<Page<T, TMeta>> Walk(string? continuationToken, int? pageSizeHint, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var ask = _call.First(continuationToken, pageSizeHint);
        var page = Build(await _call.ReadAsync(ask, null, cancellationToken).ConfigureAwait(false), pageSizeHint);
        yield return page;
        while (page.HasNextPage)
        {
            page = (Page<T, TMeta>)await page.GetNextPageAsync(cancellationToken).ConfigureAwait(false);
            yield return page;
        }
    }

    private Page<T, TMeta> Build(PageRead<T> read, int? sizeHint)
    {
        TMeta? meta = default;
        if (read.Meta is { } element)
        {
            try
            {
                meta = element.Deserialize(_metaTypeInfo);
            }
            catch (JsonException e)
            {
                throw OperationRunner.Unexpected(_operation, read.Info, "the meta does not decode: " + e.Message, e);
            }
        }

        var page = new Page<T, TMeta>(read.Items, meta, read.NextCursor, read.CurrentPage, read.PerPage, read.LastPage, read.Total, read.Info);
        if (PagedCall<T>.NextAsk(read, sizeHint) is { } next)
        {
            page.Next = async ct => Build(await _call.ReadAsync(next, read.Info, ct).ConfigureAwait(false), sizeHint);
        }

        return page;
    }
}
