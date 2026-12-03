using Engine.Integration.Tests.Infrastructure;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>Who a test token says the caller is. A null member leaves its claim out of the token.</summary>
public sealed record TestCaller(
    string? Subject,
    string? Tenant = RuntimeHarness.Tenant,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? Groups = null)
{
    public static TestCaller Admin { get; } = new("admin-1", Roles: ["engine-admin"]);

    public static TestCaller Deployer { get; } = new("deployer-1", Roles: ["engine-deployer"]);

    public static TestCaller Service { get; } = new("svc-billing", Roles: ["engine-service"]);

    public static TestCaller Alice { get; } = new("alice", Groups: ["hr"]);

    public static TestCaller Bob { get; } = new("bob", Groups: ["hr"]);

    public static TestCaller Carol { get; } = new("carol", Groups: ["finance"]);

    /// <summary>A tenant that no default test caller belongs to.</summary>
    public const string OtherTenant = "t2";

    /// <summary>The same user and group as <see cref="Alice"/>, in <see cref="OtherTenant"/>.</summary>
    public static TestCaller AliceInOtherTenant { get; } = new("alice", OtherTenant, Groups: ["hr"]);
}
