using Engine.Api.Auth;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;

namespace Engine.LoadTests.Client;

/// <summary>
/// Every token of a run, minted once before the warm-up (the generator never signs in the window): one for each user, and an
/// admin and a service token for each tenant. Tokens are valid for the run plus a margin and are never printed or stored.
/// </summary>
internal sealed class TokenBook
{
    /// <summary>How long a token outlives the run it was minted for.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    private readonly Dictionary<(string Tenant, string User), string> _users;
    private readonly Dictionary<string, string> _admins;
    private readonly Dictionary<string, string> _services;

    public TokenBook(Population population, LoadTokens tokens, TimeSpan runLength)
    {
        ArgumentNullException.ThrowIfNull(population);
        ArgumentNullException.ThrowIfNull(tokens);

        var lifetime = runLength + Margin;
        _users = population.Users.ToDictionary(user => (user.Tenant, user.UserId), user => tokens.Issue(user, [], lifetime));

        // The first user of a tenant stands for the tenant's admin and service client.
        var firstUsers = population.Tenants.ToDictionary(tenant => tenant, tenant => population.Users.First(user => user.Tenant == tenant));
        _admins = firstUsers.ToDictionary(pair => pair.Key, pair => tokens.Issue(pair.Value, [EngineRoles.Admin], lifetime));
        _services = firstUsers.ToDictionary(pair => pair.Key, pair => tokens.Issue(pair.Value, [EngineRoles.Service], lifetime));
    }

    public string For(LoadUser user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return _users[(user.Tenant, user.UserId)];
    }

    public string Admin(string tenant) => _admins[tenant];

    public string Service(string tenant) => _services[tenant];
}
