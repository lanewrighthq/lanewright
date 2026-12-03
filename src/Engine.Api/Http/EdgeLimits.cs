using Engine.Core.Parsing;

namespace Engine.Api.Http;

/// <summary>The longest text the API accepts, per kind of text.</summary>
public static class EdgeLimits
{
    /// <summary>A tenant id, as a claim.</summary>
    public const int MaxTenantLength = 64;

    /// <summary>A process key, in a path; the longest one the engine deploys.</summary>
    public const int MaxProcessKeyLength = BpmnParser.MaxIdLength;

    /// <summary>A user id, a group name or another name.</summary>
    public const int MaxNameLength = 256;

    /// <summary>A business key.</summary>
    public const int MaxBusinessKeyLength = 256;

    /// <summary>A reason or another free-text remark.</summary>
    public const int MaxReasonLength = 1000;
}
