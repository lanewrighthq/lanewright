using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Api;
using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;

namespace Engine.LoadTests.Running;

/// <summary>What the <c>deploy</c> scenario measured (client side; the nodes' memory is read by hand, see the report).</summary>
/// <param name="LargeBytes">The size of the large document, below the API's deployment limit.</param>
/// <param name="LargeElements">The flow nodes of the large document.</param>
/// <param name="VersionDeploy">Per version of the one key: the time of its deployment.</param>
/// <param name="VersionStart">Per version: the start of one instance on it (it parses and caches the latest version).</param>
/// <param name="OldVersionTouch">Per version, after all were deployed: a command on its instance, which loads that old version.</param>
internal sealed record DeployResult(
    long LargeBytes,
    int LargeElements,
    bool LargeAccepted,
    double LargeDeployMs,
    double LargeStartMs,
    int Versions,
    int Failures,
    LatencySummary VersionDeploy,
    LatencySummary VersionStart,
    LatencySummary OldVersionTouch);

internal sealed record LatencySummary(double P50Ms, double P99Ms, double MaxMs)
{
    public static LatencySummary Of(LatencyHistogram histogram) => new(
        histogram.Percentile(0.50).TotalMilliseconds,
        histogram.Percentile(0.99).TotalMilliseconds,
        histogram.Max.TotalMilliseconds);
}

/// <summary>
/// The <c>deploy</c> scenario (Plan 2 M11, Plan 3 #5): no load. One document as large as the API takes, then <see cref="Versions"/>
/// versions of one key, each with an instance, then a command on every one of those instances, so that every old version is loaded
/// into the parsed-definition cache. Keys of their own: the load processes of the dataset are not touched.
/// </summary>
internal static class DeployRunner
{
    public const int Versions = 1000;
    public const string LargeKey = "load-deploy-large";
    public const string VersionedKey = "load-deploy-versions";

    // Room left below the API's limit for the multipart framing around the file.
    private const int FormOverheadBytes = 64 * 1024;

    private const string DeployResultFile = "deploy-result.json";
    private static readonly JsonSerializerOptions Options = ToolJson.Files;

    public static async Task<DeployResult> RunAsync(EngineClient client, Population population, string directory, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(population);
        ArgumentNullException.ThrowIfNull(output);

        var owner = population.Users[0];
        var failures = 0;

        var (largeXml, elements) = LargeDocument(new ApiOptions().MaxDeploymentBytes - FormOverheadBytes);
        var watch = Stopwatch.StartNew();
        var largeAccepted = await client.DeployAsync(owner.Tenant, LargeKey + ".bpmn", largeXml, ct) == ActionOutcome.Ok;
        var largeDeploy = watch.Elapsed;
        watch.Restart();
        var largeStarted = largeAccepted && await client.StartForIdAsync(owner.Tenant, LargeKey, [], ct) is not null;
        var largeStart = watch.Elapsed;
        failures += (largeAccepted ? 0 : 1) + (largeStarted || !largeAccepted ? 0 : 1);
        output.WriteLine($"Large document: {Encoding.UTF8.GetByteCount(largeXml):N0} bytes, {elements:N0} gateways, accepted {largeAccepted}, deploy {largeDeploy.TotalMilliseconds:N0} ms, first start {largeStart.TotalMilliseconds:N0} ms.");

        var deploys = new LatencyHistogram();
        var starts = new LatencyHistogram();
        var instances = new List<Guid>(Versions);
        var variables = new JsonObject { [LoadProcesses.Variables.Owner] = owner.UserId };
        for (var version = 1; version <= Versions; version++)
        {
            watch.Restart();
            if (await client.DeployAsync(owner.Tenant, VersionedKey + ".bpmn", VersionedDocument(version), ct) != ActionOutcome.Ok)
            {
                failures++;
                continue;
            }

            deploys.Record(watch.Elapsed);
            watch.Restart();
            if (await client.StartForIdAsync(owner.Tenant, VersionedKey, variables.DeepClone().AsObject(), ct) is { } instance)
            {
                starts.Record(watch.Elapsed);
                instances.Add(instance);
            }
            else
            {
                failures++;
            }
        }

        output.WriteLine($"{Versions} versions deployed, {instances.Count} instances started. Read the api node's memory now if the report needs the size before the old versions are loaded.");

        var touches = new LatencyHistogram();
        foreach (var instance in instances)
        {
            watch.Restart();
            if (await client.SetVariablesAsync(owner.Tenant, instance, new JsonObject { [LoadProcesses.Variables.Touched] = true }, ct) == ActionOutcome.Ok)
            {
                touches.Record(watch.Elapsed);
            }
            else
            {
                failures++;
            }
        }

        var result = new DeployResult(
            Encoding.UTF8.GetByteCount(largeXml), elements, largeAccepted, largeDeploy.TotalMilliseconds, largeStart.TotalMilliseconds,
            Versions, failures, LatencySummary.Of(deploys), LatencySummary.Of(starts), LatencySummary.Of(touches));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, DeployResultFile), JsonSerializer.Serialize(result, Options), ct);
        output.WriteLine(JsonSerializer.Serialize(result, Options));
        return result;
    }

    // start, a chain of exclusive gateways with default flows, end: as many as fit in the size.
    private static (string Xml, int Elements) LargeDocument(long maxBytes)
    {
        var head = Header(LargeKey, name: null) + "    <bpmn:startEvent id=\"start\" />\n    <bpmn:sequenceFlow id=\"f_start\" sourceRef=\"start\" targetRef=\"g0\" />\n";
        var tail = "    <bpmn:endEvent id=\"end\" />\n  </bpmn:process>\n</bpmn:definitions>\n";
        var text = new StringBuilder(head);
        var count = 0;
        while (true)
        {
            var element = Link(count, string.Create(CultureInfo.InvariantCulture, $"g{count + 1}"));
            if (text.Length + element.Length + tail.Length + EndLink(count + 1).Length > maxBytes)
            {
                break;
            }

            text.Append(element);
            count++;
        }

        // The last flow points at g{count}: that one is the gateway into the end.
        text.Append(EndLink(count)).Append(tail);
        return (text.ToString(), count + 1);
    }

    private static string EndLink(int last) => Link(last, "end");

    // One gateway of the chain and the default flow that leaves it.
    private static string Link(int number, string target) => string.Create(
        CultureInfo.InvariantCulture,
        $"    <bpmn:exclusiveGateway id=\"g{number}\" default=\"f{number}\" />\n    <bpmn:sequenceFlow id=\"f{number}\" sourceRef=\"g{number}\" targetRef=\"{target}\" />\n");

    // start, one task of the owner, end; the name makes each version's text differ.
    private static string VersionedDocument(int version) =>
        Header(VersionedKey, name: string.Create(CultureInfo.InvariantCulture, $"version {version}"))
        + "    <bpmn:startEvent id=\"start\" />\n    <bpmn:sequenceFlow id=\"f1\" sourceRef=\"start\" targetRef=\"" + LoadProcesses.Review + "\" />\n"
        + "    <bpmn:userTask id=\"" + LoadProcesses.Review + "\" ext:assignee=\"${" + LoadProcesses.Variables.Owner + "}\" />\n"
        + "    <bpmn:sequenceFlow id=\"f2\" sourceRef=\"" + LoadProcesses.Review + "\" targetRef=\"end\" />\n"
        + "    <bpmn:endEvent id=\"end\" />\n  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Header(string key, string? name) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:ext=\"urn:bpmn-engine:ext:1.0\" id=\"Definitions_" + key
        + "\" targetNamespace=\"http://bpmn.io/schema/bpmn\">\n"
        + "  <bpmn:process id=\"" + key + "\"" + (name is null ? string.Empty : " name=\"" + name + "\"") + " isExecutable=\"true\">\n";
}
