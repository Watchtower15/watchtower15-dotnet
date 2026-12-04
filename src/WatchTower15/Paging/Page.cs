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
    public bool HasNextPage => throw new NotImplementedException();

    /// <summary>What resumes after this page with <c>AsPages(token)</c>: the next cursor, or the next page's number as text; null on the last page.</summary>
    public string? ContinuationToken => throw new NotImplementedException();

    /// <summary>The next page, with the same options and pacing; on a last page it throws before anything is sent.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The next page.</returns>
    public virtual Task<Page<T>> GetNextPageAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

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
        long? total = null, ResponseInfo? info = null) => throw new NotImplementedException();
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

    /// <summary>The answer's <c>meta</c>.</summary>
    public TMeta? Meta { get; protected set; }
}
