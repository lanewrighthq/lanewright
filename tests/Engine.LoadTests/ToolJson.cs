using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.LoadTests;

/// <summary>The JSON settings of the tool, written once.</summary>
internal static class ToolJson
{
    /// <summary>What the API and the load nodes send and read: the web defaults.</summary>
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>The files the tool writes (results, dataset files, the deploy result): indented, enums by name.</summary>
    public static readonly JsonSerializerOptions Files = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
