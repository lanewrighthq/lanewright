using System.Net;
using System.Text.Json;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Engine.Integration.Tests.Api;

public class DefinitionTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private static readonly string Version1 = BpmnXml.Wrap(Processes.StraightThrough);

    public static TheoryData<string, int, string?> UnusableKeys => new()
    {
        // Kestrel answers a NUL in the path itself (G9): no problem body.
        { "p%00", 400, null },
        { new string('p', EdgeLimits.MaxProcessKeyLength + 1), 404, "not-found" },
    };

    private async Task DeployTwoAsync()
    {
        await DeployDocumentAsync(Version1);
        await DeployDocumentAsync(BpmnXml.Definitions($"""<process id="p" name="Second">{Processes.StraightThrough}</process>"""));
    }

    [Fact]
    public async Task Definition_is_read_by_key_and_version()
    {
        await DeployTwoAsync();
        using var client = Api.ClientAs(TestCaller.Service);

        var latest = await (await client.GetAsync("/process-definitions/p", Ct)).JsonAsync();
        var first = await (await client.GetAsync("/process-definitions/p?version=1", Ct)).JsonAsync();

        Assert.Equal(2, latest.GetProperty("version").GetInt32());
        Assert.Equal("Second", latest.GetProperty("name").GetString());
        Assert.Equal("p", latest.GetProperty("key").GetString());
        Assert.True(latest.GetProperty("deployedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.NotEqual(Guid.Empty, latest.GetProperty("id").GetGuid());
        Assert.Equal(1, first.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("name").ValueKind);
    }

    [Fact]
    public async Task Xml_is_served_as_deployed()
    {
        await DeployTwoAsync();
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.GetAsync("/process-definitions/p/xml?version=1", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal(Version1, await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("/process-definitions/nope")]
    [InlineData("/process-definitions/p?version=9")]
    [InlineData("/process-definitions/p/xml?version=9")]
    public async Task Unknown_definition_or_version_is_404(string path)
    {
        await DeployTwoAsync();
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.GetAsync(path, Ct);

        await response.AssertProblemAsync(404, ApiErrors.DefinitionNotFound);
    }

    [Theory]
    [InlineData("/process-definitions/p?version=0")]
    [InlineData("/process-definitions/p?version=-1")]
    [InlineData("/process-definitions/p/xml?version=0")]
    [InlineData("/process-definitions/p?version=abc")]
    public async Task Version_below_one_is_400(string path)
    {
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.GetAsync(path, Ct);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Theory]
    [MemberData(nameof(UnusableKeys))]
    public async Task Unusable_key_in_the_path_is_404(string key, int status, string? code)
    {
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.GetAsync($"/process-definitions/{key}", Ct);

        if (code is null)
        {
            Assert.Equal(status, (int)response.StatusCode);
        }
        else
        {
            await response.AssertProblemAsync(status, code);
        }

        Assert.DoesNotContain(Api.Logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Definitions_need_a_role()
    {
        using var alice = Api.ClientAs(TestCaller.Alice);

        await (await alice.GetAsync("/process-definitions/p", Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);
    }
}
