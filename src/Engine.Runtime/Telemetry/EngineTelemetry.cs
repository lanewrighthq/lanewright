using System.Diagnostics;

namespace Engine.Runtime.Telemetry;

/// <summary>
/// The names of the engine's meter and activity source, for a host to subscribe to (such as OpenTelemetry's
/// <c>AddMeter</c> and <c>AddSource</c>). The runtime uses only the .NET APIs and no telemetry SDK (K40).
/// </summary>
public static class EngineTelemetry
{
    public const string MeterName = "Engine.Runtime";

    public const string ActivitySourceName = "Engine.Runtime";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
