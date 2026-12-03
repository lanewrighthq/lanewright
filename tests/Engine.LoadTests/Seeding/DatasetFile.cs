using System.Text.Json;
using Engine.LoadTests.Hosting;

namespace Engine.LoadTests.Seeding;

/// <summary>The <see cref="DatasetInfo"/> of each database, in the <c>datasets</c> folder of the artifacts directory.</summary>
internal static class DatasetFile
{
    private const string Folder = "datasets";
    private const string Extension = ".json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <exception cref="InvalidOperationException">The database name is not a load database name.</exception>
    public static string PathOf(string artifactsDirectory, string database)
    {
        // The name becomes a file name: only the pattern of the guard gets through (no separators, no dots).
        DatabaseGuard.RequireName(database);
        return Path.Combine(artifactsDirectory, Folder, database + Extension);
    }

    /// <returns>The info of the database, or <c>null</c> when it has no file.</returns>
    public static async Task<DatasetInfo?> ReadAsync(string artifactsDirectory, string database, CancellationToken ct)
    {
        var path = PathOf(artifactsDirectory, database);
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<DatasetInfo>(stream, Options, ct);
    }

    public static async Task WriteAsync(string artifactsDirectory, string database, DatasetInfo info, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(info);

        var path = PathOf(artifactsDirectory, database);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Written beside the file and moved over it, so that a reader never sees half a file.
        var partial = path + ".partial";
        await File.WriteAllTextAsync(partial, JsonSerializer.Serialize(info, Options), ct);
        File.Move(partial, path, overwrite: true);
    }

    /// <summary>Gives the clone the facts of the template, unused (J19). The template's file does not change.</summary>
    /// <exception cref="InvalidOperationException">The template has no file.</exception>
    public static async Task CloneAsync(string artifactsDirectory, string template, string clone, CancellationToken ct)
    {
        var info = await ReadAsync(artifactsDirectory, template, ct)
            ?? throw new InvalidOperationException($"The template {template} has no dataset file: it was not seeded by the load tool, or the seed did not finish.");
        await WriteAsync(artifactsDirectory, clone, info with { Used = false }, ct);
    }
}
