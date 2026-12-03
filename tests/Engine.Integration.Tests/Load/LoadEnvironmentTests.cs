using System.Text.RegularExpressions;

namespace Engine.Integration.Tests.Load;

/// <summary>What the environment files promise: the settings of D3, the safety rules of T6, and no secret in a file.</summary>
public sealed class LoadEnvironmentTests
{
    private const string Compose = "env/docker-compose.yml";
    private const string Script = "env/load.ps1";

    private static readonly string[] PowerShellNames = ["pwsh", "pwsh.exe"];

    private static string ComposeText => LoadFiles.Read(Compose);

    private static string ScriptText => LoadFiles.Read(Script);

    [Theory]
    [InlineData("shared_preload_libraries=pg_stat_statements")]
    [InlineData("pg_stat_statements.max=5000")]
    [InlineData("pg_stat_statements.track=top")]
    [InlineData("track_io_timing=on")]
    [InlineData("track_wal_io_timing=on")]
    [InlineData("max_connections=200")]
    [InlineData("shared_buffers=4GB")]
    [InlineData("effective_cache_size=12GB")]
    [InlineData("max_wal_size=16GB")]
    [InlineData("min_wal_size=2GB")]
    [InlineData("fsync=on")]
    [InlineData("synchronous_commit=on")]
    [InlineData("full_page_writes=on")]
    public void The_compose_file_carries_the_server_settings_of_the_plan(string setting)
    {
        Assert.Contains(setting, ComposeText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fsync=off")]
    [InlineData("synchronous_commit=off")]
    [InlineData("full_page_writes=off")]
    public void A_measured_server_never_turns_durability_off(string setting)
    {
        Assert.DoesNotContain(setting, ComposeText, StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_is_reachable_on_loopback_only_and_never_on_the_shared_port()
    {
        // The one port mapping of the file: "<host address>:<host port>:5432".
        var mapping = Assert.Single(ComposeText.Split('\n'), line => line.Contains(":5432\"", StringComparison.Ordinal)).Trim();

        Assert.StartsWith("- \"127.0.0.1:", mapping, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1:5432", mapping, StringComparison.Ordinal);
    }

    [Fact]
    public void Everything_the_environment_creates_has_the_bpmn_load_prefix_and_the_volume_sits_where_postgres_18_keeps_its_data()
    {
        var compose = ComposeText;

        Assert.Contains("container_name: bpmn-load-", compose, StringComparison.Ordinal);
        Assert.Contains("name: bpmn-load-", compose, StringComparison.Ordinal);
        Assert.Contains("pgdata:/var/lib/postgresql", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("/var/lib/postgresql/data", compose, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"POSTGRES_PASSWORD:[ 	]+[^$ 	]", compose);
    }

    [Fact]
    public void The_script_names_no_container_of_the_owners_and_no_destructive_docker_verb_outside_its_own_project()
    {
        var script = ScriptText;

        foreach (var foreign in new[] { "signoz", "clickhouse", "zookeeper", "wiremock", "docker system prune", "docker volume prune", "docker rm -f $(" })
        {
            Assert.DoesNotContain(foreign, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Every_docker_verb_that_stops_or_changes_a_container_names_the_load_container()
    {
        var verbs = Regex.Matches(ScriptText, @"docker (pause|unpause|stop|start|kill|rm)\b[^\r\n]*");

        Assert.NotEmpty(verbs);
        Assert.All(verbs, verb => Assert.Contains("$ContainerName", verb.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void The_outage_is_bounded_and_the_server_is_put_back_in_a_finally_block()
    {
        var script = ScriptText;

        Assert.Equal(1, Regex.Count(script, @"\$OutageMaxSeconds\s*=\s*\d+"));
        Assert.Matches(@"(?s)function Invoke-Outage.*?finally\s*\{.*?docker unpause \$ContainerName.*?docker start \$ContainerName", script);
    }

    [Fact]
    public async Task Arguments_that_powershell_splits_reach_the_tool_in_one_piece()
    {
        var pwsh = PowerShellNames.FirstOrDefault(name =>
            (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator).Any(folder => File.Exists(Path.Combine(folder, name))));
        Assert.SkipWhen(pwsh is null, "PowerShell 7 is not installed: the script needs it as well.");
        var start = new System.Diagnostics.ProcessStartInfo(pwsh!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-File", LoadFiles.PathOf(Script), "args", "--Load:Duration=00:03:00", "--urls=http://127.0.0.1:5080", "--Load:Topology=a, b", "--Load:Handler:Mode=Slow" },
        };

        using var process = System.Diagnostics.Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, process.ExitCode);
        Assert.Equal(
            ["--Load:Duration=00:03:00", "--urls=http://127.0.0.1:5080", "--Load:Topology=a, b", "--Load:Handler:Mode=Slow"],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void The_settings_the_script_shows_and_the_ones_a_result_records_are_the_same_list()
    {
        var shown = Regex.Match(ScriptText, @"(?s)function Invoke-Status.*?foreach \(\$setting in(.*?)\) \{").Groups[1].Value;

        var names = Regex.Matches(shown, @"'([^']+)'").Select(match => match.Groups[1].Value);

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
