using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence;

namespace Engine.Integration.Tests.Persistence;

public class DatabaseProbeTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    // G2: the test compares with the server it runs on, whatever its settings are. The reserved count is read from
    // pg_settings, not from the probe's own current_setting query.
    [Fact]
    public async Task Connection_limits_are_read()
    {
        var maxConnections = int.Parse(await ScalarAsync<string>("SHOW max_connections"), System.Globalization.CultureInfo.InvariantCulture);
        var superuserReserved = int.Parse(
            await ScalarAsync<string>("SHOW superuser_reserved_connections"), System.Globalization.CultureInfo.InvariantCulture);
        var reserved = await ScalarAsync<int>(
            "SELECT coalesce((SELECT setting::int FROM pg_settings WHERE name = 'reserved_connections'), 0)");

        var limits = await new DatabaseProbe(Db).GetConnectionLimitsAsync(Ct);

        Assert.Equal(maxConnections, limits.MaxConnections);
        Assert.Equal(superuserReserved + reserved, limits.ReservedConnections);
        Assert.Equal(maxConnections - superuserReserved - reserved, limits.Available);
    }
}
