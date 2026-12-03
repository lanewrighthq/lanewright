using Engine.LoadTests.Hosting;
using Microsoft.Extensions.Configuration;

namespace Engine.LoadTests.Commands;

/// <summary>The settings of a verb: <c>--Section:Key=Value</c> arguments over the environment (<c>Section__Key</c>).</summary>
internal sealed class ToolSettings
{
    public const string ConnectionString = SettingKeys.ConnectionString;
    public const string ArtifactsDirectory = "Load:ArtifactsDirectory";
    public const string ProfileName = "Load:Name";
    public const string Commit = "Load:Commit";

    private readonly IConfigurationRoot _configuration;

    private ToolSettings(IConfigurationRoot configuration) => _configuration = configuration;

    public IConfiguration Configuration => _configuration;

    public static ToolSettings From(string[] args) =>
        new(new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build());

    /// <exception cref="ArgumentException">The setting is not set; the message names the key.</exception>
    public string Required(string key) =>
        _configuration[key] is { Length: > 0 } value
            ? value
            : throw new ArgumentException($"The setting {key} is required (as --{key}=... or the environment variable {key.Replace(":", "__", StringComparison.Ordinal)}).");

    public string? Optional(string key) => _configuration[key];

    /// <exception cref="ArgumentException">The setting is missing or not a whole number.</exception>
    public long RequiredNumber(string key) =>
        long.TryParse(Required(key), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new ArgumentException($"The setting {key} must be a whole number.");
}
