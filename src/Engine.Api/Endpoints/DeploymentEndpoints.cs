using System.Text;
using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Core.Parsing;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Engine.Api.Endpoints;

/// <summary>The upload of a BPMN document (K70).</summary>
internal static class DeploymentEndpoints
{
    /// <summary>The route; the modeler's contract file names the same path.</summary>
    internal const string Path = "/deployments";

    /// <summary>The name of the one file part of the form; the modeler's contract file names the same part.</summary>
    internal const string FileField = "file";

    /// <summary>The member of the 422 problem that lists the errors; the modeler's contract file names the same member.</summary>
    internal const string ErrorsMember = "errors";

    private const string FormMediaType = "multipart/form-data";

    /// <param name="api">The route group to map on.</param>
    /// <param name="maxBytes">The endpoint's body limit: Kestrel's, and it holds before any of the form is read.</param>
    public static void Map(RouteGroupBuilder api, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost(Path, DeployAsync)
            .EngineQuery("Deploy", "Deployments", EnginePolicies.Deploy)
            .WithMetadata(new BodyLimit(maxBytes))
            .Accepts<IFormFile>(FormMediaType)
            .Produces<DeploymentResponse>(StatusCodes.Status201Created)
            .Produces<DeploymentResponse>()
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> DeployAsync(
        Caller caller, HttpRequest request, IProcessEngine engine, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!IsMultipartForm(request))
        {
            return new ApiProblem(ApiErrors.UnsupportedMediaType, "The deployment is a multipart form.");
        }

        IFormCollection form;
        try
        {
            // ReadFormAsync, not IFormFile binding: the API takes bearer tokens, so there is no antiforgery to satisfy.
            form = await request.ReadFormAsync(ct);
        }
        catch (Exception failure) when (IsMalformedForm(failure, ct))
        {
            // A malformed form is the client's (InvalidDataException). An I/O error can also be the host's own disk, which
            // the operator has to hear of: the client gets the same 400 either way.
            if (failure is IOException)
            {
                Log.UploadUnreadable(loggers.CreateLogger(typeof(DeploymentEndpoints)), failure, request.Method, request.Path);
            }

            return ApiProblem.Invalid("The body is not a valid multipart form.");
        }

        if (form.Files.GetFiles(FileField) is not [var file])
        {
            return ApiProblem.Invalid($"The form needs exactly one file part named '{FileField}'.");
        }

        string xml;
        try
        {
            await using var content = file.OpenReadStream();
            using var reader = new StreamReader(content, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            xml = await reader.ReadToEndAsync(ct);
        }
        catch (DecoderFallbackException)
        {
            return ApiProblem.Invalid("The file is not UTF-8 or UTF-16 text.");
        }

        var result = await engine.DeployAsync(caller.TenantId, xml, ct);
        if (result.Definition is not { } definition)
        {
            return new ApiProblem(
                ApiErrors.InvalidDefinition,
                "The document cannot be deployed; 'errors' says why.",
                new Dictionary<string, object?> { [ErrorsMember] = result.Errors.Select(ToResponse).ToList() });
        }

        var response = new DeploymentResponse(
            definition.Id,
            definition.Key,
            definition.Version,
            result.IsNewVersion,
            [.. result.TimerStarts.Select(start => new TimerStartResponse(start.StartEventId, start.DueAt))]);
        return result.IsNewVersion
            ? TypedResults.Created(DefinitionEndpoints.LocationOf(definition.Key, definition.Version), response)
            : TypedResults.Ok(response);
    }

    // Only a multipart form: a urlencoded one (which HasFormContentType also accepts) cannot carry a file.
    private static bool IsMultipartForm(HttpRequest request) =>
        MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
        && type.MediaType.Equals(FormMediaType, StringComparison.OrdinalIgnoreCase);

    // Kestrel's own refusal (413) is a BadHttpRequestException, which is an IOException too: it passes. Any other
    // failure of the multipart reader while the caller is still there is a body that is not a form.
    private static bool IsMalformedForm(Exception failure, CancellationToken ct) =>
        failure is InvalidDataException
        || (failure is IOException and not BadHttpRequestException && !ct.IsCancellationRequested);

    private static DeploymentErrorResponse ToResponse(ParseError error) => new(error.ElementId, error.Code, error.Message);
}
