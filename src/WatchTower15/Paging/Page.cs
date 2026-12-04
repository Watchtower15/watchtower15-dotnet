using System.Globalization;

namespace WatchTower15;

/// <summary>
/// One page of a list. A page list fills <see cref="CurrentPage"/>, <see cref="PerPage"/> and <see cref="LastPage"/>; a time list fills
/// <see cref="NextCursor"/>; the other form's fields are null.
/// </summary>
/// <typeparam name="T">An item's type.</typeparam>
public class Page<T>
    where T : notnull
{
    /// <summary>For a derived page and for mocking; tests build one with <see cref="FromValues"/>.</summary>
    protected Page()
    {
        Values = Array.Empty<T>();
    }

    /// <summary>A page read from an answer, or built for a test.</summary>
    internal Page(IReadOnlyList<T> values, string? nextCursor, long? currentPage, long? perPage, long? lastPage, long? total, ResponseInfo? info)
    {
        Values = values ?? throw new ArgumentNullException(nameof(values));
        NextCursor = string.IsNullOrEmpty(nextCursor) ? null : nextCursor;
        CurrentPage = currentPage;
        PerPage = perPage;
        LastPage = lastPage;
        Total = total;
        Info = info;
    }

    /// <summary>The page's items.</summary>
    public IReadOnlyList<T> Values { get; protected set; }

    /// <summary>A time list's next cursor; null on its last page and on a page list.</summary>
    public string? NextCursor { get; protected set; }

    /// <summary>A page list's page number; null on a time list.</summary>
    public long? CurrentPage { get; protected set; }

    /// <summary>A page list's page size; null on a time list.</summary>
    public long? PerPage { get; protected set; }

    /// <summary>A page list's last page number; null on a time list.</summary>
    public long? LastPage { get; protected set; }

    /// <summary>The items of the whole list, when asked for and answered.</summary>
    public long? Total { get; protected set; }

    /// <summary>The page's answer: status, headers, request id, rate limit and body.</summary>
    public ResponseInfo? Info { get; protected set; }

    /// <summary>Whether a page follows: a cursor on a time list, <see cref="CurrentPage"/> below <see cref="LastPage"/> on a page list.</summary>
    public bool HasNextPage => !string.IsNullOrEmpty(NextCursor) || NextPageNumber is not null;

    /// <summary>What resumes after this page with <c>AsPages(token)</c>: the next cursor, or the next page's number as text; null on the last page.</summary>
    public string? ContinuationToken
        => !string.IsNullOrEmpty(NextCursor) ? NextCursor : NextPageNumber?.ToString(CultureInfo.InvariantCulture);

    /// <summary>The page after this one on a page list, null on its last page and on a time list.</summary>
    internal long? NextPageNumber => CurrentPage is { } current && LastPage is { } last && current < last ? current + 1 : null;

    /// <summary>Fetches the next page (paced, with the call's options); set by the pageable that read this page.</summary>
    internal Func<CancellationToken, Task<Page<T>>>? Next { get; set; }

    /// <summary>The next page, with the same options and pacing; on a last page it throws before anything is sent.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The next page; on a list whose answers carry <c>meta</c>, a <see cref="Page{T, TMeta}"/>.</returns>
    /// <exception cref="WatchTower15Exception">This is the last page (<see cref="HasNextPage"/> is false).</exception>
    public virtual Task<Page<T>> GetNextPageAsync(CancellationToken cancellationToken = default)
    {
        if (!HasNextPage || Next is null)
        {
            return Task.FromException<Page<T>>(new WatchTower15Exception("There is no next page: check HasNextPage first."));
        }

        return Next(cancellationToken);
    }

    /// <summary>A page of the given items, for tests.</summary>
    /// <param name="values">The items.</param>
    /// <param name="nextCursor">A time list's next cursor.</param>
    /// <param name="currentPage">A page list's page number.</param>
    /// <param name="perPage">A page list's page size.</param>
    /// <param name="lastPage">A page list's last page number.</param>
    /// <param name="total">The items of the whole list.</param>
    /// <param name="info">The page's answer.</param>
    /// <returns>The page.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromValues on the page, as Azure's Page<T>.FromValues.")]
    public static Page<T> FromValues(IReadOnlyList<T> values, string? nextCursor = null, long? currentPage = null, long? perPage = null, long? lastPage = null,
        long? total = null, ResponseInfo? info = null)
        => new(values, nextCursor, currentPage, perPage, lastPage, total, info);
}

/// <summary>A page whose answer carries a typed <c>meta</c>.</summary>
/// <typeparam name="T">An item's type.</typeparam>
/// <typeparam name="TMeta">The <c>meta</c>'s type.</typeparam>
public class Page<T, TMeta> : Page<T>
    where T : notnull
{
    /// <summary>For a derived page and for mocking.</summary>
    protected Page()
    {
    }

    /// <summary>A page read from an answer, or built for a test.</summary>
    internal Page(IReadOnlyList<T> values, TMeta? meta, string? nextCursor, long? currentPage, long? perPage, long? lastPage, long? total, ResponseInfo? info)
        : base(values, nextCursor, currentPage, perPage, lastPage, total, info)
    {
        Meta = meta;
    }

    /// <summary>The answer's <c>meta</c>.</summary>
    public TMeta? Meta { get; protected set; }

    /// <summary>A page of the given items and <c>meta</c>, for tests.</summary>
    /// <param name="values">The items.</param>
    /// <param name="meta">The answer's <c>meta</c>.</param>
    /// <param name="nextCursor">A time list's next cursor.</param>
    /// <param name="currentPage">A page list's page number.</param>
    /// <param name="perPage">A page list's page size.</param>
    /// <param name="lastPage">A page list's last page number.</param>
    /// <param name="total">The items of the whole list.</param>
    /// <param name="info">The page's answer.</param>
    /// <returns>The page.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromValues on the page, as Azure's Page<T>.FromValues.")]
    public static Page<T, TMeta> FromValues(IReadOnlyList<T> values, TMeta? meta, string? nextCursor = null, long? currentPage = null, long? perPage = null,
        long? lastPage = null, long? total = null, ResponseInfo? info = null)
        => new(values, meta, nextCursor, currentPage, perPage, lastPage, total, info);
}
