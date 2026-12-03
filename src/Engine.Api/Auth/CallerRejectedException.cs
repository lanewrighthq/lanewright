namespace Engine.Api.Auth;

/// <summary>The token's identity cannot be used. The message names the claim and never its value.</summary>
internal sealed class CallerRejectedException(string reason) : Exception(reason);
