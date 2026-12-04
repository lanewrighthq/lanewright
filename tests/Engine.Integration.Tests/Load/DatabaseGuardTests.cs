using Engine.LoadTests.Hosting;

namespace Engine.Integration.Tests.Load;

public sealed class DatabaseGuardTests
{
    // A value that must never appear in a message of the guard.
    private const string SecretPassword = "s3cret-value-xyz";

    [Theory]
    [InlineData("Host=127.0.0.1;Port=5432;Database=engine;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=localhost;Database=engine_test_run1_db;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=127.0.0.1;Port=5432;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=engine_load_;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=engine_load_UPPER;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=engine_load_a;Database=postgres;Username=postgres;Password=s3cret-value-xyz")]
    [InlineData("")]
    [InlineData("this is not a connection string")]
    public void A_database_outside_the_prefix_is_refused(string connectionString)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => DatabaseGuard.Require(connectionString));

        Assert.DoesNotContain("Password", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SecretPassword, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=5432;Database=engine_load_ci_1;Username=postgres")]
    [InlineData("Host=localhost;Database=engine_load_seed_full;Username=postgres")]
    [InlineData("Host=ci-db.internal;Port=5432;Database=engine_load_ci_1;Username=load;Password=x")]
    public void A_load_database_is_accepted_on_any_server_the_local_one_included(string connectionString)
    {
        DatabaseGuard.Require(connectionString);
    }

    [Fact]
    public void A_database_name_is_accepted_up_to_the_pattern_limit()
    {
        var longest = DatabaseGuard.Prefix + new string('a', DatabaseGuard.MaxSuffixLength);
        var tooLong = longest + "a";

        DatabaseGuard.Require($"Host=127.0.0.1;Port=5432;Database={longest}");
        Assert.Throws<InvalidOperationException>(() => DatabaseGuard.Require($"Host=127.0.0.1;Port=5432;Database={tooLong}"));
    }

    [Fact]
    public void A_name_with_a_final_newline_is_refused()
    {
        // "$" also matches before a final newline in .NET; the pattern ends in \z.
        Assert.Throws<InvalidOperationException>(() => DatabaseGuard.RequireName("engine_load_ci\n"));
    }

    [Theory]
    [InlineData("engine_load_seed_ci", true)]
    [InlineData("engine_load_seed_full", true)]
    [InlineData("engine_load_ci_1", false)]
    [InlineData("engine_load_full_run", false)]
    public void A_template_is_told_from_a_run_database_by_its_name(string database, bool template)
    {
        var connectionString = $"Host=127.0.0.1;Port=5432;Database={database}";

        if (template)
        {
            var failure = Assert.Throws<InvalidOperationException>(() => DatabaseGuard.RequireRunnable(connectionString));
            Assert.Contains("template", failure.Message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            DatabaseGuard.RequireRunnable(connectionString);
        }
    }

    [Fact]
    public void The_load_script_checks_the_same_name_pattern_and_template_prefix()
    {
        var script = LoadFiles.Read("env/load.ps1");

        Assert.Contains(DatabaseGuard.NamePattern, script, StringComparison.Ordinal);
        Assert.Contains(DatabaseGuard.TemplatePrefix, script, StringComparison.Ordinal);
    }
}
