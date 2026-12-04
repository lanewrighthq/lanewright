using Engine.LoadTests.Profiles;
using Engine.LoadTests.Seeding;

namespace Engine.LoadTests.Commands;

/// <summary><c>dataset clone</c>: gives a cloned database the dataset file of its template, unused (J19).</summary>
internal static class DatasetCommand
{
    public const string TemplateKey = $"{LoadProfile.Section}:Template";
    public const string CloneKey = $"{LoadProfile.Section}:Clone";

    private const string CloneVerb = "clone";

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] != CloneVerb)
        {
            throw new ArgumentException($"dataset needs the sub-verb {CloneVerb}.");
        }

        var settings = ToolSettings.From(args[1..]);
        await DatasetFile.CloneAsync(
            settings.Required(ToolSettings.ArtifactsDirectory), settings.Required(TemplateKey), settings.Required(CloneKey), ct);
        return LoadProgram.Done;
    }
}
