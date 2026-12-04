using System.Text.Json.Nodes;
using Engine.LoadTests.Hosting;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Integration.Tests.Load;

public sealed class LoadHandlerTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceTaskContext Context(string tenant) =>
        new(tenant, Guid.NewGuid(), Guid.NewGuid(), "notify", "load-service", [], Attempt: 1);

    private static LoadServiceHandler Handler(FakeTimeProvider time, LoadHandlerMode mode, params string[] tenants) => new(
        Options.Create(new LoadHandlerOptions { Mode = mode, Delay = Delay, Tenants = tenants }), time);

    [Fact]
    public async Task Noop_returns_handled_at_once()
    {
        var result = await Handler(new FakeTimeProvider(), LoadHandlerMode.Noop).HandleAsync(Context("t01"), Ct);

        Assert.Equal(true, (bool?)result!["handled"]);
    }

    [Fact]
    public async Task Slow_answers_after_its_delay_and_not_before()
    {
        var time = new FakeTimeProvider();
        var pending = Handler(time, LoadHandlerMode.Slow).HandleAsync(Context("t01"), Ct);

        time.Advance(Delay - TimeSpan.FromMilliseconds(1));
        Assert.False(pending.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(true, (bool?)(await pending)!["handled"]);
    }

    [Fact]
    public async Task Hang_waits_until_it_is_cancelled()
    {
        var time = new FakeTimeProvider();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = Handler(time, LoadHandlerMode.Hang).HandleAsync(Context("t01"), cts.Token);

        time.Advance(TimeSpan.FromDays(365));
        Assert.False(pending.IsCompleted);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Ignore_answers_after_its_delay_even_when_it_is_cancelled()
    {
        // The slow-handler scenario: the executor gives up on the handler (engine.jobs.abandoned), the handler goes on.
        var time = new FakeTimeProvider();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = Handler(time, LoadHandlerMode.Ignore).HandleAsync(Context("t01"), cts.Token);

        await cts.CancelAsync();
        Assert.False(pending.IsCompleted);
        time.Advance(Delay);

        Assert.Equal(true, (bool?)(await pending)!["handled"]);
    }

    [Fact]
    public async Task Only_the_named_tenants_are_slowed()
    {
        var time = new FakeTimeProvider();
        var handler = Handler(time, LoadHandlerMode.Slow, "t01");

        var other = await handler.HandleAsync(Context("t02"), Ct);
        var named = handler.HandleAsync(Context("t01"), Ct);

        Assert.Equal(true, (bool?)other!["handled"]);
        Assert.False(named.IsCompleted);
        time.Advance(Delay);
        Assert.IsType<JsonObject>(await named);
    }
}
