using System.Reflection;

namespace Engine.LoadTests.Resources;

/// <summary>
/// The profile files and the two BPMN files, read from the assembly: the tool and its tests get the same bytes wherever
/// they run.
/// </summary>
internal static class EmbeddedFiles
{
    // The logical name prefix the project file gives every embedded file.
    private const string Prefix = "Engine.LoadTests.Resources.";

    /// <returns>The file's stream, or <c>null</c> when no file has the name.</returns>
    public static Stream? TryOpen(string fileName) =>
        typeof(EmbeddedFiles).Assembly.GetManifestResourceStream(Prefix + fileName);

    /// <exception cref="InvalidOperationException">No embedded file has the name.</exception>
    public static string ReadText(string fileName)
    {
        using var stream = TryOpen(fileName)
            ?? throw new InvalidOperationException($"The tool has no embedded file '{fileName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
