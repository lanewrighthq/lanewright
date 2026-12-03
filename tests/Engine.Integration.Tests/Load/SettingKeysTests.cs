using Engine.Api.Auth;
using Engine.Host;
using Engine.LoadTests.Hosting;
using Engine.Runtime.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Integration.Tests.Load;

/// <summary>The keys the tool types for the engine host reach the real options: a rename in the engine breaks these, not a run.</summary>
public sealed class SettingKeysTests
{
    private const string FakeConnection = "Host=127.0.0.1;Port=55432;Database=engine_load_keys";
    private const int PoolSize = 7;

    [Fact]
    public async Task Every_key_binds_to_the_option_it_names()
    {
        await using var host = LoadHost.Build(
            [
                SettingKeys.Argument(SettingKeys.ConnectionString, FakeConnection),
                SettingKeys.Argument(SettingKeys.MaxPoolSize, PoolSize.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                SettingKeys.Argument(SettingKeys.RolesKey, SettingKeys.WorkerRole),
                SettingKeys.Argument(SettingKeys.Urls, "http://127.0.0.1:0"),
                SettingKeys.Argument(SettingKeys.LogFilePath, string.Empty),
                SettingKeys.Argument(SettingKeys.OtlpEndpoint, string.Empty),
                $"--{LoadTokens.KeyConfigurationKey}={LoadTokens.NewKeyText()}",
            ]);

        var engine = host.Services.GetRequiredService<IOptions<EngineOptions>>().Value;
        Assert.Equal(FakeConnection, engine.ConnectionString);
        Assert.Equal(PoolSize, engine.MaxPoolSize);
        Assert.Equal(HostRoles.Worker, host.Services.GetRequiredService<IOptions<EngineHostOptions>>().Value.ParseRoles());
        var auth = host.Services.GetRequiredService<IOptions<AuthOptions>>().Value;
        Assert.Equal(LoadTokens.Issuer, auth.Authority);
        Assert.Equal(LoadTokens.Audience, auth.Audience);
    }

    [Fact]
    public void Keys_are_the_section_and_the_option_name()
    {
        Assert.Equal("Engine:ConnectionString", SettingKeys.ConnectionString);
        Assert.Equal("Engine:MaxPoolSize", SettingKeys.MaxPoolSize);
        Assert.Equal("Host:Roles", SettingKeys.RolesKey);
        Assert.Equal("Auth:Authority", SettingKeys.AuthAuthority);
        Assert.Equal("LogFile:Path", SettingKeys.LogFilePath);
        Assert.Equal("Telemetry:OtlpEndpoint", SettingKeys.OtlpEndpoint);
        Assert.Equal("worker", SettingKeys.WorkerRole);
    }
}
