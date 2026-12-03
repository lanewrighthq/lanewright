using Engine.Core.Execution;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Definitions;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Integration.Tests.Persistence;

public class DefinitionStoreTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string T = "t1";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private DefinitionStore? _store;

    private DefinitionStore Store => _store ??= NewStore();

    private DefinitionStore NewStore() =>
        new(Db, new BpmnParser(new ExpressionCompiler()), new GuidV7IdGenerator(_time), _time);

    // Another name is another document, and so another hash.
    private static string Xml(string name = "A") => BpmnXml.Definitions($"""
        <process id="p" name="{name}">
          <startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>
        </process>
        """);

    private Task<long> RowsAsync() => ScalarAsync<long>("SELECT count(*) FROM process_definition");

    [Fact]
    public async Task First_deploy_creates_version_1()
    {
        var r = await Store.DeployAsync(T, Xml(), Ct);

        Assert.True(r.Success);
        Assert.True(r.IsNewVersion);
        Assert.Empty(r.Errors);
        Assert.Equal(("p", 1), (r.Definition!.Key, r.Definition.Version));
        Assert.Equal(T, r.Definition.TenantId);
        Assert.Equal(32, await ScalarAsync<int>("SELECT length(hash) FROM process_definition"));
        Assert.Equal("A", await ScalarAsync<string>("SELECT name FROM process_definition"));
        Assert.Equal(_time.GetUtcNow(), await ScalarAsync<DateTimeOffset>("SELECT deployed_at FROM process_definition"));
    }

    [Fact]
    public async Task Same_xml_again_returns_the_same_version()
    {
        var first = await Store.DeployAsync(T, Xml(), Ct);

        var second = await Store.DeployAsync(T, Xml(), Ct);

        Assert.True(second.Success);
        Assert.False(second.IsNewVersion);
        Assert.Equal(first.Definition!.Id, second.Definition!.Id);
        Assert.Equal(1, second.Definition.Version);
        Assert.Equal(1, await RowsAsync());
    }

    [Fact]
    public async Task Changed_xml_creates_version_2()
    {
        await Store.DeployAsync(T, Xml("A"), Ct);

        var second = await Store.DeployAsync(T, Xml("B"), Ct);

        Assert.True(second.IsNewVersion);
        Assert.Equal(2, second.Definition!.Version);
        Assert.Equal(2, await RowsAsync());
    }

    [Fact]
    public async Task Reverting_to_older_xml_creates_version_3()
    {
        await Store.DeployAsync(T, Xml("A"), Ct);
        await Store.DeployAsync(T, Xml("B"), Ct);

        var third = await Store.DeployAsync(T, Xml("A"), Ct);

        Assert.True(third.IsNewVersion);
        Assert.Equal(3, third.Definition!.Version);
    }

    [Fact]
    public async Task Invalid_xml_is_rejected_and_nothing_is_stored()
    {
        var r = await Store.DeployAsync(T, BpmnXml.Wrap("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
            <scriptTask id="x"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>
            """), Ct);

        Assert.False(r.Success);
        Assert.False(r.IsNewVersion);
        Assert.Null(r.Definition);
        Assert.Contains(r.Errors, error => error.Code == ParseErrorCodes.UnsupportedElement);
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Tenants_version_independently()
    {
        var a = await Store.DeployAsync("t1", Xml("A"), Ct);
        var b = await Store.DeployAsync("t1", Xml("B"), Ct);

        var other = await Store.DeployAsync("t2", Xml("A"), Ct);

        Assert.Equal(2, b.Definition!.Version);
        Assert.Equal(1, other.Definition!.Version);
        Assert.True(other.IsNewVersion);
        Assert.Null(await Store.GetAsync("t2", a.Definition!.Id, Ct));
        // Also after the owner's definition is cached.
        Assert.NotNull(await Store.GetAsync("t1", a.Definition.Id, Ct));
        Assert.Null(await Store.GetAsync("t2", a.Definition.Id, Ct));
        Assert.Equal(1, (await Store.GetLatestAsync("t2", "p", Ct))!.Version);
    }

    [Fact]
    public async Task Concurrent_deploys_of_the_same_xml_create_one_version()
    {
        var results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => Store.DeployAsync(T, Xml(), Ct), Ct)));

        Assert.Equal(1, await RowsAsync());
        Assert.Single(results, r => r.IsNewVersion);
        Assert.Single(results.Select(r => r.Definition!.Id).Distinct());
    }

    [Fact]
    public async Task Concurrent_deploys_of_different_xml_get_consecutive_versions()
    {
        var results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(i => Task.Run(() => Store.DeployAsync(T, Xml($"n{i}"), Ct), Ct)));

        Assert.Equal(Enumerable.Range(1, 8), results.Select(r => r.Definition!.Version).Order());
    }

    [Fact]
    public async Task GetAsync_parses_once_and_caches()
    {
        var deployed = (await Store.DeployAsync(T, Xml(), Ct)).Definition!;
        var other = NewStore();

        var concurrent = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(async () => await other.GetAsync(T, deployed.Id, Ct), Ct)));
        var later = await other.GetAsync(T, deployed.Id, Ct);

        Assert.All(concurrent, found => Assert.Same(later!.Definition, found!.Definition));
        Assert.Equal((deployed.Id, T, "p", 1), (later!.Id, later.TenantId, later.Key, later.Version));
    }

    [Fact]
    public async Task GetLatestAsync_sees_a_version_deployed_by_another_store()
    {
        var other = NewStore();
        await Store.DeployAsync(T, Xml("A"), Ct);
        Assert.Equal(1, (await Store.GetLatestAsync(T, "p", Ct))!.Version);

        await other.DeployAsync(T, Xml("B"), Ct);

        Assert.Equal(2, (await Store.GetLatestAsync(T, "p", Ct))!.Version);
    }

    [Fact]
    public async Task Unknown_key_or_id_returns_null()
    {
        Assert.Null(await Store.GetLatestAsync(T, "yok", Ct));
        Assert.Null(await Store.GetAsync(T, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_definition_that_was_not_found_is_looked_for_again()
    {
        await Store.DeployAsync(T, Xml(), Ct);
        var later = new Guid("00000000-0000-0000-0000-00000000abcd");
        Assert.Null(await Store.GetAsync(T, later, Ct));

        await ScalarAsync<int>("""
            INSERT INTO process_definition (tenant_id, id, key, version, name, xml, hash, deployed_at)
            SELECT tenant_id, @later, key, 2, name, xml, hash, deployed_at FROM process_definition
            """, new { later });

        Assert.Equal(2, (await Store.GetAsync(T, later, Ct))!.Version);
    }

    [Fact]
    public async Task Stored_xml_that_no_longer_parses_throws_and_is_not_cached()
    {
        var id = (await Store.DeployAsync(T, Xml(), Ct)).Definition!.Id;
        await ScalarAsync<int>("UPDATE process_definition SET xml = '<broken'");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Store.GetAsync(T, id, Ct));

        Assert.Contains(ParseErrorCodes.InvalidXml, exception.Message, StringComparison.Ordinal);
        await ScalarAsync<int>("UPDATE process_definition SET xml = @xml", new { xml = Xml() });
        Assert.NotNull(await Store.GetAsync(T, id, Ct));
    }
}
