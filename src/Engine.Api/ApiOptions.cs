using Engine.Runtime;

namespace Engine.Api;

/// <summary>The limits of the API's requests and pages.</summary>
public sealed class ApiOptions
{
    public const string Section = "Api";

    private const long MinBodyBytes = 1024;
    private const int MaxPageSizeLimit = 1000;

    /// <summary>The largest JSON body a request may carry, in bytes.</summary>
    public long MaxRequestBodyBytes { get; set; } = 1_048_576;

    /// <summary>The largest BPMN upload a deployment may carry, in bytes.</summary>
    public long MaxDeploymentBytes { get; set; } = 4_194_304;

    /// <summary>The page size of a list when the caller names none.</summary>
    public int DefaultPageSize { get; set; } = 50;

    /// <summary>The largest page size a caller may ask for.</summary>
    public int MaxPageSize { get; set; } = 200;

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal ApiOptions Validated()
    {
        const string owner = "API";
        OptionChecks.Require(
            MaxRequestBodyBytes >= MinBodyBytes, owner, $"MaxRequestBodyBytes ({MaxRequestBodyBytes}) must be at least {MinBodyBytes}.");
        OptionChecks.Require(
            MaxDeploymentBytes >= MinBodyBytes, owner, $"MaxDeploymentBytes ({MaxDeploymentBytes}) must be at least {MinBodyBytes}.");
        OptionChecks.Require(
            DefaultPageSize >= 1 && DefaultPageSize <= MaxPageSize && MaxPageSize <= MaxPageSizeLimit,
            owner,
            $"DefaultPageSize ({DefaultPageSize}) and MaxPageSize ({MaxPageSize}) must satisfy 1 <= DefaultPageSize <= MaxPageSize <= {MaxPageSizeLimit}.");
        return this;
    }
}
