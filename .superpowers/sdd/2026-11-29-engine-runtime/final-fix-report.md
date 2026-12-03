# Plan 2 final fix wave: report

**Status:** DONE_WITH_CONCERNS

**Commits** (on top of `17150d2`):

| Commit | Message | Theme |
|---|---|---|
| `a4d7696` | fix(runtime): separate timer lane | 1 (P17 / I1) |
| `a566d68` | fix(runtime): keep persistence details out of runtime | 2 (I2) |
| `1dac33c` | fix(core): one ext: check per element, none on unsupported elements | 3 (I4, D1) |
| `7c0a4a4` | refactor: single-source duplicated logic (final review DRY pass) | 4 (I3, D2–D15, M1–M3, M6) |
| `e758993` | fix(runtime): shutdown lease release, cancellation outcome, keyed request fingerprint | 5 (M4, M8, M10, M14, Task 6 M4) |

**Final verification:**
- `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx`: Engine.Core.Tests 915/915, Engine.Integration.Tests 389/389.
- The integration suite was green on 3 runs in a row: 389/389 each, 12–13 s each.

---

## Theme 1: separate timer lane (`a4d7696`)

**What changed**
- **`JobStore`** has a `JobLane` (`Any`, `Timers`, `Services`) and a lane overload of `AcquireAsync`.
  - Each lane's SQL is a constant built from one template.
  - The lane filters are written exactly as the predicates of their partial indexes (`kind <> 'Service'` and `kind = 'Service'`), so the planner uses them.
  - "Now" is `$1` in every statement.
  - `GetOldestDueAsync` takes the `LEAST` of the two lanes' minima, each through its own index.
- **Migration `0002_job_lanes.sql`** drops `job_due` and creates `job_due_service` and `job_due_timer`, both partial on `(due_at)`.
- **`JobExecutor.RunAsync`** runs two lanes at once, each with its own `SemaphoreSlim`, `FailureBackoff` and poll wait.
  - Timers and timer starts get `TimerConcurrency` slots (default 4, validated ≥ 1); services get `MaxConcurrency`.
  - A lane that faults cancels the other, so the service hosting them restarts both together.
  - `RunOnceAsync` (the test entry) still acquires every kind.
- **`MigratorTests`** count the embedded scripts instead of assuming one.

**Tests**
- `Timers_fire_while_every_service_slot_is_held`: both service slots are held by hanging handlers, with two more service jobs queued. A due timer still completes, within 2 s at a 200 ms poll interval.
- `The_production_loop_keeps_its_bound_and_stops_past_stuck_handlers`: this is the bound test Task 7 N1 asked for; the triage said "write it with I1". The peak is 2, and shutdown ends the loop although the handlers ignore their token.
- `Failed_acquisitions_wait_longer_each_time`: both lanes now back off, so the test waits until both reach 16 s and checks the two interleaved series. My first version checked the first 12 waits, which was order-sensitive under load and failed once in a full run.

**RED:** `HEAD`'s `JobExecutor.cs` against the new store failed `Timers_fire_while_every_service_slot_is_held` at its 10 s guard. The bound test passed on both, so it pins existing behaviour.

**GREEN:** build 0/0; Core 914, Integration 380.

## Theme 2: no persistence details in runtime (`a566d68`)

**What changed**
- **Start insert:** `ON CONFLICT (tenant_id, id) DO NOTHING`. A second start of an instance id now affects 0 rows, which `CommitCommands.Outcome` already answers as `Conflict`.
- **`CommandProcessor`:** the `PostgresException` catch, the `process_instance_pkey` constant and `using Npgsql` are gone.
  - Its `Conflict` arm returns `Duplicate` when the idempotency key was applied, and otherwise throws `InstanceAlreadyStarted`, with no inner exception.
- **`PartitionMaintenance.DropExpiredAsync`** translates 55P03 into `BlockedPartitionsException`, whose doc now covers drops. `EngineMaintenance` catches that type.
- **New `Persistence/DatabaseProbe`** is registered in DI. `DatabaseHealthCheck` uses it instead of an `NpgsqlDataSource`.
- Runtime now references Npgsql only in `Hosting/EngineServiceCollectionExtensions.cs`.

**Tests**
- New `LayeringTests.Runtime_uses_no_Npgsql_type_outside_the_host_wiring`, a source scan for `using Npgsql`, `PostgresException` and `_pkey`.
- Changed:
  - `Second_insert_of_the_same_instance_is_a_conflict` uses a fresh run with the same id, because a resubmitted commit is the case P10 excludes;
  - `A_second_start_of_the_same_instance_is_InstanceAlreadyStarted` asserts a null inner exception;
  - `Drop_gives_up_when_the_table_is_locked` expects `BlockedPartitionsException` with a 55P03 inner exception.

**RED:** all 4 failed. **GREEN:** Integration 381.

## Theme 3: Core `ext:` check once (`1dac33c`)

**What changed**
- In `ProcessReader.ReadScopeElement`, the `switch` now picks an `Action? read`.
- For a supported element it then calls `CheckDefaultFlow`, then `CheckExtensionAttributes`, then `read()`, so the error order is unchanged.
- An unsupported element gets only `UnsupportedElement`. This closes the Task 1 minor of an `InvalidDefaultFlow` on unsupported elements.

**Tests**
- New `An_unsupported_element_with_a_default_flow_is_reported_only_as_unsupported`, which was RED with `InvalidDefaultFlow`.
- New `A_known_element_reports_its_default_flow_then_its_ext_attributes_then_its_own_errors`, which pins the order. It passed before the change and still passes.
- Removed the `inclusiveGateway` case from `A_default_flow_outside_an_exclusive_gateway_is_rejected`: that case pinned the behaviour this commit removes.

**GREEN:** Core 915, Integration 381.

## Theme 4: DRY pass (`7c0a4a4`)

**What changed, by finding**

- **I3 / D2:** `HistoryPayload.WriteEvent` returns `bool` (`false` in `default`); `Write` counts the events written and returns `null` for 0; `IsEvent` is deleted.
- **M3 / D6:** Core has a public `InstanceState.AwaitsJob(Guid)` and an internal `IndexOfJobWaiter`. `JobCommandHandler` and `JobExecutor` both use them.
- **M2 / D5:** the new internal `CommandShape.VariablesOf(command)` returns `CommandVariables(Variables, FromHandler)` for the four commands that bring variables. It drives:
  - the before-run check of a caller's variables (start, `CompleteUserTask`, `SetVariables`);
  - the after-run check of handler variables (`CompleteJob`);
  - the size rule.
- **M1 / D4:** `CommandRequest.ConsumedJobId` is removed. `CommandShape.ConsumedJobOf(command)` derives the job from `CompleteJob`, `FailJob` or `FireTimer`. A `ConsumedJobLease` on a command that consumes no job is an `ArgumentException`.
- **D7:**
  - one `EngineMetrics.TrackAsync` wraps a command in its telemetry, and is used by `ExecuteAsync`, `StartAsync` and `TimerStartRunner`;
  - one private `CommandProcessor.CommitAsync` commits, counts incidents and maps `CommitOutcome` to a result, for both the start and the command path.
- **D8:**
  - `AcquiredJob` carries `LockedBy` (read through `RETURNING j.locked_by`) and a `Lease` property;
  - one `JobStore.LeasedJob` fence fragment serves `RescheduleAsync` and the leased consumed-job delete, which now sits next to `DeleteJobSql` as `EffectBatchWriter.DeleteLeasedJob`;
  - `RescheduleAsync(job, dueAt, consumeRetry)` takes its lease from the job.
- **D9:** one `OutboxStore.InsertSql`; the set-aside insert appends `RETURNING id`.
- **D10:** one `InstanceColumns` fragment serves the three loads.
- **D11 / M6:**
  - every options class has `internal Validated()`: `CommandProcessorOptions`, `JobExecutorOptions`, `OutboxOptions`, `MaintenanceOptions` and `HealthOptions`;
  - the constructors call it;
  - `OptionChecks.AddValidatedOptions<T>` registers an `IValidateOptions<T>` that runs it, plus `ValidateOnStart()`, so a bad value stops the host;
  - `AddEngineRuntime` registers the four runtime option classes this way; `AddEngineChecks` registers `HealthOptions`.
- **D12:**
  - `HealthProbe.RunAsync` is the one try/catch shape of the four health checks;
  - `Pg.GetStringOrNull` and `Pg.GetGuidOrNull` replace the nine `IsDBNullAsync ? null : …` reads;
  - `PartitionsOfAsync` reads through Dapper.
- **D13:** `PartitionMaintenance.BeginLockedAsync` returns a `LockedSession`, the one place for the advisory lock plus `lock_timeout` preamble.
- **D14:**
  - `Pg.QueryAsync`, `Pg.QuerySingleOrDefaultAsync` and `Pg.ExecuteAsync` are the only Dapper calls in Persistence;
  - calling them runs `Pg`'s static constructor, so the per-class `static X() => Pg.EnsureDapper()` lines are gone;
  - `EnsureDapper` stays for tests that use Dapper directly.
- **D15:** `RuntimeHarness.StartManyAsync` replaces the two copies, and `T0` comes from `RuntimeHarness.StartTime` (including `CoreRun`).

**Tests**
- New guards:
  - `LayeringTests.Persistence_calls_Dapper_only_through_Pg`, mutation-checked: a direct `connection.ExecuteAsync` turns it red;
  - `A_job_command_consumes_its_job_without_being_told_and_a_lease_needs_a_job` (M1);
  - `A_host_with_bad_command_options_does_not_start` (M6).
- Changed: `An_api_host_with_too_few_months_ahead_does_not_start` now expects `OptionsValidationException`, raised at host start-up before any service is built. `JobStoreTests` use the job's own lease.
- These are behaviour-preserving refactors, so the existing suite is the main evidence; every step kept it green.

**GREEN:** build 0/0; Core 915, Integration 384.

## Theme 5: behaviour minors (`e758993`)

**What changed**
- **M4: shutdown gives leases back.**
  - New `JobStore.ReleaseAsync(job, now)`: `UPDATE job SET locked_until = now WHERE <leased job>`, fenced by its own lease. No attempt is counted, and `locked_by` stays as the last holder.
  - `RunJobAsync` releases on shutdown cancellation, with `CancellationToken.None`. That covers handlers cancelled by shutdown and jobs a lane started into a cancelled token.
  - `RunOnceAsync` also releases the jobs `Parallel.ForEachAsync` never started.
  - A failed release is logged (`JobRescheduleFailed`), and the job waits for its lease.
- **M8:** `CommandTelemetry` records an `OperationCanceledException` as outcome **`cancelled`**, with no `Error` activity status.
- **M10: request fingerprint.**
  - Migration `0003_idempotency_fingerprint.sql` adds a nullable `bytea` column, `idempotency_key.fingerprint`.
  - The fingerprint is the SHA-256 of the command type plus the target kind and id. For a start it is the process key.
  - `InstanceCommit.IdempotencyFingerprint` is stored with the key.
  - `IInstanceStore.FindAppliedKeyAsync` returns `AppliedKey(InstanceId, Fingerprint)`.
  - `CommandProcessor.AppliedKeyAsync` throws `EngineException(InvalidInput)` when a stored fingerprint differs. A key stored without one, before this migration, is taken at its word.
  - The variables are left out of the fingerprint, because a retry may rebuild them.
  - The second half of M10: if the key row vanished between the rollback and the lookup, the result is now `TooManyConflicts` instead of a `Duplicate` that names an instance which was never stored.
- **M14:** `Short_leases_and_stalling_handlers…` asserts what is certain: exactly one `JobHandlerAbandoned` per stalling job (20). The lease-loss log assertion, which depended on timing, is gone; the fence stays pinned by Task 7's deterministic late-completion and late-failure tests.
- **Task 6 M4:** new `A_conflict_retry_keeps_the_commands_variables`.
  - A completion with variables runs into a conflict and is retried; its variables land once, at version 3.
  - The caller's `JsonObject` is unchanged afterwards.
  - The consistency checker passes.

**Tests**
- New:
  - `Shutdown_gives_the_lease_back`, which replaced `Shutdown_leaves_the_job_alone`;
  - `Shutdown_gives_back_the_jobs_it_never_started`;
  - `The_production_loop_gives_its_leases_back_on_shutdown`;
  - `A_cancelled_command_is_counted_as_cancelled`;
  - `A_key_reused_for_another_request_is_InvalidInput`, covering another task, another command on the same instance, and a start;
  - the conflict-retry test above.
- **RED:** 5 of the 7 failed, the two exceptions being the race test and the conflict retry, which pin existing behaviour.
- **One hang while writing the tests:** `Shutdown_gives_back_the_jobs_it_never_started` hung.
  - Tracing showed the executor correct: every lease was released and `RunOnceAsync` returned.
  - The hang was **my test**: the second executor still had the handler that waits on its token, and on the fake clock that token never times out. The fix is to reset `Behavior` before the second run, with a `WaitAsync(30 s)` guard.
  - The trace code was removed, and the committed files contain none.

**GREEN:** build 0/0; Core 915, Integration 389; integration ×3 green.

---

## Finding → commit

| ID | Resolution |
|---|---|
| I1 | `a4d7696` (P17) |
| I2 | `a566d68` |
| I3 | `7c0a4a4` |
| I4 | `1dac33c` |
| M1 | `7c0a4a4` |
| M2 | `7c0a4a4` |
| M3 | `7c0a4a4` (Core `InstanceState.AwaitsJob`) |
| M4 | `e758993` |
| M5 | deferred: the review places the `engine.jobs.abandoned` metric before the load test (Plan 5 recommendation 9) |
| M6 | `7c0a4a4` (D11) |
| M7 | deferred: the triage (Task 12 M3) says "before Plan 5", where dashboards are built on the gauges |
| M8 | `e758993` (`cancelled` outcome). Its second half, refusals in `ProcessEngine.StartAsync` before any telemetry scope, is deferred: triage Task 12 M1, "Can wait: Plan 3's API can count its own rejections" |
| M9 | deferred: defense in depth, which the review assigns to Plan 3's edge checks (recommendation 7) |
| M10 | `e758993` (fingerprint; a vanished key gives `TooManyConflicts`). This replaces the prefix-in-key proposal |
| M11 | deferred: the review calls it "Plan 5 material" |
| M12 | deferred: Plan 5 recommendation 9 (crash loops) |
| M13 | deferred: "before a second consumer appears", which is Plan 3's scope |
| M14 | `e758993` (deterministic abandonment count). The 30 s bounds and the pool sizes stay as they are, to watch on CI |
| M15 | deferred: triage Task 7 N2, "Can wait; harmless" |
| D1 | `1dac33c` |
| D2 | `7c0a4a4` |
| D3 | `a566d68` |
| D4–D14 | `7c0a4a4` |
| D15 | `7c0a4a4`: `T0` and `StartManyAsync`. The per-file `Ct` and the two `ScalarAsync` copies are kept, because they serve different bases (`DatabaseTest` and `RuntimeHarness`) |

**Triage lines**

| Line | Resolution |
|---|---|
| Task 1: `ext:` in 12 branches; `default=` on an unsupported element | `1dac33c` |
| Task 3: tests of a shared load, of the unlock-failure path and of the `DOCKER_CONTEXT` skip | deferred: "Can wait" |
| Task 4: M1, M3 and M4 | deferred: "Can wait" |
| Task 4: M2, instance id reuse | deferred, with its Plan 3 constraint: never accept a client-chosen instance id |
| Task 5: M5, list-order case | deferred: "Can wait" |
| Task 6: concern 2 / M1, repeated straight-through start | deferred: accepted limitation; I2's fix does not change it |
| Task 6: M4 conflict-retry test with variables | `e758993` |
| Task 7: N1 bound test | `a4d7696` |
| Task 7: N2 / M15 | deferred |
| Task 7: N3, real-time wait in a test | deferred: style |
| Task 10: M2, savepoints in the fallback | deferred: accepted; Plan 5 should run the fallback once under load |
| Task 12: M1 | deferred (see M8) |
| Task 12: M2 | `e758993` |
| Task 12: M3 | deferred (see M7) |

## Concerns

1. **Two migrations were added**: `0002` (job lane indexes) and `0003` (key fingerprint).
   - **Rolling deploys (P5):** an older node still works against both. It inserts keys without a fingerprint (NULL, taken at its word), and its unfiltered acquisition still runs, only without its old index.
   - **Tests and tools:** `JobLane.Any`, used by `RunOnceAsync` and the tests, has no index of its own any more and may scan the table.
2. **The fingerprint covers command and target, not variables.** The same command to the same target with the same key but other variables is still a `Duplicate`. This is deliberate, because a client's retry may rebuild its body, but Plan 3 should document it.
3. **A shutdown release can overlap an abandoned handler.** The released job may run on another worker while the stopping worker's abandoned handler is still running. That is the same overlap lease expiry already allows, so handlers must keep using the job id as their idempotency key.
4. **Docker Desktop failed in the environment mid-wave.**
   - While I was diagnosing the test hang above, its VM filesystem turned read-only: containers failed with "read-only file system".
   - It was not a full disk (Docker used about 1 GB; the host had 7 GB free).
   - **I quit Docker Desktop and started it again;** only the test suite's own Ryuk container was running. Every result in this report is from after that restart.
   - The exited test containers left by the killed runs are still on the machine: `docker container prune` removes them.

## Disputed findings

None.

## P19 round

Commit: `b7ccea1` fix(runtime): keep leases of running handlers at shutdown.

### What changed

- **N1, the lease is kept while a handler still runs:**
  - The new option `JobExecutorOptions.ShutdownGrace` defaults to 2 s. It is validated to be ≥ 0 and shorter than `HandlerTimeout`.
  - On shutdown, `RunHandlerAsync` waits up to the grace for the handler task, on the executor's `TimeProvider`, and records in a per-job `HandlerWatch` whether the handler is still running.
  - `RunJobAsync` releases the lease unless the watch says the handler still runs. Released:
    - jobs that never started (unchanged);
    - timers and timer starts;
    - service jobs whose handler is not running (shutdown during load or commit);
    - service jobs whose handler ended within the grace.
  - A handler still running past the grace keeps its lease, as before M4, and is logged as `JobHandlerAbandoned`.
  - This supersedes concern 3 above: a shutdown no longer gives a running handler's job to another worker.
- **N2:** migration `0002` now creates both lane indexes first and drops `job_due` last. It has not run anywhere yet.
- **N3:** the stall in M14's race test went from 1.3 s to 1.8 s. That test sets `ShutdownGrace` to 500 ms, because its handler timeout is 1 s.
- **N4:** `Every_option_is_checked` gained three cases: `TimerConcurrency`, a negative `ShutdownGrace`, and a `ShutdownGrace` equal to the handler timeout. The assertion matches the option name, which is the case label's first word.
- **Nit:** the comment at `PartitionMaintenance.cs:153` now says that nothing was dropped.
- `RuntimeHarness.NewExecutor` copies `ShutdownGrace` too.

### TDD evidence

RED: the new test, with the option added but no behaviour behind it.

```
dotnet test tests/Engine.Integration.Tests --no-build --filter "FullyQualifiedName~JobExecutorTests.Shutdown_keeps|FullyQualifiedName~JobExecutorTests.Every_option_is_checked"
[FAIL] Shutdown_keeps_the_lease_of_a_handler_still_running_past_the_grace
  Expected: Tuple (3, 0, "<worker>", 2026-01-01T00:01:00+00:00)
  Actual:   Tuple (3, 0, "<worker>", 2026-01-01T00:00:00+00:00)    <- lease released under a running handler
[FAIL] Every_option_is_checked(option: "ShutdownGrace too long")  No exception was thrown
[FAIL] Every_option_is_checked(option: "ShutdownGrace negative")  No exception was thrown
Failed!  - Failed: 3, Passed: 7, Total: 10
```

The `TimerConcurrency` case passed at once, because the rule was already in place; that case only pins it (N4).

GREEN:

```
dotnet test tests/Engine.Integration.Tests --no-build --filter "...JobExecutorTests|...JobRaceTests|...MigratorTests"
Passed!  - Failed: 0, Passed: 57, Total: 57
```

`Shutdown_gives_the_lease_back`, `Shutdown_gives_back_the_jobs_it_never_started` and `The_production_loop_gives_its_leases_back_on_shutdown` still pass. Their handlers stop as soon as they are cancelled, so they end within the grace.

### Verification

- `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx`: Core 915/915, Integration 393/393. That is 4 tests more than before: the shutdown test and the three option cases.
- Second integration run: 393/393.
- Disk had 15 GB free afterwards. Docker was not pruned.

### Concerns

- The grace is measured on the executor's `TimeProvider`, as the handler timeout is. With the defaults, a stopping host can wait up to 2 s per lane for its handlers, which is within the default 30 s host shutdown timeout.
- A handler that ignores its token still keeps its lease until the lease expires, up to 60 s. Its job is late after a deploy, but it never runs twice at the same time.
- No analyzer rule was turned off.
