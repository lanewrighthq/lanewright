using Engine.Persistence.Paging;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>Reads a keyset-paged list from its first page to its last.</summary>
public static class PageWalk
{
    /// <summary>The most pages a list of a test may have; more means the pages do not end.</summary>
    private const int MaxPages = 100;

    /// <param name="read">Reads the page after the key (the first page for <c>null</c>), of at most the limit.</param>
    /// <param name="keyOf">The key a page after this item starts at.</param>
    /// <param name="limit">The page size.</param>
    public static async Task<List<Page<TItem>>> AllPagesAsync<TItem, TKey>(
        Func<TKey?, int, Task<Page<TItem>>> read, Func<TItem, TKey> keyOf, int limit)
        where TKey : struct
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(keyOf);

        var pages = new List<Page<TItem>>();
        TKey? after = null;
        do
        {
            var page = await read(after, limit);
            pages.Add(page);
            after = page.Items is [.., var last] ? keyOf(last) : null;
            Assert.True(pages.Count < MaxPages, "The pages do not end.");
        }
        while (pages[^1].HasMore);

        return pages;
    }
}
