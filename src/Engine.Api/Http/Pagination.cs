using System.Diagnostics.CodeAnalysis;
using Engine.Api.Contracts;
using Engine.Api.Problems;
using Engine.Persistence.Paging;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Http;

/// <summary>The one rule of paging (K74): how a list's query becomes a key and a limit, and a page becomes a response.</summary>
internal static class Pagination
{
    /// <summary>
    /// Resolves <c>page</c> and <c>pageSize</c>: the size is <see cref="ApiOptions.DefaultPageSize"/> when none is named,
    /// else 1 to <see cref="ApiOptions.MaxPageSize"/>; the page is a token of this key type.
    /// </summary>
    /// <param name="after">The key to read after; <c>null</c> for the first page.</param>
    /// <returns><c>false</c> with a 400 <see cref="ApiErrors.InvalidRequest"/> if either is not usable.</returns>
    public static bool TryResolve<TKey>(
        IPageQuery query, ApiOptions options, out TKey? after, out int limit, [NotNullWhen(false)] out IResult? problem)
        where TKey : struct
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);

        after = null;
        limit = query.PageSize ?? options.DefaultPageSize;
        problem = null;
        // The lower bound is the [Range] of PageQuery (and of every list query), which runs before the endpoint.
        if (limit > options.MaxPageSize)
        {
            problem = ApiProblem.Invalid($"The page size must be between 1 and {options.MaxPageSize}.");
            return false;
        }

        if (query.Page is null)
        {
            return true;
        }

        if (!PageTokens.TryDecode<TKey>(query.Page, out var key))
        {
            problem = ApiProblem.Invalid("The page token is not valid.");
            return false;
        }

        after = key;
        return true;
    }

    /// <summary>The response for the page: its items, and the token of the next page unless this is the last.</summary>
    /// <param name="keyOf">The key of an item, by which the next page continues.</param>
    /// <param name="map">The item as the response shows it.</param>
    public static PageResponse<TOut> ToResponse<TIn, TOut, TKey>(Page<TIn> page, Func<TIn, TKey> keyOf, Func<TIn, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(keyOf);
        ArgumentNullException.ThrowIfNull(map);

        return new PageResponse<TOut>(
            [.. page.Items.Select(map)],
            page.HasMore && page.Items is [.., var last] ? PageTokens.Encode(keyOf(last)) : null);
    }
}
