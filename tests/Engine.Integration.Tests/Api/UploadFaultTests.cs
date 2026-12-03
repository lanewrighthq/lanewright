using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Engine.Integration.Tests.Api;

/// <summary>
/// What an upload whose form cannot be read does: the client always gets the same 400, and an I/O error (the host's own
/// disk, a full or read-only temporary directory) is also logged, so the operator has something to explain it (M3).
/// </summary>
public class UploadFaultTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private Exception _failure = new IOException("There is not enough space on the disk.");

    protected override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IStartupFilter>(new UnreadableFormFilter(() => _failure));
    }

    [Fact]
    public async Task An_io_error_reading_the_form_is_400_and_one_warning()
    {
        using var deployer = Api.ClientAs(TestCaller.Deployer);

        var response = await deployer.DeployAsync(Processes.StraightThrough);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        var logged = Assert.Single(Api.Logs.Named("UploadUnreadable"));
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Same(_failure, logged.Exception);
        Assert.Contains("/deployments", logged.Message, StringComparison.Ordinal);
        // A client can cause one too (a body that stops, a line that is too long): the text says both.
        Assert.Contains("client", logged.Message, StringComparison.Ordinal);
        Assert.Contains("temporary directory", logged.Message, StringComparison.Ordinal);
        Assert.Equal("Engine.Api.Endpoints.DeploymentEndpoints", logged.Category);
    }

    [Fact]
    public async Task A_malformed_form_is_400_and_not_logged()
    {
        _failure = new InvalidDataException("Multipart body length limit exceeded.");
        using var deployer = Api.ClientAs(TestCaller.Deployer);

        var response = await deployer.DeployAsync(Processes.StraightThrough);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.Empty(Api.Logs.Named("UploadUnreadable"));
    }

    // Puts a form that fails in front of the request, as the form reader of ASP.NET Core does when its temporary file
    // cannot be written.
    private sealed class UnreadableFormFilter(Func<Exception> failure) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            ArgumentNullException.ThrowIfNull(next);

            return app =>
            {
                app.Use((context, nextMiddleware) =>
                {
                    context.Features.Set<IFormFeature>(new FailingFormFeature(failure()));
                    return nextMiddleware(context);
                });
                next(app);
            };
        }
    }

    private sealed class FailingFormFeature(Exception failure) : IFormFeature
    {
        public bool HasFormContentType => true;

        public IFormCollection? Form { get; set; }

        public IFormCollection ReadForm() => throw failure;

        public Task<IFormCollection> ReadFormAsync(CancellationToken cancellationToken) => throw failure;
    }
}
