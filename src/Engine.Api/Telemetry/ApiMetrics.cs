using System.Diagnostics.Metrics;

namespace Engine.Api.Telemetry;

/// <summary>The API's instruments, on one meter named <see cref="MeterName"/>.</summary>
/// <remarks>One instance per service provider; the meter comes from the provider's <see cref="IMeterFactory"/>.</remarks>
public sealed class ApiMetrics
{
    /// <summary>The name a host subscribes to.</summary>
    public const string MeterName = "Engine.Api";

    private readonly Counter<long> _problems;

    public ApiMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter = meterFactory.Create(MeterName);
        _problems = Meter.CreateCounter<long>("engine.api.problems", description: "Problems the API answered with, by status and code.");
    }

    public Meter Meter { get; }

    /// <summary>Counts one problem; called only by <c>ProblemShaping</c>, which every problem passes.</summary>
    internal void ProblemWritten(int status, string code) =>
        _problems.Add(1, new KeyValuePair<string, object?>("status", status), new KeyValuePair<string, object?>("code", code));
}
