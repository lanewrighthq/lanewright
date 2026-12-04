# Plan 5 Task 2 review (Sonnet / medium) — 263ce1e..82f97a1

**Verdict:** ready after small fixes (no blocker). Critical: 0. Important: 3.

Checked: `dotnet build BpmnEngine.slnx -warnaserror` = 0 warnings, 0 errors. I did not run the suites, `load.ps1`, docker or any database.
Spec fit: no `src/` change, no package, no schema/index/tuning change (diff stat: 47 files, all under `tests/` and `docs/`). All Task 2 parts are present except the `deploy` runner (deviation 9, judged below).

What holds (checked in code):
- Latency is `completion - due time` (OpenLoopDriver.cs:256). The generator never awaits a response; the call starts on the pacing thread (:197). The window is half-open: `(WarmUp, Total]` (:139, :179). Send lag is a p99 over all calls (:255, :125) and Validity marks a run invalid above the limit (Validity.cs:81).
- Rate and mix come from `SpecTargets.Mix` only (Workload.cs:115-134). `RouteFor` calls `RouteSequence.For` (J2). No `Random` anywhere in Workloads.
- The six verdicts compare the right numbers with the right limits (Verdicts.cs:138-160). A null value never passes (Result.cs `AtMost/AtLeast`). Exit code: invalid = 2, failed verdict = 1 (RunOrchestrator.cs:160).
- `load.ps1`: every `docker pause/stop/start` names `$ContainerName` (pinned by a test); `run` refuses templates; the disk gate still runs before the clone (:330); dropdb is by validated name only; port 5432 is refused by `Assert-Settings`.
- HostMetrics scoping: the engine meter is created by the node's `IMeterFactory` (EngineMetrics.cs:27), so `Meter.Scope` is the factory and the filter (HostMetrics.cs:49) really isolates one node. The pinning test (LoadHostTests.cs:146) has a real assert on the idle node (`Applied == 0`); without the scope check it sees 1 and fails. Limit: static meters (Npgsql, handler lag) are not scoped, so in a test process with several nodes only the engine numbers are isolated. In a real run (one process per node) this does not matter.

## Critical

None.

## Important

**I1. Nothing proves the feed gives a task to one user once, and the run hides a double claim.**
- TaskFeed.cs:94, :126 (`_handed.TryAdd`) is correct by reading. But there is no TaskFeed test (WorkloadTests.cs has only the starved case), and `409 task-claimed` / `404 task-not-found` on a completion are `Expected` (EngineClient.cs:324) — no verdict and no validity rule looks at `Expected`.
- Failure scenario: a change makes the feed hand one task twice (for example removes `_handed`, or a returned item is also listed again). Half of the double calls come back 409/404, are counted `Expected`, `failures` stays 0, and `A_small_run_is_valid_and_has_the_mix` stays green, because MiniRunTests.cs:134 checks only `Failed`.
- Fix: a TaskFeed unit test with a fake page source (same task in two lists and in both feeds: handed once); in MiniRun assert `Expected` of complete-assigned and complete-group is 0 (or below a named share); consider a `RunRules` cap on the `Expected` share.

**I2. The measured spans are not aligned, so the `rate` verdict (1 % floor) and the per-command numbers are biased.**
- RunOrchestrator.cs:311-314: the nodes' counters start at `ResetAsync`, but `state.Clock` starts after the DB snapshot and the active count (:312-314). `applied / window` (Verdicts.cs:157) is then high by the snapshot time over the window. Calls sent in the warm-up and applied after the reset also count. With a 0.3 s snapshot in a 60 s `ci` window that is +0.5 % against `RateFloor` 0.99.
- :262-263: the second DB snapshot is taken 3 s (`StatsSettle`) after the host snapshot, so rows/WAL per command (Diff with `applied`) include 3 s of writes of commands that are not in the count. In the 60 s `ci` window that is up to 5 % (equal to `MinEffect`); in a 30-minute run 0.2 %.
- Fix: start the clock right after the reset (before the DB snapshot); take the host snapshot and the DB snapshot together, or count the settle in `commands`. Task 5's 60 s gate depends on this.

**I3. The `Join-ToolArguments` fix has no test, although the report says it has one.**
- load.ps1:69-83; report section 3 lists "split arguments are joined" in LoadEnvironmentTests. The diff of LoadEnvironmentTests.cs has three new tests and none of them touches it (`grep Join-ToolArguments tests` finds only the script).
- Failure scenario: the first real run silently used profile defaults because of this exact bug; a later edit of the regex (`^--[A-Za-z][A-Za-z0-9]*$`) brings it back and no test fails. The result file keeps the settings, so it is visible afterwards, but only to a reader who looks.
- Fix: dot-source or extract the function in a test (pwsh) and assert `--Load`, `Duration=00:03:00` becomes one argument and `--urls=...` is untouched; also correct the report.

## Minor

- Validity.cs:21-22 + CheckCommand.cs:16-18: `check` on a stored invalid result adds the driver problems again (they are already in `Problems`), so "dropped" appears twice. The dedupe test (ResultTests.cs:61) uses a problem the rules never regenerate. Use `Distinct()` or do not store regenerable problems.
- OpenLoopDriver.cs:116-125: calls still running after the second drain are in `Sent` but in no outcome counter; the `Failed` doc (ActionStats.cs:21) says they are failures. `Sent != sum of outcomes` is silent. Count them as `Failed` or add a problem.
- OpenLoopDriver.cs:197 + :54-60: the real action's synchronous part (token lookup, JSON, `SendAsync` start) runs on the pacing thread, but the self-check runs a no-op. At 1000/s the real send lag p99 was 0.69 ms against the 1 ms limit; at 4000/s it may exceed it and the run becomes invalid. Not a defect against the spec text; a risk for Task 3.
- No minimum-sample rule. A ramp step of `ci` (12 s at factor 0.25) gives about 15 `cancel` calls, so its p99 is the maximum. Add a `RunRules` minimum count, or mark the verdict not measured below it.
- TaskFeed.cs:39: `_handed` keeps every task id of the run (millions in 30 minutes at 4000/s, about 100-200 MB in the generator). Probably harmless, but it is memory in the process whose lag is judged. Consider a bounded window.
- TaskFeed.cs:155: "ended" reads silently fall back to recent instances until one has ended. The result does not say how many reads were really on ended instances, so the `reads` scenario's claim ("half on ended instances") cannot be checked. Count them.
- `large-state` cannot check that the dataset was seeded with `LargeShare = 1` (deviation 9 of the report); the label says large-state while the data may not be. Keep `LargeShare` in the dataset file (Task 3).
- Magic strings: EngineClient.cs:180 `"Bearer"`, :188 `"application/json"`, RunCommand.cs:54 `"http"`/`"https"` (use the framework constants).
- DRY pairs: URL list parsing in RunCommand.cs:21,53 (`,` and `;`) and LoadHost.cs:22,103 (`;`); `ReportedSettings` StatSql.cs:32-37 and the `Invoke-Status` list load.ps1:280-282 (the script cannot share it; at least a test that compares them). `--Load:ApiUrls` is not checked with `Loopback.IsHost` (Loopback.cs:6), so a token could be sent to a non-local address.
- A ramp whose last step passes the knee gives `Dropped`/lag and so an invalid step and exit code 2 (the numbers stay in `result-step-N.json`). Fine, but say it in docs/performance/README.md.
- Q6 / rules check: SQL is constant text with `$n` parameters (StatSql.cs, StatQuery.cs); no empty catch (all catches record or return a problem); I/O is async; the handler, client and sources are disposed. No other copy of Task 1 code found (`StatQuery` replaced `DatasetReader.ScalarAsync`; `Population.TenantName` is shared).

## Deviations judged

1. Namespace `Workloads`: fine (same reason as `Populations`).
2. `OpenLoopDriver` static, optional drain, calls started on the pacer, `Highest` priority: fine; matches the plan's "started without being awaited".
3. `Skipped` outcome: sound (a full queue is neither work nor a fault). `Composite` for complete-group: acceptable, see question 1.
4. TaskFeed extras and the ended-to-recent fallback: fine, but count the fallback (Minor above).
5. EngineClient and TokenBook signatures: fine.
6. Three new `LoadProfile` members, `With`: fine (a validated copy keeps profiles immutable).
7. `RouteFor(long, LoadProfile)`: right; it must use J2's function.
8. No `RowsPerStepTests`: fine for Task 2. The controller table gives J5 to Tasks 3 and 5, not 2. Keep the verdict name `rows-per-command`, but J5 wants the number labelled as a mean in the report.
9. `deploy` has no runner and is refused with a clear message: fine; it needs a deployment client, not the open-loop plans (Task 3).
10. Result extras and `result-step-N.json`: fine.
11. `Verdict.AtMost/AtLeast`: good; a null cannot pass by accident.
12. HostMetrics scoped to the node's factory: right, and pinned (see top).
13. `SendLagLimit` in `RunInputs` and in the result: fine; `check` uses the stored limit.
14. `Join-ToolArguments`: right idea (the PowerShell split at the first colon is real), but untested (I3).
15. Shared helpers (StatQuery, QueryText, HostNumbers, InstrumentNames): good DRY.
16. `check --Load:Result`: fine.

## Open questions

1. `Composite` for complete-group: sound if the engine view keeps judging `CompleteUserTask` (it does: Verdicts.cs:144 takes the worst p99 over all command types), and the claim is a query route, not a command (TaskEndpoints.cs:32). The cost: the client verdict covers 75 % of the commands, not 100 %. Say that in the report; add a separate claim plan only if Task 3 shows the engine and client views disagree.
2. `RowsPerStepTests`: Task 3 (J5 is in Task 3's list), written before the first baseline so the number is read against it.
3. `deploy` runner: Task 3.
4. Send-lag limit: keep 1 ms (J14 binds). Do not loosen it for `indicative` runs before Task 3 has one full-rate (4000/s) run with real actions; if it fails there, the owner decides, with that measurement.
5. The 5 s stall (and the 154 ms cold-clone p99): for Task 3; I2 should be fixed first so the window of that run is exact.

## Fix re-review (Sonnet / low) — 82f97a1..3f33ae9

**Verdict:** ready. `dotnet build BpmnEngine.slnx -warnaserror` = 0 warnings, 0 errors. I did not run tests or load. No `src/` change, no package change.

- I1 closed: `Refused` is its own outcome (EngineClient.cs, ActionStats.cs), `RunRules.RefusedShareLimit = 0.001` (RunRules.cs) makes a run invalid (Validity.cs); TaskFeedTests (same task in every list and both queues is handed once) and MiniRunTests assert `Refused == 0`. They fail if `_handed` is removed.
- I2 closed: clock starts right after `ResetAsync` (RunOrchestrator.cs:331); the DB is divided by `CommandsBetween(HostsAtDbBefore, hostsAtDbAfter)` (:294). MiniRun asserts window, rate and the DB command count span.
- I3 closed: LoadEnvironmentTests runs `load.ps1 args` in pwsh and checks the joined arguments; the regex also keeps `--urls=http://...` whole. It skips when pwsh is missing.
- Minors closed: duplicate problems (`Distinct`), Sent = sum of outcomes (`Abandoned`, counted once under a lock; asserted in MiniRun), `MinVerdictSamples` named profile setting (ci/full = 100) with "insufficient" verdicts, bounded `HandedSet`, ended-read counters in the report, scope note, framework constants, shared `Addresses` plus loopback check on `Load:ApiUrls`, ReportedSettings vs script list test.
- Named settings: yes (`RefusedShareLimit`, `MinVerdictSamples`). No new magic number, no swallowed exception, no new DRY copy found.
- New issue (minor, no fix needed now): warm-up calls that finish after the reset still count in the node counters; the `rate` verdict is only tested with a tolerance. Not a blocker.
