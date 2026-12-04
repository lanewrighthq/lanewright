using Engine.LoadTests.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Engine.Integration.Tests.Load;

/// <summary>
/// A node that has the two metrics routes of a load node and nothing else: it answers with its snapshot until a run resets it, and
/// then, when it dies at the reset, answers 503 to everything, as a node that stopped in the window.
/// </summary>
internal sealed class StubNode : IAsyncDisposable
{
    private readonly WebApplication _app;
    private volatile bool _dead;

    private StubNode(WebApplication app) => _app = app;

    public Uri Url => new(_app.Urls.First());

    public static async Task<StubNode> StartAsync(bool diesAtReset, MetricsSnapshot snapshot, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var node = new StubNode(app);
        app.MapGet(LoadHost.MetricsPath, () => node._dead ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.Ok(snapshot));
        app.MapPost(LoadHost.MetricsResetPath, () =>
        {
            node._dead = diesAtReset;
            return Results.NoContent();
        });
        await app.StartAsync(ct);
        return node;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
