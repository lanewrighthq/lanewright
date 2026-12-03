using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Engine.Api.Http;
using Engine.Core.Tests.Harness;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>A problem a response carried: the members every problem has, and the whole body for the rest.</summary>
public sealed record ProblemBody(int Status, string Code, string? Detail, JsonElement Raw);

/// <summary>What the API tests do with a client and a response.</summary>
public static class ApiCalls
{
    /// <summary>A client of the host that sends a token of the caller; none for null.</summary>
    public static HttpClient ClientAs(this EngineApiFactory api, TestCaller? caller)
    {
        ArgumentNullException.ThrowIfNull(api);

        var client = api.CreateClient();
        if (caller is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Issue(caller));
        }

        return client;
    }

    /// <summary>
    /// Checks that the response is the problem with the status and code, in the shape every problem has (RFC 7807, the
    /// <c>type</c> of the code, a title and a <c>traceId</c>), and returns it.
    /// </summary>
    public static async Task<ProblemBody> AssertProblemAsync(this HttpResponseMessage response, int status, string code)
    {
        ArgumentNullException.ThrowIfNull(response);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(text);
        var raw = document.RootElement.Clone();
        Assert.Equal(status, raw.GetProperty("status").GetInt32());
        Assert.Equal(code, raw.GetProperty("code").GetString());
        Assert.Equal($"urn:bpmn-engine:error:{code}", raw.GetProperty("type").GetString());
        Assert.False(string.IsNullOrEmpty(raw.GetProperty("traceId").GetString()));
        Assert.False(string.IsNullOrEmpty(raw.GetProperty("title").GetString()));
        var detail = raw.TryGetProperty("detail", out var member) ? member.GetString() : null;
        return new ProblemBody(status, code, detail, raw);
    }

    /// <summary>Deploys the process (wrapped in a document) as the multipart upload a client sends.</summary>
    public static Task<HttpResponseMessage> DeployAsync(this HttpClient client, string processBody, string processId = "p") =>
        client.DeployBytesAsync(Encoding.UTF8.GetBytes(BpmnXml.Wrap(processBody, processId)));

    /// <summary>Deploys the bytes as the file part <c>file</c> of a multipart form.</summary>
    public static Task<HttpResponseMessage> DeployBytesAsync(this HttpClient client, byte[] file)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(file);

        var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", "process.bpmn" } };
        return client.PostAsync("/deployments", form, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Starts an instance of the process as the client, with the JSON as the body and the idempotency key if there is one;
    /// checks the 201 and returns the id of the instance.
    /// </summary>
    public static async Task<Guid> StartInstanceAsync(
        this HttpClient client, string process, string json = "{}", string? idempotencyKey = null)
    {
        var response = await client.SendJsonAsync(HttpMethod.Post, $"/process-definitions/{process}/start", json, idempotencyKey);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.JsonAsync()).GetProperty("instanceId").GetGuid();
    }

    /// <summary>The body of the response as JSON, whatever its status.</summary>
    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Sends the text as the JSON body of the request (none for <c>null</c>, which also sends no content type), with the
    /// idempotency key as the header when there is one.
    /// </summary>
    public static Task<HttpResponseMessage> SendJsonAsync(
        this HttpClient client, HttpMethod method, string path, string? json = null, string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(method);

        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (idempotencyKey is not null)
        {
            // Not validated by the client: the tests send keys the server must refuse.
            request.Headers.TryAddWithoutValidation(IdempotencyKey.Header, idempotencyKey);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
