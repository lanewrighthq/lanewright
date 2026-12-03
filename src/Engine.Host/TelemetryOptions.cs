using Engine.Runtime;

namespace Engine.Host;

/// <summary>Where the node sends its metrics and traces (K58).</summary>
internal sealed class TelemetryOptions
{
    public const string Section = "Telemetry";

    /// <summary>The OTLP/gRPC collector; null means no OpenTelemetry at all.</summary>
    public Uri? OtlpEndpoint { get; set; }

    /// <summary>The <c>service.name</c> of the node's telemetry.</summary>
    public string ServiceName { get; set; } = "bpmn-engine";

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal TelemetryOptions Validated()
    {
        const string owner = "telemetry";
        OptionChecks.Require(!string.IsNullOrWhiteSpace(ServiceName), owner, "ServiceName must not be blank.");
        OptionChecks.Require(
            OtlpEndpoint is null || OtlpEndpoint.IsAbsoluteUri, owner, $"OtlpEndpoint ({OtlpEndpoint}) must be an absolute URI.");
        return this;
    }
}
