namespace Engine.Api.Auth;

/// <summary>The roles a token carries to use the engine.</summary>
public static class EngineRoles
{
    /// <summary>Everything, including another user's tasks and the incidents.</summary>
    public const string Admin = "engine-admin";

    /// <summary>Deploys process definitions and reads them.</summary>
    public const string Deployer = "engine-deployer";

    /// <summary>A service client: starts instances and reads them and the definitions.</summary>
    public const string Service = "engine-service";
}
