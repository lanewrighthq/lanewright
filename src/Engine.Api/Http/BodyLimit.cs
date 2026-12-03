using Microsoft.AspNetCore.Http.Metadata;

namespace Engine.Api.Http;

/// <summary>Endpoint metadata: the largest request body this endpoint reads, in place of the server's global limit.</summary>
/// <param name="MaxRequestBodySize">The limit in bytes; null for none.</param>
internal sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;
