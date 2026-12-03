using System.Text.RegularExpressions;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests.Client;
using Engine.LoadTests.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Load;

// J9: the client types five sub-routes of its own; this binds every route it uses to a route the host maps.
public sealed partial class EngineClientRouteTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex Constraint();

    [Fact]
    public async Task Every_route_the_client_uses_is_mapped_by_the_host_with_its_method()
    {
        await using var host = LoadHost.Build(
            [
                .. EngineApiFactory.ToArguments(EngineApiFactory.HostSettings(Database.HostConnectionString, "api")),
                "--urls=http://127.0.0.1:0",
                $"--{LoadTokens.KeyConfigurationKey}={LoadTokens.NewKeyText()}",
            ],
            requireLoadDatabase: false);

        // The routes are built when the host starts.
        await host.StartAsync(Ct);
        var mapped = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (Method: method, Template: Constraint().Replace(endpoint.RoutePattern.RawText ?? string.Empty, "{$1}"))))
            .ToHashSet();

        foreach (var (method, template) in EngineClient.Routes)
        {
            Assert.True(mapped.Contains((method.Method, template)), $"The host maps no {method} {template}; it maps {string.Join(" ; ", mapped.Select(route => route.Method + " " + route.Template).Order())}");
        }

        Assert.Equal(EngineClient.Routes.Count, EngineClient.Routes.Distinct().Count());
        await host.StopAsync(Ct);
    }
}
