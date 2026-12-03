namespace Engine.Api.Contracts;

/// <summary>One page of a list.</summary>
/// <param name="Items">The items of the page, in the order of the list.</param>
/// <param name="NextPage">The <c>page</c> to ask for the next page with; <c>null</c> on the last page.</param>
public sealed record PageResponse<T>(IReadOnlyList<T> Items, string? NextPage);
