using Engine.Api.Endpoints;
using Engine.Api.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Engine.Api.OpenApi;

/// <summary>The OpenAPI document of the API (K80): what the endpoint conventions cannot say alone.</summary>
internal static class OpenApiSetup
{
    private const string DocumentName = "v1";
    private const string DocumentVersion = "v1";
    private const string BearerScheme = "Bearer";

    // The codes are spelled two ways; a client that reads them should know why.
    private const string CodesNote =
        "The code of a problem is a stable kebab-case string of this API (invalid-request). The codes of the engine itself, which the "
        + "API passes on as they are (the errors of a rejected deployment, the code of an incident, the kind of a history entry, "
        + "the status of an instance), are PascalCase names (UnsupportedElement, JobFailed, Active).";

    /// <summary>Adds the document, with the title, the bearer scheme and what each operation needs of it.</summary>
    public static IServiceCollection AddEngineOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.AddOpenApi(DocumentName, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "BPMN Engine API";
                document.Info.Version = DocumentVersion;
                document.Info.Description = CodesNote;
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                };
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                if (!metadata.OfType<IAllowAnonymous>().Any())
                {
                    operation.Security ??= [];
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(BearerScheme, context.Document)] = [],
                    });
                }

                if (metadata.OfType<IdempotentCommand>().Any())
                {
                    DescribeIdempotencyKey(operation);
                }

                return Task.CompletedTask;
            });
        });
    }

    /// <summary>Maps <c>/openapi/v1.json</c>, open to anyone: the document is the only anonymous route of the API.</summary>
    public static IEndpointConventionBuilder MapEngineOpenApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.MapOpenApi($"/openapi/{DocumentName}.json").AllowAnonymous();
    }

    // The header is the handler's own parameter; what a client is told of it is the one constant.
    private static void DescribeIdempotencyKey(OpenApiOperation operation)
    {
        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            if (parameter.In == ParameterLocation.Header && parameter.Name == IdempotencyKey.Header)
            {
                parameter.Description = IdempotencyKey.Description;
            }
        }
    }
}
