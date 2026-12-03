using System.Reflection;
using System.Text.Json;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Modeler;

/// <summary>Reads the modeler files the test project links under <c>Fixtures/Modeler/</c>.</summary>
internal static class ModelerFiles
{
    private const string Folder = "Modeler/";
    private const string RoundTripFolder = Folder + "roundtrip/";

    // The csproj writes the list of the golden files into the assembly under this key (H20).
    private const string RoundTripListKey = "ModelerRoundTripFiles";
    private const char RoundTripListSeparator = '|';

    private const string ContractFile = "engine-contract.json";

    public static JsonDocument Json(string name) => JsonDocument.Parse(Fixtures.Read(Folder + name));

    /// <summary>The modeler's <c>engine-contract.json</c>.</summary>
    public static JsonDocument Contract() => Json(ContractFile);

    public static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    /// <summary>
    /// The golden files of the round trip, as paths below the roundtrip folder with <c>/</c>. The list is the one
    /// the build made from the source folder: a golden that was renamed or deleted can survive in the output folder
    /// (the copy never deletes), and it is not on the list.
    /// </summary>
    public static IReadOnlyList<string> RoundTripFiles { get; } = (typeof(ModelerFiles).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == RoundTripListKey)?.Value ?? "")
        .Split(RoundTripListSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(path => path.Replace(Path.DirectorySeparatorChar, '/'))
        .Order(StringComparer.Ordinal)
        .ToArray();

    /// <summary>The golden files below one subfolder (<c>valid</c>, <c>resaved</c>, <c>invalid</c>) with this extension.</summary>
    public static IEnumerable<string> RoundTripFilesIn(string subfolder, string extension) =>
        RoundTripFiles.Where(path => path.StartsWith(subfolder + "/", StringComparison.Ordinal) && path.EndsWith(extension, StringComparison.Ordinal));

    public static string RoundTrip(string path) => Fixtures.Read(RoundTripFolder + path);

    /// <summary>The engine fixture a resaved golden file was made from: the same file name, in the fixtures folder.</summary>
    public static string OriginalOf(string resavedPath) => Fixtures.Read(Path.GetFileName(resavedPath));
}
