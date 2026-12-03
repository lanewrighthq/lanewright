using System.Diagnostics;
using OpenTelemetry;

namespace Engine.Host;

/// <summary>
/// Removes from a span, before it is exported, the tags that hold what the telemetry must not carry (the owner's log rule
/// holds for telemetry too). It runs before any exporter: processors run in the order they were added.
/// </summary>
internal sealed class SpanTagRedactor : BaseProcessor<Activity>
{
    // Npgsql names its data source by the connection string without the password: the host, the user, the database
    // and the options. The span keeps the server address and the database name, which Npgsql tags on their own.
    private static readonly string[] Tags = ["db.npgsql.data_source"];

    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);

        foreach (var tag in Tags)
        {
            // A null value removes the tag.
            data.SetTag(tag, null);
        }
    }
}
