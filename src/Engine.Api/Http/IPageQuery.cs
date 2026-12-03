using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace Engine.Api.Http;

/// <summary>What every list takes from the query string: where to continue, and how much to return.</summary>
public interface IPageQuery
{
    /// <summary>The <c>NextPage</c> of the previous page; <c>null</c> for the first page.</summary>
    string? Page { get; }

    /// <summary>How many items at most; <c>null</c> for <see cref="ApiOptions.DefaultPageSize"/>.</summary>
    int? PageSize { get; }
}

/// <summary>The paging of a list that has no filter, bound with <c>[AsParameters]</c>.</summary>
/// <remarks>
/// The upper bound of <see cref="PageSize"/> is <see cref="ApiOptions.MaxPageSize"/>, which is configuration and so no
/// attribute: <see cref="Pagination"/> checks it. The attribute has the <c>property:</c> target, as every validation
/// attribute of an <c>[AsParameters]</c> record has: on a parameter it breaks the OpenAPI document.
/// </remarks>
public sealed record PageQuery(
    [FromQuery(Name = PageQuery.PageName)] string? Page,
    [FromQuery(Name = PageQuery.PageSizeName)] [property: Range(1, int.MaxValue)] int? PageSize) : IPageQuery
{
    /// <summary>The name of the <see cref="Page"/> parameter in the query string.</summary>
    public const string PageName = "page";

    /// <summary>The name of the <see cref="PageSize"/> parameter in the query string.</summary>
    public const string PageSizeName = "pageSize";
}
