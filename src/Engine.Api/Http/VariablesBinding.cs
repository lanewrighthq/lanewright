using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Api.Problems;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Http;

/// <summary>
/// How the variables of a request become the engine's: the only way they enter it (CONTRACT 9). The edge checks their
/// shape; whether they can be stored is the runtime's to say.
/// </summary>
internal static class VariablesBinding
{
    // The body's own parse refuses a repeated member already; this one is the guard of the only way in.
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// <c>null</c> stays <c>null</c> unless a value is <paramref name="required"/>; an object becomes
    /// <see cref="JsonNode.Parse(string, JsonNodeOptions?, JsonDocumentOptions)"/> of its raw text; anything else is a
    /// 400 <see cref="ApiErrors.InvalidRequest"/>.
    /// </summary>
    /// <param name="element">What the body held; <c>null</c> if it said nothing or said <c>null</c>.</param>
    /// <param name="field">The name of the member (or of the body) in the problem's detail.</param>
    /// <param name="required">Whether a missing or <c>null</c> value is a problem.</param>
    /// <returns><c>true</c> if <paramref name="variables"/> is usable (it is <c>null</c> for no variables).</returns>
    public static bool TryRead(
        JsonElement? element, string field, bool required, out JsonObject? variables, [NotNullWhen(false)] out IResult? problem)
    {
        ArgumentException.ThrowIfNullOrEmpty(field);

        variables = null;
        problem = null;
        if (element is not { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } value)
        {
            problem = required ? NotAnObject(field) : null;
            return !required;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            problem = NotAnObject(field);
            return false;
        }

        try
        {
            variables = JsonNode.Parse(value.GetRawText(), documentOptions: Strict)!.AsObject();
            return true;
        }
        catch (JsonException)
        {
            problem = ApiProblem.Invalid($"The {field} is not valid JSON.");
            return false;
        }
    }

    private static ApiProblem NotAnObject(string field) => ApiProblem.Invalid($"The {field} must be a JSON object.");
}
