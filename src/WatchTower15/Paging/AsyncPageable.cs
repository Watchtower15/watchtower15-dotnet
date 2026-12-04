namespace WatchTower15;

/// <summary>
/// Every item of a list, fetched lazily page by page with <c>await foreach</c>; <see cref="AsPages"/> gives the pages. A page list is followed by
/// <c>page</c>, a time list by <c>cursor</c>: the pageable knows which. Building one sends nothing.
/// </summary>
/// <typeparam name="T">An item's type.</typeparam>
public abstract class AsyncPageable<T> : IAsyncEnumerable<T>
    where T : notnull
{
    /// <summary>For a derived pageable and for mocking.</summary>
    protected AsyncPageable()
    {
    }

    /// <summary>The pages, from the first or from <paramref name="continuationToken"/>.</summary>
    /// <param name="continuationToken">A page's <see cref="Page{T}.ContinuationToken"/>: the next cursor on a time list, the next page's number on a page list.</param>
    /// <param name="pageSizeHint">The items a page should hold (<c>per_page</c> or <c>limit</c>).</param>
    /// <returns>The pages, each fetched when asked for.</returns>
    public abstract IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null);

    /// <summary>Every item once, in order, fetched lazily.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The items.</returns>
    public virtual IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => throw new NotImplementedException();

    /// <summary>A pageable over pages given in memory, for tests.</summary>
    /// <param name="pages">The pages, in order.</param>
    /// <returns>The pageable.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromPages on the pageable, as Azure's.")]
    public static AsyncPageable<T> FromPages(IEnumerable<Page<T>> pages) => throw new NotImplementedException();
}

/// <summary>A list whose answers carry a typed <c>meta</c>: <see cref="AsPagesWithMeta"/> gives <see cref="Page{T, TMeta}"/>.</summary>
/// <typeparam name="T">An item's type.</typeparam>
/// <typeparam name="TMeta">The <c>meta</c>'s type.</typeparam>
public abstract class AsyncPageable<T, TMeta> : AsyncPageable<T>
    where T : notnull
{
    /// <summary>For a derived pageable and for mocking.</summary>
    protected AsyncPageable()
    {
    }

    /// <summary>The pages with their <c>meta</c>, from the first or from <paramref name="continuationToken"/>.</summary>
    /// <param name="continuationToken">A page's <see cref="Page{T}.ContinuationToken"/>.</param>
    /// <param name="pageSizeHint">The items a page should hold.</param>
    /// <returns>The pages, each fetched when asked for.</returns>
    public abstract IAsyncEnumerable<Page<T, TMeta>> AsPagesWithMeta(string? continuationToken = null, int? pageSizeHint = null);

    /// <summary>A pageable over pages given in memory, for tests.</summary>
    /// <param name="pages">The pages, in order.</param>
    /// <returns>The pageable.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromPages on the pageable, as Azure's.")]
    public static AsyncPageable<T, TMeta> FromPages(IEnumerable<Page<T, TMeta>> pages) => throw new NotImplementedException();
}
