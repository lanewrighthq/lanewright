using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Core.Execution;

/// <summary>
/// Stores an <see cref="InstanceState"/> as UTF-8 JSON: camelCase names, enums as strings. Reading refuses
/// what this version cannot fully hold (a member it does not know, another schema version), so that a state
/// written by a newer engine is never written back with parts of it lost.
/// </summary>
public static class InstanceStateSerializer
{
    public static byte[] Serialize(InstanceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return JsonSerializer.SerializeToUtf8Bytes(s, InstanceStateJsonContext.Default.InstanceState);
    }

    /// <exception cref="JsonException">
    /// The JSON is not a complete state, has a member this version does not know, or another schema version.
    /// A missing schema version is version 1.
    /// </exception>
    public static InstanceState Deserialize(ReadOnlySpan<byte> utf8)
    {
        var state = JsonSerializer.Deserialize(utf8, InstanceStateJsonContext.Default.InstanceState)
            ?? throw new JsonException("The JSON holds null instead of an instance state.");
        return state.SchemaVersion == InstanceState.CurrentSchemaVersion
            ? state
            : throw new JsonException(
                $"The state has schema version {state.SchemaVersion}; this engine reads version {InstanceState.CurrentSchemaVersion}.");
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    RespectNullableAnnotations = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(InstanceState))]
internal sealed partial class InstanceStateJsonContext : JsonSerializerContext;
