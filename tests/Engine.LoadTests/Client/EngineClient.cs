using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Api;
using Engine.Api.Contracts;
using Engine.Api.Endpoints;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Engine.LoadTests.Client;

/// <summary>What a task list is filtered by: exactly one of the two.</summary>
internal sealed record TaskListFilter(string? Assignee, string? CandidateGroup);

/// <summary>One page of tasks and the token of the next one.</summary>
internal sealed record TaskPage(IReadOnlyList<TaskResponse> Tasks, string? NextPage);

/// <summary>Where the feed reads the task lists from: the API, and a fake in a test.</summary>
internal interface ITaskSource
{
    /// <summary>One page of the tasks of a user or a group, as the caller (who is the user, or a member of the group).</summary>
    Task<(ActionOutcome Outcome, TaskPage? Page)> ListTasksAsync(LoadUser caller, TaskListFilter filter, string? page, CancellationToken ct);
}

/// <summary>
/// The tool's HTTP client for the API of the engine. It builds every URL from the API's own constants (the sub-routes are the
/// five segments below, which mirror <c>TaskEndpoints</c> and <c>InstanceEndpoints</c>, J9; <c>EngineClientRouteTests</c> binds them
/// to the mapped routes) and maps a response to an <see cref="ActionOutcome"/>. Nothing here prints a token or a variable.
/// </summary>
internal sealed class EngineClient : ITaskSource, IDisposable
{
    // The sub-routes of the API's endpoints, which the API types inline: they mirror TaskEndpoints and InstanceEndpoints.
    public const string ClaimSegment = "/claim";
    public const string CompleteSegment = "/complete";
    public const string StartSegment = "/start";
    public const string CancelSegment = "/cancel";
    public const string VariablesSegment = "/variables";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private const string KeyParameter = "{key}";
    private const string IdParameter = "{id}";
    private const string ReasonText = "load";
    private const string TimeoutStatus = "timeout";
    private const string TransportStatus = "transport";

    // The names of the members of the API's JSON bodies, as the API writes them.
    private static readonly string VariablesMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(StartRequest.Variables));
    private static readonly string ReasonMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(CancelRequest.Reason));
    private static readonly JsonSerializerOptions Web = ToolJson.Web;

    /// <summary>The page size of every list the tool reads: the API's largest.</summary>
    public static readonly int PageSize = new ApiOptions().MaxPageSize;

    private static readonly string[] ExpectedCodes = [ApiErrors.TaskClaimed, ApiErrors.TaskNotFound];

    private readonly HttpClient _http;
    private readonly string[] _nodes;
    private readonly TokenBook _tokens;
    private readonly bool _idempotencyKeys;
    private readonly ConcurrentDictionary<string, long> _failures = new();
    private long _next;

    /// <param name="nodes">The API nodes; calls go to them in turn.</param>
    /// <param name="connections">The most connections to one node.</param>
    public EngineClient(IReadOnlyList<Uri> nodes, TokenBook tokens, int connections, bool idempotencyKeys)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentOutOfRangeException.ThrowIfZero(nodes.Count);

        _nodes = [.. nodes.Select(node => node.GetLeftPart(UriPartial.Authority))];
        _tokens = tokens;
        _idempotencyKeys = idempotencyKeys;
        _http = new HttpClient(
            new SocketsHttpHandler
            {
                MaxConnectionsPerServer = connections,
                UseProxy = false,
                UseCookies = false,
                AllowAutoRedirect = false,
            },
            disposeHandler: true)
        {
            Timeout = RequestTimeout,
            DefaultRequestVersion = HttpVersion.Version11,
        };
    }

    /// <summary>The routes the client uses (method and template, with <c>{key}</c> and <c>{id}</c>), so a test can look for them in the host.</summary>
    public static IReadOnlyList<(HttpMethod Method, string Template)> Routes { get; } =
    [
        (HttpMethod.Post, StartPath(KeyParameter)),
        (HttpMethod.Get, TaskEndpoints.TasksPath),
        (HttpMethod.Post, TaskPath(IdParameter) + ClaimSegment),
        (HttpMethod.Post, TaskPath(IdParameter) + CompleteSegment),
        (HttpMethod.Get, InstancePath(IdParameter)),
        (HttpMethod.Post, InstancePath(IdParameter) + CancelSegment),
        (HttpMethod.Patch, InstancePath(IdParameter) + VariablesSegment),
        (HttpMethod.Post, DeploymentEndpoints.Path),
    ];

    /// <summary>The failures of the run by what happened ("start 500", "complete timeout"), for the report.</summary>
    public IReadOnlyDictionary<string, long> Failures => _failures.ToDictionary(pair => pair.Key, pair => pair.Value);

    public void Dispose() => _http.Dispose();

    public Task<ActionOutcome> StartAsync(string tenant, string processKey, JsonObject variables, CancellationToken ct) =>
        SendAsync(
            nameof(StartAsync), HttpMethod.Post, StartPath(processKey), _tokens.Service(tenant),
            new JsonObject { [VariablesMember] = variables }, expectRefusals: false, ct);

    /// <summary>Starts an instance and returns its id; <c>null</c> when the start failed.</summary>
    public async Task<Guid?> StartForIdAsync(string tenant, string processKey, JsonObject variables, CancellationToken ct)
    {
        Guid? id = null;
        var outcome = await SendAsync(
            nameof(StartForIdAsync), HttpMethod.Post, StartPath(processKey), _tokens.Service(tenant),
            new JsonObject { [VariablesMember] = variables }, expectRefusals: false, ct,
            async response => id = (await response.Content.ReadFromJsonAsync<CommandResponse>(Web, ct))?.InstanceId);
        return outcome == ActionOutcome.Ok ? id : null;
    }

    /// <summary>Deploys a document as the API's multipart form, with an admin of the tenant.</summary>
    public Task<ActionOutcome> DeployAsync(string tenant, string fileName, string xml, CancellationToken ct)
    {
        var form = new MultipartFormDataContent { { new StringContent(xml, Encoding.UTF8, MediaTypeNames.Application.Xml), DeploymentEndpoints.FileField, fileName } };
        return SendAsync(nameof(DeployAsync), HttpMethod.Post, DeploymentEndpoints.Path, _tokens.Admin(tenant), body: null, expectRefusals: false, ct, content: form);
    }

    public Task<ActionOutcome> ClaimAsync(LoadUser user, Guid taskId, CancellationToken ct) =>
        SendAsync(nameof(ClaimAsync), HttpMethod.Post, TaskPath(taskId.ToString()) + ClaimSegment, _tokens.For(user), body: null, expectRefusals: true, ct);

    public Task<ActionOutcome> CompleteAsync(LoadUser user, Guid taskId, JsonObject? variables, CancellationToken ct) =>
        SendAsync(
            nameof(CompleteAsync), HttpMethod.Post, TaskPath(taskId.ToString()) + CompleteSegment, _tokens.For(user),
            variables is null ? null : new JsonObject { [VariablesMember] = variables }, expectRefusals: true, ct);

    public Task<ActionOutcome> SetVariablesAsync(string tenant, Guid instanceId, JsonObject variables, CancellationToken ct) =>
        SendAsync(
            nameof(SetVariablesAsync), HttpMethod.Patch, InstancePath(instanceId.ToString()) + VariablesSegment, _tokens.Admin(tenant),
            variables, expectRefusals: false, ct);

    public Task<ActionOutcome> CancelAsync(string tenant, Guid instanceId, CancellationToken ct) =>
        SendAsync(
            nameof(CancelAsync), HttpMethod.Post, InstancePath(instanceId.ToString()) + CancelSegment, _tokens.Admin(tenant),
            new JsonObject { [ReasonMember] = ReasonText }, expectRefusals: false, ct);

    public Task<ActionOutcome> GetInstanceAsync(string tenant, Guid instanceId, CancellationToken ct) =>
        SendAsync(nameof(GetInstanceAsync), HttpMethod.Get, InstancePath(instanceId.ToString()), _tokens.Service(tenant), body: null, expectRefusals: false, ct);

    /// <inheritdoc/>
    public async Task<(ActionOutcome Outcome, TaskPage? Page)> ListTasksAsync(LoadUser caller, TaskListFilter filter, string? page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = new StringBuilder($"{TaskEndpoints.TasksPath}?{PageQuery.PageSizeName}={PageSize}");
        if (filter.Assignee is { } assignee)
        {
            query.Append('&').Append(TaskFilter.AssigneeName).Append('=').Append(Uri.EscapeDataString(assignee));
        }

        if (filter.CandidateGroup is { } group)
        {
            query.Append('&').Append(TaskFilter.CandidateGroupName).Append('=').Append(Uri.EscapeDataString(group));
        }

        if (page is not null)
        {
            query.Append('&').Append(PageQuery.PageName).Append('=').Append(Uri.EscapeDataString(page));
        }

        TaskPage? result = null;
        var outcome = await SendAsync(
            nameof(ListTasksAsync), HttpMethod.Get, query.ToString(), _tokens.For(caller), body: null, expectRefusals: false, ct,
            async response =>
            {
                var body = await response.Content.ReadFromJsonAsync<PageResponse<TaskResponse>>(Web, ct);
                result = new TaskPage(body?.Items ?? [], body?.NextPage);
            });
        return (outcome, result);
    }

    private static string StartPath(string key) => $"{DefinitionEndpoints.PathPrefix}/{key}{StartSegment}";

    private static string TaskPath(string id) => $"{TaskEndpoints.TasksPath}/{id}";

    private static string InstancePath(string id) => $"{InstanceEndpoints.InstancesPath}/{id}";

    private async Task<ActionOutcome> SendAsync(
        string action,
        HttpMethod method,
        string path,
        string token,
        JsonObject? body,
        bool expectRefusals,
        CancellationToken ct,
        Func<HttpResponseMessage, Task>? read = null,
        HttpContent? content = null)
    {
        var node = _nodes[(int)(Interlocked.Increment(ref _next) % _nodes.Length)];
        using var request = new HttpRequestMessage(method, node + path);
        request.Headers.Authorization = new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, token);
        if (_idempotencyKeys && method != HttpMethod.Get)
        {
            request.Headers.TryAddWithoutValidation(IdempotencyKey.Header, Guid.NewGuid().ToString("N"));
        }

        request.Content = body is null ? content : new StringContent(body.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);

        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                if (read is not null)
                {
                    await read(response);
                }

                return ActionOutcome.Ok;
            }

            if (expectRefusals && await IsExpectedRefusalAsync(response, ct))
            {
                return ActionOutcome.Refused;
            }

            return Failed(action, ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // The client's own timeout, not the end of the run.
            return Failed(action, TimeoutStatus);
        }
        catch (HttpRequestException)
        {
            return Failed(action, TransportStatus);
        }
    }

    // A claimed task, or a task that is gone (its instance was cancelled): refusals the workload expects.
    private static async Task<bool> IsExpectedRefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound))
        {
            return false;
        }

        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.TryGetProperty(ApiProblem.CodeMember, out var code) && ExpectedCodes.Contains(code.GetString());
        }
        catch (JsonException)
        {
            // A body that is no problem document is not a refusal the API makes.
            return false;
        }
    }

    private ActionOutcome Failed(string action, string status)
    {
        _failures.AddOrUpdate($"{action} {status}", 1, (_, count) => count + 1);
        return ActionOutcome.Failed;
    }
}
