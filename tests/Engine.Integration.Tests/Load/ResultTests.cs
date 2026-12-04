using Engine.LoadTests;
using Engine.LoadTests.Database;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Workloads;

namespace Engine.Integration.Tests.Load;

public sealed class ResultTests
{
    [Fact]
    public void A_valid_sample_passes_every_verdict()
    {
        var result = ResultSamples.Valid();

        Assert.Empty(Validity.Check(result));
        Assert.All(result.Verdicts, verdict => Assert.True(verdict.Pass, $"{verdict.Name} {verdict.Value} {verdict.Limit}"));
        Assert.Equal(6, result.Verdicts.Count);
    }

    [Fact]
    public void A_mix_outside_the_tolerance_is_invalid()
    {
        var result = ResultSamples.Valid();

        var drifted = result with { MeasuredMix = new MixShares(0.25, 0.50, 0.15, 0.10) };

        var problems = Validity.Check(drifted);
        Assert.Contains(problems, problem => problem.Contains("timer/job", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("other", StringComparison.Ordinal));
        // Within two points of the spec: no problem.
        Assert.Empty(Validity.CheckMix(new MixShares(0.26, 0.49, 0.21, 0.04)));
        // A scenario that changes the mix is exempt from this rule, and from this one only.
        var contention = ResultSamples.Valid(ScenarioCatalog.Contention) with { MeasuredMix = new MixShares(0.25, 0.50, 0.15, 0.10) };
        Assert.Empty(Validity.Check(contention));
        Assert.Single(Validity.Check(contention with { Client = [.. contention.Client.Select(action => action with { Dropped = 3 })] }));
    }

    [Fact]
    public void A_run_with_a_problem_is_invalid_for_each_rule()
    {
        var valid = ResultSamples.Valid();
        var action = valid.Client[0];

        Assert.Contains("dropped", Assert.Single(Validity.Check(valid with { Client = [action with { Dropped = 1 }] })), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("starved", Assert.Single(Validity.Check(valid with { Client = [action with { Starved = 1 }] })), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lagged", Assert.Single(Validity.Check(valid with { GeneratorSendLagP99 = TimeSpan.FromMilliseconds(5) })), StringComparison.OrdinalIgnoreCase);
        // The limit is the result's own: a test that hosts the nodes itself says so, and the file keeps it.
        Assert.Empty(Validity.Check(valid with { GeneratorSendLagP99 = TimeSpan.FromMilliseconds(5), SendLagLimit = TimeSpan.FromMilliseconds(10) }));
        Assert.Contains("stationary", Assert.Single(Validity.Check(valid with { ActiveAfter = valid.ActiveBefore * 2 })), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("missing", Assert.Single(Validity.Check(valid with { Hosts = [] })), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cancelled", Assert.Single(Validity.Check(valid with { Problems = ["The run was cancelled before its window ended."] })), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pg_stat_statements", Assert.Single(Validity.Check(valid with { Database = valid.Database with { Statements = null } })), StringComparison.Ordinal);
        // Not on a server the script did not prepare: the extension is then the operator's business (J3).
        Assert.Empty(Validity.Check(valid with
        {
            Database = valid.Database with { Statements = null },
            Environment = valid.Environment with { Server = "native" },
        }));
        // A problem the rules find again is not listed twice when a stored result is checked again.
        var dropped = valid with { Client = [action with { Dropped = 1 }] };
        var stored = dropped with { Problems = Validity.Check(dropped) };
        Assert.Single(stored.Problems);
        Assert.Single(Validity.Check(stored));
        Assert.Contains("abandoned", Assert.Single(Validity.Check(valid with { Client = [action with { Abandoned = 2 }] })), StringComparison.OrdinalIgnoreCase);
        // K108 holds for a run started without the script, and for a stored result checked again.
        Assert.Contains("fsync", Assert.Single(Validity.Check(valid with
        {
            Environment = valid.Environment with { PostgresSettings = new Dictionary<string, string>(valid.Environment.PostgresSettings) { ["fsync"] = "off" } },
        })), StringComparison.Ordinal);
        // Only a test in the tool's own process may say its server is a throw-away one; the report says the rule was skipped.
        var throwAway = valid with
        {
            Environment = valid.Environment with
            {
                Server = Validity.ThrowAwayServer,
                PostgresSettings = Validity.DurabilitySettings.ToDictionary(setting => setting, _ => "off"),
            },
        };
        Assert.Empty(Validity.Check(throwAway));
        Assert.Contains("not checked", MarkdownReport.Write(throwAway), StringComparison.Ordinal);
        Assert.Equal(3, Validity.Check(throwAway with { Environment = throwAway.Environment with { Server = "native" } }).Count);
        Assert.Contains("another database", Assert.Single(Validity.Check(valid with { Database = valid.Database with { RowsWrittenPerCommand = 0 } })), StringComparison.Ordinal);
    }

    [Fact]
    public void Refusals_of_a_claim_or_completion_are_counted_apart_and_a_run_with_more_than_the_limit_is_invalid()
    {
        var valid = ResultSamples.Valid();
        var action = valid.Client[0];
        var few = (long)(action.Sent * RunRules.RefusedShareLimit);

        Assert.Empty(Validity.Check(valid with { Client = [action with { Refused = few, Ok = action.Ok - few }] }));
        var problem = Assert.Single(Validity.Check(valid with { Client = [action with { Refused = few + 5, Ok = action.Ok - few - 5 }] }));

        Assert.Contains("handed out twice", problem, StringComparison.Ordinal);
        Assert.Contains("refused", MarkdownReport.Write(valid with { Client = [action with { Refused = 3 }] }), StringComparison.Ordinal);
    }

    [Fact]
    public void A_verdict_on_too_few_samples_is_insufficient_and_has_not_passed()
    {
        var valid = ResultSamples.Valid();
        var strict = valid with { Settings = valid.Settings.With(profile => profile.MinVerdictSamples = 100_000) };

        var verdicts = Verdicts.Spec(strict).ToDictionary(verdict => verdict.Name);

        foreach (var name in new[] { Verdicts.ClientCommandP99, Verdicts.EngineCommandP99, Verdicts.TimerDriftP99 })
        {
            Assert.True(verdicts[name].Insufficient, name);
            Assert.False(verdicts[name].Pass, name);
            Assert.Null(verdicts[name].Value);
        }

        Assert.True(verdicts[Verdicts.Rate].Pass);
        Assert.Contains("insufficient samples", MarkdownReport.Write(strict with { Verdicts = [.. verdicts.Values] }), StringComparison.Ordinal);
        Assert.Equal(1, Engine.LoadTests.Running.RunOrchestrator.ExitCodeOf(strict with { Verdicts = [.. verdicts.Values] }));
        // With the profile's own minimum the sample has enough.
        Assert.DoesNotContain(Verdicts.Spec(valid), verdict => verdict.Insufficient);
    }

    [Fact]
    public void The_report_says_what_the_client_verdict_covers_and_how_the_feed_read_ended_instances()
    {
        var report = MarkdownReport.Write(ResultSamples.Valid() with { Feed = new FeedCounters(10, 4) });

        Assert.Contains("single-command actions", report, StringComparison.Ordinal);
        Assert.Contains("about 75 % of the commands", report, StringComparison.Ordinal);
        Assert.Contains("10 asked for, 6 really of an ended instance, 4 read a recent instance", report, StringComparison.Ordinal);
    }

    [Fact]
    public void The_database_is_divided_by_the_commands_between_its_own_two_snapshots()
    {
        var valid = ResultSamples.Valid();
        var atStart = valid.Hosts[0] with { Counters = [.. valid.Hosts[0].Counters.Select(counter => counter with { Sum = counter.Sum / 10 })] };

        // The first nodes' read sits next to the first database snapshot: its commands are not the window's.
        Assert.Equal(900, Engine.LoadTests.Running.RunOrchestrator.CommandsBetween([atStart], valid.Hosts));
        Assert.Equal(0, Engine.LoadTests.Running.RunOrchestrator.CommandsBetween(valid.Hosts, [atStart]));
    }

    [Fact]
    public void A_missing_measurement_is_not_a_pass()
    {
        Assert.False(Verdict.AtMost("x", null, 1, "ms").Pass);
        Assert.False(Verdict.AtLeast("x", null, 1, "ms").Pass);
        Assert.True(Verdict.AtMost("x", 1, 1, "ms").Pass);
        Assert.False(Verdict.AtMost("x", 1.0001, 1, "ms").Pass);

        // A result without statements and without timers: what can be measured is, and the rest is "not measured".
        var valid = ResultSamples.Valid();
        var bare = valid with
        {
            Hosts = [],
            Database = valid.Database with { Statements = null },
        };
        var verdicts = Verdicts.Spec(bare).ToDictionary(verdict => verdict.Name);

        Assert.Null(verdicts[Verdicts.EngineCommandP99].Value);
        Assert.False(verdicts[Verdicts.EngineCommandP99].Pass);
        Assert.False(verdicts[Verdicts.TimerDriftP99].Pass);
        Assert.False(verdicts[Verdicts.Rate].Pass);
        Assert.NotNull(verdicts[Verdicts.RowsPerCommand].Value);
    }

    [Fact]
    public void The_spec_verdicts_fail_a_number_over_its_limit()
    {
        var valid = ResultSamples.Valid();
        var slow = valid with { Client = [valid.Client[0] with { P99 = TimeSpan.FromMilliseconds(51) }] };
        var composite = valid with { Client = [valid.Client[0] with { Class = ActionClass.Composite, P99 = TimeSpan.FromMilliseconds(500) }] };
        var failing = valid with { Client = [valid.Client[0] with { Failed = 1 }] };

        Assert.False(Verdicts.Spec(slow).Single(verdict => verdict.Name == Verdicts.ClientCommandP99).Pass);
        // A call with two requests is reported and never judged against the p99 of one command.
        Assert.Null(Verdicts.Spec(composite).Single(verdict => verdict.Name == Verdicts.ClientCommandP99).Value);
        Assert.False(Verdicts.Spec(failing).Single(verdict => verdict.Name == Verdicts.Failures).Pass);
        Assert.False(Verdicts.Spec(valid with { Window = valid.Window * 2 }).Single(verdict => verdict.Name == Verdicts.Rate).Pass);
    }

    [Fact]
    public void Table_statistics_of_partitions_are_one_table()
    {
        var delta = ResultSamples.Valid().Database;

        // 250 + 900 on the instances and 20 on the summaries: the partitions' rows count under their table (J4).
        Assert.Equal((250 + 900 + 20) / 1000.0, delta.RowsWrittenPerCommand!.Value, precision: 6);
        Assert.Equal(600_000 / 1000.0, delta.WalBytesPerCommand!.Value, precision: 6);
        Assert.Equal(800.0 / 900, delta.Tables.Single(table => table.Name == StatSql.ProcessInstanceTable).HotRatio, precision: 6);
    }

    [Fact]
    public void Statements_are_diffed_and_the_resets_and_the_tools_own_reads_are_left_out()
    {
        var before = Snapshot([new StatementRow(1, "SELECT 1 FROM job", 10, 5, 10, 0), new StatementRow(2, "DISCARD ALL", 4, 1, 0, 0)]);
        var after = Snapshot(
        [
            new StatementRow(1, "SELECT 1 FROM job", 110, 55, 110, 0),
            new StatementRow(2, "DISCARD ALL", 54, 3, 0, 0),
            new StatementRow(3, "SET SESSION AUTHORIZATION DEFAULT;", 20, 1, 0, 0),
            new StatementRow(4, StatSql.Sample, 7, 1, 7, 0),
            new StatementRow(5, "INSERT INTO x VALUES ($1)", 40, 4, 40, 4000),
        ]);

        var delta = DatabaseStats.Diff(before, after, commands: 100);

        Assert.Equal(["INSERT INTO x VALUES ($1)", "SELECT 1 FROM job"], delta.Statements!.Select(row => row.Query).Order());
        Assert.Equal((100 + 40) / 100.0, delta.StatementsPerCommand);
        Assert.Equal((50 + 20) / 100.0, delta.ResetStatementsPerCommand);
        Assert.Equal(100, delta.Statements!.Single(row => row.Query.StartsWith("SELECT", StringComparison.Ordinal)).Calls);
        Assert.Equal(0.5, delta.Statements!.Single(row => row.Query.StartsWith("SELECT", StringComparison.Ordinal)).MeanMs);
    }

    [Fact]
    public void Nothing_per_command_is_made_up_when_no_command_was_applied()
    {
        var delta = DatabaseStats.Diff(Snapshot([]), Snapshot([]), commands: 0);

        Assert.Null(delta.StatementsPerCommand);
        Assert.Null(delta.WalBytesPerCommand);
        Assert.Null(delta.RowsWrittenPerCommand);
    }

    [Fact]
    public void Result_round_trips_through_its_json()
    {
        var result = ResultSamples.Valid();

        var json = ResultFile.Serialize(result);
        var back = ResultFile.Deserialize(json);

        Assert.Equal(json, ResultFile.Serialize(back));
        Assert.Equal(RunResult.CurrentSchemaVersion, back.SchemaVersion);
        Assert.Equal(1, RunResult.CurrentSchemaVersion);
        Assert.Throws<InvalidOperationException>(() => ResultFile.Deserialize(ResultFile.Serialize(result with { SchemaVersion = 99 })));
    }

    [Fact]
    public void Report_starts_with_the_label()
    {
        var report = MarkdownReport.Write(ResultSamples.Valid());
        var reference = MarkdownReport.Write(ResultSamples.Valid(label: Labels.Reference));

        Assert.Contains("INDICATIVE", report.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("REFERENCE", reference.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("rows-per-command", report, StringComparison.Ordinal);
        // An invalid run shows its problems and no verdict table.
        var invalid = MarkdownReport.Write(ResultSamples.Valid() with { Problems = ["The run was cancelled."], Verdicts = [] });
        Assert.Contains("INVALID", invalid, StringComparison.Ordinal);
        Assert.DoesNotContain("## Verdicts", invalid, StringComparison.Ordinal);
    }

    [Fact]
    public void A_comparison_calls_only_a_difference_above_the_minimum_effect_a_change()
    {
        var earlier = ResultSamples.Valid();
        var slower = earlier with { Database = earlier.Database with { WalBytesPerCommand = earlier.Database.WalBytesPerCommand * 1.03 } };
        var much = earlier with { Database = earlier.Database with { WalBytesPerCommand = earlier.Database.WalBytesPerCommand * 1.5 } };

        var small = MarkdownReport.Write(slower, earlier);
        var large = MarkdownReport.Write(much, earlier);

        Assert.Contains("| WAL bytes per command |", small, StringComparison.Ordinal);
        Assert.Contains("no change", small.Split('\n').Single(line => line.StartsWith("| WAL bytes per command", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("higher", large.Split('\n').Single(line => line.StartsWith("| WAL bytes per command", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    private static DbSnapshot Snapshot(IReadOnlyList<StatementRow> statements) => new(
        DateTimeOffset.UnixEpoch, statements, new WalRow(0, 0, 0), new WalIoRow(0, 0, 0, 0), new CheckpointRow(0, 0, 0, 0), new DatabaseRow(0, 0, 0, 0, 0, 0), []);
}
