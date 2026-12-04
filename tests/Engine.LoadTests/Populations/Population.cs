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

    // An instance waits at review or at approve.
    private const int Stages = 2;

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

    /// <summary>
    /// The version of the layout of <see cref="PlanFor"/>, kept in the dataset file: a run refuses a dataset seeded with another one.
    /// 1: stage and large state followed the tenant. 2: both are chosen on the tenant's own count.
    /// </summary>
    public const int Layout = 2;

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
    /// Instance <c>index</c>. The tenant is <c>index % Tenants</c>; every other choice is made on the tenant's own count, so that each
    /// tenant has every stage, size and route in its share (a choice on the plain index followed the tenant whenever its period shared a
    /// factor with the tenant count: every instance of a tenant waited at the same stage, and the large states were in two tenants).
    /// In a tenant the stage alternates (review, approve); each such pair goes to the next owner, then to the next of the owner's groups;
    /// a pair has the large state when its round (every owner and group once) plus the owner's number is a hit of the share, so that the
    /// large states move from owner to owner and have the same share at both stages.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative.</exception>
    public InstancePlan PlanFor(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        var tenant = (int)(index % _profile.Tenants);
        var count = index / _profile.Tenants;
        var pair = count / Stages;
        var owner = (int)(pair % _profile.UsersPerTenant);
        var turn = pair / _profile.UsersPerTenant;
        var user = Users[(tenant * _profile.UsersPerTenant) + owner];
        var group = user.Groups[(int)(turn % _profile.GroupsPerUser)];
        var round = turn / _profile.GroupsPerUser;

        // The route counts per tenant as well (RouteSequence.ForInstance).
        return new InstancePlan(
            index,
            user,
            group,
            AtApprove: count % Stages == 1,
            Large: Shares.Hit(round + owner, _profile.LargeShare),
            RouteSequence.ForInstance(index, _profile));
    }

    private LoadUser NewUser(string tenant, int user) => new(
        tenant,
        Format(UserFormat, user + 1),
        [.. Enumerable.Range(0, _profile.GroupsPerUser).Select(offset => GroupNames[(user + offset) % _profile.Groups])]);

    private static string Format(string format, int number) => string.Format(CultureInfo.InvariantCulture, format, number);
}
