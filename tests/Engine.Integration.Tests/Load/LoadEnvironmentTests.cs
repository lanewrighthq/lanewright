using System.Text.RegularExpressions;

namespace Engine.Integration.Tests.Load;

/// <summary>What the environment script promises: the settings of D3, the safety rules of T10, and no secret in a file.</summary>
public sealed class LoadEnvironmentTests
{
    private static string ScriptText => LoadFiles.Read(LoadScript.ScriptPath);

    // The expected settings block of the script: "'name' = 'value'" lines inside $ServerSettings = [ordered]@{ ... }.
    private static Dictionary<string, string> ExpectedSettings =>
        Regex.Matches(Regex.Match(ScriptText, @"(?s)\$ServerSettings = \[ordered\]@\{(.*?)\n\}").Groups[1].Value, @"'([^']+)'\s*=\s*'([^']*)'")
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);

    [Theory]
    [InlineData("shared_preload_libraries", "pg_stat_statements")]
    [InlineData("pg_stat_statements.max", "5000")]
    [InlineData("pg_stat_statements.track", "top")]
    [InlineData("track_io_timing", "on")]
    [InlineData("track_wal_io_timing", "on")]
    [InlineData("max_connections", "200")]
    [InlineData("shared_buffers", "4GB")]
    [InlineData("effective_cache_size", "12GB")]
    [InlineData("max_wal_size", "16GB")]
    [InlineData("min_wal_size", "2GB")]
    [InlineData("fsync", "on")]
    [InlineData("synchronous_commit", "on")]
    [InlineData("full_page_writes", "on")]
    public void The_script_checks_the_server_settings_of_the_plan(string name, string value)
    {
        Assert.Equal(value, ExpectedSettings[name]);
    }

    [Fact]
    public void The_settings_are_checked_before_a_seed_a_clone_a_node_and_a_run_and_never_changed()
    {
        var script = ScriptText;

        foreach (var verb in new[] { "Seed", "Clone", "Host", "Run" })
        {
            Assert.Matches($@"(?s)function Invoke-{verb}\b.*?Assert-ServerSettings", script);
        }

        Assert.DoesNotMatch(@"(?i)ALTER SYSTEM|pg_reload_conf|Restart-Service|Stop-Service|pg_ctl", script);
    }

    [Fact]
    public void The_server_is_reached_on_loopback_from_one_named_host_and_port()
    {
        var script = ScriptText;

        Assert.Equal(1, Regex.Count(script, @"(?m)^\$PgHost\s*="));
        Assert.Equal(1, Regex.Count(script, @"(?m)^\$PgPort\s*="));
        Assert.Matches(@"(?m)^\$PgHost\s*=\s*'127\.0\.0\.1'", script);
        // Every client program gets the same connection arguments.
        Assert.All(Regex.Matches(script, @"& \$(Psql|CreateDb|DropDb) [^\r\n]*"), call => Assert.Contains("@PgConnection", call.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void The_script_runs_no_docker_and_checks_the_name_before_it_reaches_a_load_database()
    {
        var script = ScriptText;

        Assert.DoesNotMatch(@"(?m)^[^#\r\n]*\bdocker\b", script);

        // Every verb that names a database checks the name before its first call that reaches the server or the tool with it.
        foreach (var verb in new[] { "CreateDb", "DropDb", "Clone", "Seed", "Host", "Run", "Psql" })
        {
            var function = Regex.Match(script, $@"(?s)function Invoke-{verb}\b.*?\n\}}").Value;
            var check = function.IndexOf("Assert-LoadName", StringComparison.Ordinal);
            var reach = Regex.Match(function, @"& \$(CreateDb|DropDb|Psql)\b|Invoke-Sql |Invoke-Tool |Remove-LoadDatabase |Test-Database |Set-AllowConnections ");
            Assert.True(check >= 0, $"Invoke-{verb} does not check the database name.");
            Assert.True(reach.Success && check < reach.Index, $"Invoke-{verb} reaches the server before it checks the name.");
        }
    }

    [Fact]
    public void A_node_reads_the_hosts_appsettings_and_writes_a_log_file_of_its_own()
    {
        // From the repository root the host found no appsettings.json and logged every request at Information (Task 3 probe).
        Assert.Matches(@"(?s)function Invoke-Host.*?--contentRoot=\$ToolOutputDirectory.*?--LogFile:Path=.*?node-\$port", ScriptText);
    }

    [Fact]
    public void The_outage_scenario_is_refused_on_the_local_server()
    {
        var script = ScriptText;

        Assert.Matches(@"'outage'\s*\{\s*throw \$OutageRefusal\s*\}", script);
        Assert.Matches(@"(?s)function Invoke-Run.*?'outage'\) \{ throw \$OutageRefusal \}", script);
    }

    [Fact]
    public void The_script_names_the_server_kind_the_validity_rule_knows()
    {
        Assert.Matches($@"(?m)^\$ServerKind\s*=\s*'{Regex.Escape(Engine.LoadTests.Results.Validity.PreparedServer)}'", ScriptText);
    }

    [Fact]
    public void The_script_names_no_container_or_service_of_the_owners()
    {
        var script = ScriptText;

        foreach (var foreign in new[] { "signoz", "clickhouse", "zookeeper", "wiremock" })
        {
            Assert.DoesNotContain(foreign, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Arguments_that_powershell_splits_are_joined_again()
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunAsync("args", "--Load:Duration=00:03:00", "--urls=http://127.0.0.1:5080", "--Load:Topology=a, b", "--Load:Handler:Mode=Slow");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            ["--Load:Duration=00:03:00", "--urls=http://127.0.0.1:5080", "--Load:Topology=a, b", "--Load:Handler:Mode=Slow"],
            run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task A_run_the_script_refuses_ends_with_exit_code_2_and_not_the_failed_verdicts_1()
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        // Refused on the name, before the server is asked anything.
        var run = await LoadScript.RunAsync("run", "baseline", "postgres");

        Assert.Equal(Engine.LoadTests.LoadProgram.Refused, run.ExitCode);
        Assert.Equal(Engine.LoadTests.LoadProgram.Refused, (await LoadScript.RunAsync("run", "outage", "engine_load_run_ci1")).ExitCode);
    }

    [Fact]
    public void The_settings_the_script_shows_and_the_ones_a_result_records_are_the_same_list()
    {
        var statusOnly = Regex.Match(ScriptText, @"(?m)^\$StatusOnlySettings = @\((.*)\)").Groups[1].Value;

        var names = Regex.Matches(statusOnly, @"'([^']+)'").Select(match => match.Groups[1].Value).Concat(ExpectedSettings.Keys);

        Assert.Matches(@"(?s)function Invoke-Status.*?foreach \(\$setting in @\(\$StatusOnlySettings\) \+ @\(\$ServerSettings\.Keys\)\)", ScriptText);

        Assert.Equal(Engine.LoadTests.Database.StatSql.ReportedSettings.Order(), names.Order());
    }

    [Fact]
    public void A_run_is_refused_on_a_template_and_the_two_node_ports_are_named_settings()
    {
        var script = ScriptText;

        Assert.Matches(@"(?s)function Invoke-Run.*?StartsWith\(\$TemplatePrefix", script);
        Assert.Equal(1, Regex.Count(script, @"\$HostWorkerPort\s*=\s*\d+"));
        Assert.Equal(1, Regex.Count(script, @"\$HostApiPort\s*=\s*\d+"));
    }

    [Fact]
    public void The_script_keeps_the_disk_budget_in_one_named_setting_and_checks_it_before_seeding_and_cloning()
    {
        var script = ScriptText;

        Assert.Equal(1, Regex.Count(script, @"DiskBudgetGb\s*=\s*\d+"));
        Assert.Contains("budget check", script, StringComparison.Ordinal);
        Assert.Matches(@"(?s)function Invoke-Clone.*?Assert-DiskBudget", script);
        Assert.Matches(@"(?s)function Invoke-Seed.*?Assert-DiskBudget", script);
    }

    [Fact]
    public void The_script_never_prints_the_password_the_key_or_a_connection_string()
    {
        var printing = Regex.Matches(ScriptText, @"(Write-Host|Write-Output|Write-Information|Write-Warning|Write-Error|throw)[^\r\n]*");

        Assert.All(printing, line => Assert.DoesNotMatch(@"(?i)password|signingkey|connectionstring|\$conn", line.Value));
    }
}
