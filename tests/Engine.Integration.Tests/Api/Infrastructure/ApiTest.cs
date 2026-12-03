using System.Net;
using System.Text;
using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>A test with a database and an <see cref="EngineApiFactory"/> of its own.</summary>
public abstract class ApiTest(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private EngineApiFactory? _api;

    protected EngineApiFactory Api =>
        _api ?? throw new InvalidOperationException("The factory is created by InitializeAsync.");

    protected virtual string Roles => "api";

    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();

    /// <summary>Deploys the process (wrapped in a document) as the deployer and checks the 201.</summary>
    protected Task DeployAsync(string processBody, string processId = "p") =>
        DeployDocumentAsync(BpmnXml.Wrap(processBody, processId));

    /// <summary>Deploys the document as the deployer and checks the 201.</summary>
    protected async Task DeployDocumentAsync(string xml)
    {
        using var deployer = Api.ClientAs(TestCaller.Deployer);
        var response = await deployer.DeployBytesAsync(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    protected virtual void ConfigureServices(IServiceCollection services)
    {
        // Nothing to replace by default.
    }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _api = new EngineApiFactory(Database, Roles, Settings, ConfigureServices);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
