namespace Engine.Api.Auth;

/// <summary>The tenants the engine itself names.</summary>
public static class Tenants
{
    /// <summary>The tenant of a caller whose token has no tenant claim (a single-tenant deployment).</summary>
    public const string Default = "default";
}
