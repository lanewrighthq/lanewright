using System.Globalization;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Populations;

/// <param name="Groups">The group names of the user, which are the same names in every tenant.</param>
internal sealed record LoadUser(string Tenant, string UserId, IReadOnlyList<string> Groups);

/// <summary>What the <c>index</c>-th seeded (or started) instance looks like: whose it is, where it waits, how large its state is, which route it takes.</summary>
internal sealed record InstancePlan(long Index, LoadUser Owner, string Group, bool AtApprove, bool Large, string Route);

/// <summary>
/// Who exists (tenants, users, groups) and who owns instance <c>i</c>. Pure and deterministic, with no <see cref="Random"/>:
/// the seeder and the feed of the workload agree on "which user" because both ask here (K116).
/// </summary>
internal sealed class Population
{
    private const string TenantFormat = "t{0:00}";
    private const string UserFormat = "u{0:0000}";
    private const string GroupFormat = "g{0:00}";

    private readonly LoadProfile _profile;
    private readonly Dictionary<(string Tenant, string Group), List<LoadUser>> _members = [];

    public Population(LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _profile = profile.Validated();
        Tenants = [.. Enumerable.Range(1, profile.Tenants).Select(TenantName)];
        GroupNames = [.. Enumerable.Range(1, profile.Groups).Select(number => Format(GroupFormat, number))];
        Users = [.. Tenants.SelectMany(tenant => Enumerable.Range(0, profile.UsersPerTenant).Select(user => NewUser(tenant, user)))];
        foreach (var user in Users)
        {
            foreach (var group in user.Groups)
            {
                if (!_members.TryGetValue((user.Tenant, group), out var members))
                {
                    _members[(user.Tenant, group)] = members = [];
                }

                members.Add(user);
            }
        }
    }

    public IReadOnlyList<string> Tenants { get; }

    /// <summary>The name of the <paramref name="number"/>-th tenant, from 1.</summary>
    public static string TenantName(int number) => Format(TenantFormat, number);

    public IReadOnlyList<string> GroupNames { get; }

    /// <summary>Every user, tenant by tenant.</summary>
    public IReadOnlyList<LoadUser> Users { get; }

    /// <returns>The users of the tenant who are in the group; none for a name that does not exist.</returns>
    public IReadOnlyList<LoadUser> MembersOf(string tenant, string group) =>
        _members.TryGetValue((tenant, group), out var members) ? members : [];

    /// <summary>
    /// Instance <c>index</c>: tenant by <c>index % Tenants</c>, then the owner by the next digits, then one of the owner's groups.
    /// Odd indexes wait at <c>approve</c>, even ones at <c>review</c>; the shares of the large state and of each route are exact at any size.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative.</exception>
    public InstancePlan PlanFor(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        var tenant = (int)(index % _profile.Tenants);
        var rest = index / _profile.Tenants;
        var user = Users[(tenant * _profile.UsersPerTenant) + (int)(rest % _profile.UsersPerTenant)];
        var group = user.Groups[(int)(rest / _profile.UsersPerTenant % _profile.GroupsPerUser)];

        // The k-th instance of each half takes the k-th route, so the routes are exact over the review half as well as over the whole.
        return new InstancePlan(
            index, user, group, AtApprove: index % 2 == 1, Large: Shares.Hit(index, _profile.LargeShare), RouteSequence.For(index / 2, _profile));
    }

    private LoadUser NewUser(string tenant, int user) => new(
        tenant,
        Format(UserFormat, user + 1),
        [.. Enumerable.Range(0, _profile.GroupsPerUser).Select(offset => GroupNames[(user + offset) % _profile.Groups])]);

    private static string Format(string format, int number) => string.Format(CultureInfo.InvariantCulture, format, number);
}
