using Engine.Api.Problems;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Auth;

/// <summary>
/// Answers a caller that is authenticated but not allowed with the problem <see cref="ApiErrors.Forbidden"/>; everything
/// else (a challenge, success) is the default handler's.
/// </summary>
internal sealed class ProblemAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    internal const string ForbiddenDetail = "The roles of the token do not allow this operation.";

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        return authorizeResult.Forbidden
            ? new ApiProblem(ApiErrors.Forbidden, ForbiddenDetail).ExecuteAsync(context)
            : _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
