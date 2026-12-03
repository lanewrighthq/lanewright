using System.Text.Json;

namespace Engine.Api.Http;

/// <summary>JSON the database holds as text, on its way into a response.</summary>
internal static class JsonText
{
    /// <summary>The JSON as an element a response writes as it is; <c>null</c> for no JSON.</summary>
    /// <exception cref="JsonException">The text is not JSON; it is stored data, so this is a failure of the server.</exception>
    public static JsonElement? ToElement(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
