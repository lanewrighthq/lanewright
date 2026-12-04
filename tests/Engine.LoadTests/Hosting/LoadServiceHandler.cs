using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.Options;

namespace Engine.LoadTests.Hosting;

/// <summary>How the service tasks of the load host behave. A name in JSON, whatever the options of the host or the reader (NodeInfo).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoadHandlerMode>))]
internal enum LoadHandlerMode
{
    /// <summary>Answers at once.</summary>
    Noop,

    /// <summary>Answers after <see cref="LoadHandlerOptions.Delay"/>.</summary>
    Slow,

    /// <summary>Never answers; ends only when it is cancelled.</summary>
    Hang,

    /// <summary>
    /// Answers after <see cref="LoadHandlerOptions.Delay"/> and ignores its cancellation token, so that the executor abandons it
    /// when its time is up (J7): the only mode that makes <c>engine.jobs.abandoned</c> rise.
    /// </summary>
    Ignore,
}

internal sealed class LoadHandlerOptions
{
    public const string Section = $"{LoadProfile.Section}:Handler";

    public LoadHandlerMode Mode { get; set; } = LoadHandlerMode.Noop;

    /// <summary>The delay of <see cref="LoadHandlerMode.Slow"/>.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>The tenants the mode applies to; empty means every tenant, otherwise the others are answered at once.</summary>
    public IReadOnlyList<string> Tenants { get; set; } = [];
}

/// <summary>The handler of every service task of the load processes.</summary>
internal sealed class LoadServiceHandler(IOptions<LoadHandlerOptions> options, TimeProvider time) : IServiceTaskHandler
{
    private const string Handled = """{"handled":true}""";

    public async Task<JsonObject?> HandleAsync(ServiceTaskContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        RecordLag(context);
        var settings = options.Value;
        if (settings.Tenants.Count == 0 || settings.Tenants.Contains(context.TenantId))
        {
            switch (settings.Mode)
            {
                case LoadHandlerMode.Slow:
                    await Task.Delay(settings.Delay, time, ct);
                    break;
                case LoadHandlerMode.Hang:
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, ct);
                    break;
                case LoadHandlerMode.Ignore:
                    await Task.Delay(settings.Delay, time, CancellationToken.None);
                    break;
                case LoadHandlerMode.Noop:
                    break;
            }
        }

        return JsonNode.Parse(Handled)!.AsObject();
    }

    // The completion that led here sent its time in the variables (J8): how long the job waited in its lane, by tenant.
    private void RecordLag(ServiceTaskContext context)
    {
        if (context.Variables[LoadProcesses.Variables.DueMs] is JsonValue sent && sent.TryGetValue<long>(out var sentAtMs))
        {
            var lag = time.GetUtcNow().ToUnixTimeMilliseconds() - sentAtMs;
            LoadInstruments.HandlerLag.Record(Math.Max(lag, 0) / 1000.0, new KeyValuePair<string, object?>(InstrumentNames.Tags.Tenant, context.TenantId));
        }
    }
}
