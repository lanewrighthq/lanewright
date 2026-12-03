using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Engine.Api.Http;
using Microsoft.AspNetCore.Mvc;

namespace Engine.Api.Contracts;

/// <summary>
/// What a task list is filtered by, bound with <c>[AsParameters]</c>: exactly one of the two members is given.
/// </summary>
/// <remarks>
/// The attributes have the <c>property:</c> target, as every validation attribute of an <c>[AsParameters]</c> record has:
/// on a parameter they break the OpenAPI document.
/// </remarks>
/// <param name="Assignee">The user whose tasks are listed.</param>
/// <param name="CandidateGroup">The group whose tasks are listed, those already assigned included.</param>
public sealed record TaskFilter(
    [FromQuery(Name = TaskFilter.AssigneeName)] [property: MaxLength(EdgeLimits.MaxNameLength), Storable] string? Assignee,
    [FromQuery(Name = TaskFilter.CandidateGroupName)] [property: MaxLength(EdgeLimits.MaxNameLength), Storable] string? CandidateGroup)
{
    /// <summary>The name of the <see cref="Assignee"/> parameter in the query string.</summary>
    public const string AssigneeName = "assignee";

    /// <summary>The name of the <see cref="CandidateGroup"/> parameter in the query string.</summary>
    public const string CandidateGroupName = "candidateGroup";
}

/// <summary>An open user task.</summary>
/// <param name="Id">The id of the task.</param>
/// <param name="InstanceId">The instance the task belongs to.</param>
/// <param name="ElementId">The user task element of the process.</param>
/// <param name="Assignee">Who holds the task; <c>null</c> while no one does.</param>
/// <param name="CandidateGroups">The groups whose members may claim the task.</param>
/// <param name="FormKey">The form the task shows; <c>null</c> if it has none.</param>
/// <param name="DueAt">When the task is due; <c>null</c> if it has no due time.</param>
/// <param name="CreatedAt">When the task was created.</param>
public sealed record TaskResponse(
    Guid Id,
    Guid InstanceId,
    string ElementId,
    string? Assignee,
    IReadOnlyList<string> CandidateGroups,
    string? FormKey,
    DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt);

/// <summary>The body of a completion; the body may be left out altogether.</summary>
/// <param name="Variables">A JSON object that is merged into the instance's variables; none if omitted.</param>
public sealed record CompleteRequest(JsonElement? Variables);
