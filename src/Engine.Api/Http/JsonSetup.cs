using System.Text.Json.Serialization;
using Engine.Core.Execution;
using Microsoft.AspNetCore.Http.Json;

namespace Engine.Api.Http;

/// <summary>The JSON rules of every request and response body (K68).</summary>
internal static class JsonSetup
{
    // The variables of a command nest up to ProcessExecutor.MaxVariableDepth; the body holds them two levels down
    // (the request object and its variables member).
    private const int BodyDepth = 2;

    /// <summary>Camel case (the web defaults), enums as names, and a body that says nothing twice or nothing unknown.</summary>
    public static void Configure(JsonOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var json = options.SerializerOptions;
        json.Converters.Add(new JsonStringEnumConverter());
        json.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        json.AllowDuplicateProperties = false;
        json.MaxDepth = ProcessExecutor.MaxVariableDepth + BodyDepth;
    }
}
