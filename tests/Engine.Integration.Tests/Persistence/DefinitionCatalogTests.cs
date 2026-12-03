using Engine.Core.Execution;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Definitions;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Integration.Tests.Persistence;

public class DefinitionCatalogTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string T = "t1";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    private DefinitionCatalog Catalog => new(Db);

    // Another name is another document, and so another version.
    private static string Xml(string name) => BpmnXml.Definitions($"""
        <process id="p" name="{name}">
          <startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>
        </process>
        """);

    private async Task DeployAsync(string tenant, string xml)
    {
        var store = new DefinitionStore(Db, new BpmnParser(new ExpressionCompiler()), new GuidV7IdGenerator(_time), _time);
        Assert.True((await store.DeployAsync(tenant, xml, Ct)).Success);
        _time.Advance(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Latest_or_given_version_is_found()
    {
        await DeployAsync(T, Xml("A"));
        await DeployAsync(T, Xml("B"));

        var latest = await Catalog.FindAsync(T, "p", null, Ct);
        var first = await Catalog.FindAsync(T, "p", 1, Ct);

        Assert.Equal(("p", 2, "B"), (latest!.Key, latest.Version, latest.Name));
        Assert.Equal(("p", 1, "A"), (first!.Key, first.Version, first.Name));
        Assert.NotEqual(latest.Id, first.Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), first.DeployedAt);
    }

    [Fact]
    public async Task Unknown_key_or_version_is_null()
    {
        await DeployAsync(T, Xml("A"));

        Assert.Null(await Catalog.FindAsync(T, "nope", null, Ct));
        Assert.Null(await Catalog.FindAsync(T, "p", 9, Ct));
        Assert.Null(await Catalog.FindXmlAsync(T, "nope", null, Ct));
        Assert.Null(await Catalog.FindXmlAsync(T, "p", 9, Ct));
    }

    [Fact]
    public async Task Xml_is_returned_as_deployed()
    {
        var xml = Xml("A");
        await DeployAsync(T, xml);
        await DeployAsync(T, Xml("B"));

        Assert.Equal(xml, await Catalog.FindXmlAsync(T, "p", 1, Ct));
        Assert.Equal(Xml("B"), await Catalog.FindXmlAsync(T, "p", null, Ct));
    }

    [Fact]
    public async Task Other_tenant_sees_nothing()
    {
        await DeployAsync(T, Xml("A"));

        Assert.Null(await Catalog.FindAsync("t2", "p", null, Ct));
        Assert.Null(await Catalog.FindXmlAsync("t2", "p", null, Ct));
    }
}
