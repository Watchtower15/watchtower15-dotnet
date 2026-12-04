using System.Runtime.CompilerServices;
using WatchTower15.Internal;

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
    public virtual async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        await foreach (var page in AsPages().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            foreach (var item in page.Values)
            {
                yield return item;
            }
        }
    }

    /// <summary>A pageable over pages given in memory, for tests.</summary>
    /// <param name="pages">The pages, in order.</param>
    /// <returns>The pageable.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromPages on the pageable, as Azure's.")]
    public static AsyncPageable<T> FromPages(IEnumerable<Page<T>> pages) => new MemoryPageable<T>(MemoryPages.Link<T, Page<T>>(pages));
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

    /// <summary>The pages, as <see cref="AsPagesWithMeta"/> gives them (each a <see cref="Page{T, TMeta}"/>).</summary>
    /// <param name="continuationToken">A page's <see cref="Page{T}.ContinuationToken"/>.</param>
    /// <param name="pageSizeHint">The items a page should hold.</param>
    /// <returns>The pages, each fetched when asked for.</returns>
    public override IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
        => AsPagesWithMeta(continuationToken, pageSizeHint);

    /// <summary>A pageable over pages given in memory, for tests.</summary>
    /// <param name="pages">The pages, in order.</param>
    /// <returns>The pageable.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "D13 names FromPages on the pageable, as Azure's.")]
    public static AsyncPageable<T, TMeta> FromPages(IEnumerable<Page<T, TMeta>> pages) => new MemoryPageable<T, TMeta>(MemoryPages.Link<T, Page<T, TMeta>>(pages));
}

/// <summary>Pages given in memory (D22): each page's <c>GetNextPageAsync</c> answers the next one given.</summary>
internal static class MemoryPages
{
    internal static TPage[] Link<T, TPage>(IEnumerable<TPage> pages)
        where T : notnull
        where TPage : Page<T>
    {
        if (pages is null)
        {
            throw new ArgumentNullException(nameof(pages));
        }

        var all = pages.ToArray();
        for (var i = 0; i < all.Length; i++)
        {
            if (all[i] is null)
            {
                throw new ArgumentException("A page is null.", nameof(pages));
            }

            if (i + 1 < all.Length && all[i].Next is null)
            {
                Page<T> next = all[i + 1];
                all[i].Next = _ => Task.FromResult(next);
            }
        }

        return all;
    }

    /// <summary>The pages from <paramref name="continuationToken"/>: those after the page whose token it is, all of them when null.</summary>
    internal static async IAsyncEnumerable<TPage> From<T, TPage>(TPage[] pages, string? continuationToken, [EnumeratorCancellation] CancellationToken cancellationToken)
        where T : notnull
        where TPage : Page<T>
    {
        var start = 0;
        if (continuationToken is not null)
        {
            start = Array.FindIndex(pages, p => string.Equals(p.ContinuationToken, continuationToken, StringComparison.Ordinal)) + 1;
            if (start == 0)
            {
                throw new ClientConfigurationException("The continuation token names no page of this pageable.");
            }
        }

        for (var i = start; i < pages.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return pages[i];
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>A pageable over pages in memory.</summary>
internal sealed class MemoryPageable<T> : AsyncPageable<T>
    where T : notnull
{
    private readonly Page<T>[] _pages;

    internal MemoryPageable(Page<T>[] pages)
    {
        _pages = pages;
    }

    public override IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
        => MemoryPages.From<T, Page<T>>(_pages, continuationToken, default);
}

/// <summary>A pageable over pages with <c>meta</c> in memory.</summary>
internal sealed class MemoryPageable<T, TMeta> : AsyncPageable<T, TMeta>
    where T : notnull
{
    private readonly Page<T, TMeta>[] _pages;

    internal MemoryPageable(Page<T, TMeta>[] pages)
    {
        _pages = pages;
    }

    public override IAsyncEnumerable<Page<T, TMeta>> AsPagesWithMeta(string? continuationToken = null, int? pageSizeHint = null)
        => MemoryPages.From<T, Page<T, TMeta>>(_pages, continuationToken, default);
}
