using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;

namespace Engine.LoadTests.Commands;

/// <summary>
/// Prints one test token for a tenant and a role list to standard output, and nowhere else (the one place a token may be
/// printed). It exists for the modeler smoke against the load host.
/// </summary>
internal static class TokenCommand
{
    public const string TenantKey = "Load:Tenant";
    public const string UserKey = "Load:User";
    public const string RolesKey = "Load:Roles";
    public const string GroupsKey = "Load:Groups";

    /// <summary>How long a printed token is valid.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private const char ListSeparator = ',';

    public static Task<int> RunAsync(string[] args)
    {
        var settings = ToolSettings.From(args);
        var user = new LoadUser(settings.Required(TenantKey), settings.Required(UserKey), List(settings.Optional(GroupsKey)));
        Console.WriteLine(LoadTokens.FromConfiguration(settings.Configuration).Issue(user, List(settings.Required(RolesKey)), Lifetime));
        return Task.FromResult(LoadProgram.Done);
    }

    private static string[] List(string? text) =>
        (text ?? string.Empty).Split(ListSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
