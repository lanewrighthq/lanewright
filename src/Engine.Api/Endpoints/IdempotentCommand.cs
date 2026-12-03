namespace Engine.Api.Endpoints;

/// <summary>
/// Endpoint metadata: the endpoint is a command that takes an optional <c>Idempotency-Key</c>. The OpenAPI document
/// reads it to describe the header.
/// </summary>
internal sealed class IdempotentCommand;
