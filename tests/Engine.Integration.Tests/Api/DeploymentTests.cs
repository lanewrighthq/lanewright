using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;

namespace Engine.Integration.Tests.Api;

public class DeploymentTests(PostgresFixture fixture) : ApiTest(fixture)
{
    // The deployment limit is above the JSON limit, and a valid file of a few KB sits between them.
    private const int JsonLimit = 1024;
    private const int DeploymentLimit = 4096;

    // The most errors a 422 lists (the parser's limit and the one that says more were found), and a body that a
    // listing of them cannot pass: about 100 bytes each.
    private const int MaxListedErrors = BpmnParser.MaxReportedErrors + 1;
    private const int ErrorBodyLimit = 16 * 1024;

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Api:MaxRequestBodyBytes"] = JsonLimit.ToString(CultureInfo.InvariantCulture),
        ["Api:MaxDeploymentBytes"] = DeploymentLimit.ToString(CultureInfo.InvariantCulture),
    };

    private HttpClient Deployer => Api.ClientAs(TestCaller.Deployer);

    private Task<long> RowsAsync() => ScalarAsync<long>("SELECT count(*) FROM process_definition");

    private static string Named(string name) => BpmnXml.Definitions(
        $"""<process id="p" name="{name}">{Processes.StraightThrough}</process>""");

    [Fact]
    public async Task Deploy_creates_versions_and_a_repeat_is_200()
    {
        using var client = Deployer;

        var first = await client.DeployAsync(Processes.StraightThrough);
        var firstBody = await first.JsonAsync();
        var repeat = await client.DeployAsync(Processes.StraightThrough);
        var repeatBody = await repeat.JsonAsync();
        var other = await client.DeployBytesAsync(Encoding.UTF8.GetBytes(Named("B")));
        var otherBody = await other.JsonAsync();

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal("p", firstBody.GetProperty("key").GetString());
        Assert.Equal(1, firstBody.GetProperty("version").GetInt32());
        Assert.True(firstBody.GetProperty("isNewVersion").GetBoolean());
        Assert.Equal("/process-definitions/p?version=1", first.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(1, repeatBody.GetProperty("version").GetInt32());
        Assert.False(repeatBody.GetProperty("isNewVersion").GetBoolean());
        Assert.Equal(firstBody.GetProperty("id").GetGuid(), repeatBody.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(2, otherBody.GetProperty("version").GetInt32());
        Assert.Equal(2, await RowsAsync());
    }

    [Fact]
    public async Task Invalid_definition_is_422_with_every_error()
    {
        using var client = Deployer;

        var response = await client.DeployAsync(
            """<startEvent id="s"/><sequenceFlow id="f9" sourceRef="s" targetRef="nowhere"/><scriptTask id="x"/>""");

        var problem = await response.AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        var errors = problem.Raw.GetProperty("errors").EnumerateArray().ToList();
        var pairs = errors.Select(error => (error.GetProperty("elementId").GetString(), error.GetProperty("code").GetString())).ToList();
        Assert.Contains(("x", "UnsupportedElement"), pairs);
        Assert.Contains(("f9", "DanglingFlow"), pairs);
        Assert.All(errors, error => Assert.False(string.IsNullOrEmpty(error.GetProperty("message").GetString())));
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Timer_start_is_reported()
    {
        using var client = Deployer;

        var response = await client.DeployAsync(Processes.TimerStart("<timeCycle>R/PT1H</timeCycle>"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var start = Assert.Single((await response.JsonAsync()).GetProperty("timerStarts").EnumerateArray());
        Assert.Equal("ts", start.GetProperty("startEventId").GetString());
        Assert.True(start.GetProperty("dueAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Xml_with_byte_order_mark_deploys()
    {
        using var client = Deployer;
        var xml = BpmnXml.Wrap(Processes.StraightThrough);
        Assert.Equal(HttpStatusCode.Created, (await client.DeployBytesAsync(Encoding.UTF8.GetBytes(xml))).StatusCode);

        var utf8 = await client.DeployBytesAsync([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(xml)]);
        var utf16 = await client.DeployBytesAsync([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)]);

        foreach (var response in new[] { utf8, utf16 })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False((await response.JsonAsync()).GetProperty("isNewVersion").GetBoolean());
        }

        Assert.Equal(1, await RowsAsync());
    }

    [Fact]
    public async Task Xml_that_is_not_utf8_is_400()
    {
        using var client = Deployer;

        var response = await client.DeployBytesAsync([0x3C, 0xC3, 0x28]);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.Equal("The file is not UTF-8 or UTF-16 text.", problem.Detail);
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Deployment_over_the_limit_is_413()
    {
        using var client = Deployer;

        var response = await client.DeployBytesAsync(new byte[2 * DeploymentLimit]);

        await response.AssertProblemAsync(413, ApiErrors.RequestTooLarge);
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Deployment_above_the_json_limit_is_accepted()
    {
        using var client = Deployer;
        var xml = BpmnXml.Wrap(Processes.StraightThrough)
            .Replace("<process", $"<!--{new string('x', 3000)}--><process", StringComparison.Ordinal);

        var response = await client.DeployBytesAsync(Encoding.UTF8.GetBytes(xml));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Deployment_without_a_file_part_is_400()
    {
        using var client = Deployer;
        using var noFile = new MultipartFormDataContent { { new StringContent("x"), "file" } };
        using var wrongName = new MultipartFormDataContent { { new ByteArrayContent([1]), "other", "a.bpmn" } };
        using var two = new MultipartFormDataContent
        {
            { new ByteArrayContent([1]), "file", "a.bpmn" },
            { new ByteArrayContent([2]), "file", "b.bpmn" },
        };

        foreach (var form in new[] { noFile, wrongName, two })
        {
            var response = await client.PostAsync("/deployments", form, Ct);

            await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        }

        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Deployment_that_is_not_a_form_is_415()
    {
        using var client = Deployer;
        using var body = new StringContent(BpmnXml.Wrap(Processes.StraightThrough), Encoding.UTF8, "application/xml");

        var response = await client.PostAsync("/deployments", body, Ct);

        await response.AssertProblemAsync(415, ApiErrors.UnsupportedMediaType);
    }

    [Fact]
    public async Task Deployment_with_a_malformed_form_is_400()
    {
        using var client = Deployer;
        using var noBoundary = new StringContent("--x", Encoding.UTF8, "multipart/form-data");
        using var truncated = new ChunkedForm(0);

        var first = await client.PostAsync("/deployments", noBoundary, Ct);
        var second = await client.PostAsync("/deployments", truncated, Ct);

        await first.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        await second.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.Empty(Api.Logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task A_chunked_body_over_the_limit_is_413()
    {
        using var client = Deployer;
        using var body = new ChunkedForm(2 * DeploymentLimit);

        var response = await client.PostAsync("/deployments", body, Ct);

        await response.AssertProblemAsync(413, ApiErrors.RequestTooLarge);
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Other_parts_beside_the_one_file_are_ignored()
    {
        using var client = Deployer;
        using var form = new MultipartFormDataContent
        {
            { new StringContent("note"), "comment" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(BpmnXml.Wrap(Processes.StraightThrough))), "file", "process.bpmn" },
            { new StringContent("more"), "other" },
        };

        var response = await client.PostAsync("/deployments", form, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task An_empty_file_is_an_invalid_definition()
    {
        using var client = Deployer;

        var response = await client.DeployBytesAsync([]);

        var problem = await response.AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        Assert.Equal("InvalidXml", Assert.Single(problem.Raw.GetProperty("errors").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task An_empty_form_is_400()
    {
        using var client = Deployer;
        using var form = new MultipartFormDataContent();

        var response = await client.PostAsync("/deployments", form, Ct);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Fact]
    public async Task Only_a_multipart_form_is_accepted()
    {
        using var client = Deployer;
        using var urlencoded = new FormUrlEncodedContent([KeyValuePair.Create("file", BpmnXml.Wrap(Processes.StraightThrough))]);

        var response = await client.PostAsync("/deployments", urlencoded, Ct);

        await response.AssertProblemAsync(415, ApiErrors.UnsupportedMediaType);
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task A_process_id_over_the_limit_is_refused_and_the_longest_one_is_read_back()
    {
        using var deployer = Deployer;
        using var service = Api.ClientAs(TestCaller.Service);
        var tooLong = new string('k', EdgeLimits.MaxProcessKeyLength + 1);
        var longest = new string('k', EdgeLimits.MaxProcessKeyLength);

        var refused = await deployer.DeployAsync(Processes.StraightThrough, tooLong);
        var accepted = await deployer.DeployAsync(Processes.StraightThrough, longest);
        var read = await service.GetAsync(accepted.Headers.Location, Ct);

        var problem = await refused.AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        var error = Assert.Single(problem.Raw.GetProperty("errors").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, error.GetProperty("elementId").ValueKind);
        Assert.DoesNotContain(tooLong, problem.Raw.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(1, await RowsAsync());
        Assert.Equal(longest, (await read.JsonAsync()).GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task A_process_id_that_a_path_cannot_carry_is_refused_and_not_deployed(string key)
    {
        using var client = Deployer;

        var response = await client.DeployAsync(Processes.StraightThrough, key);

        var problem = await response.AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        var error = Assert.Single(problem.Raw.GetProperty("errors").EnumerateArray());
        Assert.Equal("InvalidAttribute", error.GetProperty("code").GetString());
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task Errors_of_one_small_document_stay_small()
    {
        using var client = Deployer;
        var longId = new string('k', 2 * EdgeLimits.MaxProcessKeyLength);
        var children = string.Concat(Enumerable.Repeat("<userTask/>", 110));

        // Without the limits, each of the 110 errors named the container with its long id, in two members.
        var response = await client.DeployAsync($"""<startEvent id="s"/><subProcess id="sp">{children}</subProcess><subProcess id="{longId}">{children}</subProcess>""");

        var problem = await response.AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        var errors = problem.Raw.GetProperty("errors").EnumerateArray().ToList();
        Assert.True(errors.Count <= MaxListedErrors, $"{errors.Count} errors");
        Assert.Equal("TooManyErrors", errors[^1].GetProperty("code").GetString());
        Assert.DoesNotContain(longId, problem.Raw.GetRawText(), StringComparison.Ordinal);
        Assert.True(problem.Raw.GetRawText().Length < ErrorBodyLimit, $"The body has {problem.Raw.GetRawText().Length} characters.");
    }

    [Fact]
    public async Task A_process_id_with_non_ascii_letters_is_read_back_through_the_location()
    {
        using var deployer = Deployer;
        using var service = Api.ClientAs(TestCaller.Service);

        var response = await deployer.DeployAsync(Processes.StraightThrough, "s\u00fcre\u00e7_onay");
        var read = await service.GetAsync(response.Headers.Location, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("s\u00fcre\u00e7_onay", (await read.JsonAsync()).GetProperty("key").GetString());
    }

    [Fact]
    public async Task Only_deployers_and_admins_may_deploy()
    {
        using var service = Api.ClientAs(TestCaller.Service);
        using var anonymous = Api.ClientAs(null);

        await (await service.DeployAsync(Processes.StraightThrough)).AssertProblemAsync(403, ApiErrors.Forbidden);
        await (await anonymous.DeployAsync(Processes.StraightThrough)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
    }

    // A form that ends in the middle of its file part, after the given number of bytes of it, sent chunked so that
    // the length does not give it away.
    private sealed class ChunkedForm : HttpContent
    {
        private const string Boundary = "cut";

        private readonly int _fileBytes;

        public ChunkedForm(int fileBytes)
        {
            _fileBytes = fileBytes;
            Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/form-data; boundary={Boundary}");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var text = $"--{Boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.bpmn\"\r\n\r\n<definitions";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text));
            await stream.WriteAsync(new byte[_fileBytes]);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
