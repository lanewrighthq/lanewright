# Plan 2 final fix wave: scoped re-review (17150d2..e758993)

Read once: `review-fix-17150d2..e758993.diff` (5 commits, 58 files). Checks outside the diff, at head `e758993`:
`JobExecutor.cs:95-160, 318-373` (lane loop, handler wait), `PollingLoop.cs`, `IServiceTaskHandler.cs`,
`0001_initial.sql:55-73`, the brief's metric table (plan line 1502), and greps for `ConflictOccurred`,
`IsDBNullAsync`, `EnsureDapper()` and the `Every_option_is_checked` data. No test was run. The controller's results
(0 warnings, Core 915/915, Integration 389/389) were not re-checked. The report names a covering test for each finding,
with RED/GREEN for each theme.

### Finding Verdicts

**Important**

- **I1 Timers share every slot with service handlers (judged against P17).** ADDRESSED.
  - Acquisition is filtered by kind: `JobStore.cs:26` and the lane SQL use `kind <> 'Service'` and `kind = 'Service'`.
  - Each lane has its own slots: `JobExecutor.cs:91` uses `Task.WhenAll` over two `RunLaneAsync`, each with its own
    `SemaphoreSlim(concurrency)`.
  - `TimerConcurrency` defaults to 4 and is validated `>= 1` (`JobExecutorOptions.cs:40`).
  - Migration `0002` replaces `job_due` with two partial indexes. Their predicates are the same text as the lane
    filters, and `0001_initial.sql:67` limits `kind` to the three values.
  - Pinned by `Timers_fire_while_every_service_slot_is_held`. Task 7 N1's bound test came with it.
- **I2 Runtime knows Persistence's schema and Npgsql's error codes.** ADDRESSED.
  - The start insert has `ON CONFLICT (tenant_id, id) DO NOTHING` (`PostgresInstanceStore.cs:234`).
  - The catch, the `process_instance_pkey` constant and `using Npgsql` are gone from `CommandProcessor`.
  - `DropExpiredAsync` turns 55P03 into `BlockedPartitionsException`, which `EngineMaintenance.cs:61` catches.
  - `DatabaseProbe` replaces the data source in `DatabaseHealthCheck`.
  - `LayeringTests` guards this, with one allowed file (the host wiring).
- **I3 The history effect-type list is written twice.** ADDRESSED. `IsEvent` is deleted. `WriteEvent` returns `bool`
  (`HistoryPayload.cs:173` returns `false`), and `Write` returns `null` for 0 events (`:72`).
- **I4 `ProcessReader` repeats the `ext:` check in 12 branches.** ADDRESSED.
  - The `switch` picks a reader. On `read is null` (`ProcessReader.cs:105`) only `UnsupportedElement` is reported.
  - Then `CheckDefaultFlow`, then `CheckExtensionAttributes` (`:117-118`), then `read()`.
  - The error order is pinned by `A_known_element_reports_its_default_flow_then_its_ext_attributes_then_its_own_errors`.
  - Removing the `inclusiveGateway` case of `A_default_flow_outside_an_exclusive_gateway_is_rejected` is correct: the
    triage's Task 1 line asks for exactly that change.

**DRY**

- **D1** ADDRESSED: see I4.
- **D2** ADDRESSED: see I3.
- **D3** ADDRESSED: see I2.
- **D4** ADDRESSED: see M1.
- **D5** ADDRESSED: see M2.
- **D6** ADDRESSED: see M3.
- **D7** ADDRESSED.
  - `EngineMetrics.TrackAsync` (`EngineMetrics.cs:63`) is used by `ExecuteAsync`, `StartAsync` and `TimerStartRunner`.
  - One private `CommandProcessor.CommitAsync` (`:287`) commits, counts incidents and maps the outcome.
  - The outcome mappings are unchanged: `TimerStartRunner` still maps Committed to `Applied` and anything else to
    `JobGone`.
- **D8** ADDRESSED.
  - `DueAndFree` (`JobStore.cs:17`) is shared by acquisition and `OldestDueSql`, with "now" as `$1` in both.
  - `LeasedJob` (`:23`) is the one fence. `RescheduleSql`, `ReleaseSql` and `EffectBatchWriter.DeleteLeasedJob` use
    it, with the parameters in the same order.
  - `AcquiredJob.Lease` is built from `RETURNING j.locked_by` and is the same value as the old `WorkerId`.
- **D9** ADDRESSED: `OutboxStore.InsertSql`; the set-aside insert appends `RETURNING id`.
- **D10** ADDRESSED: `InstanceColumns` serves the three loads; the other two items are left, as the review allowed.
- **D11** ADDRESSED: see M6.
- **D12** ADDRESSED.
  - `HealthProbe.RunAsync` has one catch: `when (!ct.IsCancellationRequested)` → `Unhealthy`.
  - `Pg.GetStringOrNull` and `Pg.GetGuidOrNull` exist, and no `IsDBNullAsync` is left in `src`.
  - `PartitionsOfAsync` reads through Dapper.
- **D13** ADDRESSED.
  - `BeginLockedAsync` disposes the connection when the preamble fails.
  - `LockedSession` disposes the transaction, then the connection.
  - The savepoints are left, as the review allowed.
- **D14** ADDRESSED.
  - The three `Pg` wrappers are the only Dapper calls; the source grep finds no `EnsureDapper()` caller left in `src`.
  - Guarded by `LayeringTests.Persistence_calls_Dapper_only_through_Pg`.
- **D15** ADDRESSED: the review's fix column (`T0` from `RuntimeHarness.StartTime`, and `StartManyAsync` in
  `RuntimeHarness`) is done. `Ct` and `ScalarAsync` stay, with a reason, and the fix column did not ask for them.

**Minor**

- **M1 The consumed job id is given twice.** ADDRESSED.
  - `CommandRequest.ConsumedJobId` is removed.
  - `CommandShape.ConsumedJobOf` (`CommandShape.cs:33`) serves the commit (`CommandProcessor.cs:276`), the
    gone-instance path (`:330`) and `ConsumeAsync` (`:346`).
  - A lease on a command that consumes no job is an `ArgumentException` (`:53`).
- **M2 "Which commands bring variables" is in four places.** ADDRESSED.
  - `CommandShape.VariablesOf` (`CommandShape.cs:23`) drives both checks (`CommandProcessor.cs:225`) and the size rule
    (`:397`).
  - The set is the same four commands. The check order for `CompleteUserTask` (who completed, then the variables) is
    kept.
- **M3 The executor re-implements Core's "who waits for this job" test.** ADDRESSED. `InstanceState.AwaitsJob`
  (`InstanceState.cs:214`) and `IndexOfJobWaiter` are used by `JobCommandHandler` and `JobExecutor.cs:287`.
- **M4 Shutdown leaves every in-flight job leased for up to 60 s.** ADDRESSED.
  - `ReleaseAsync` is fenced by `LeasedJob`, counts no attempt and runs on `CancellationToken.None`
    (`JobExecutor.cs:268`, `RunOnceAsync` `:199`).
  - A failed release is logged.
  - The fix opens a new overlap; see N1.
- **M6 Options are validated in four styles and none at start-up.** ADDRESSED.
  - Each of the five options classes has `Validated()`.
  - `AddValidatedOptions` registers an `IValidateOptions<T>` and `ValidateOnStart()` (`OptionChecks.cs:20-24`),
    wired for four classes in `AddEngineRuntime` (`:49-52`) and for `HealthOptions` in `AddEngineChecks`.
  - Pinned by `A_host_with_bad_command_options_does_not_start`.
- **M8 (only the `cancelled` outcome).** ADDRESSED. An `OperationCanceledException` records `cancelled` and sets no
  `Error` status (`CommandTelemetry.cs:45-49`). Pinned by `A_cancelled_command_is_counted_as_cancelled`, which also
  checks `ActivityStatusCode.Unset`.
- **M10 Idempotency keys carry no fingerprint of the request; a vanished key gives `Duplicate`.** ADDRESSED.
  - **Contents.** The fingerprint hashes the command type, the target kind and the target id (`CommandProcessor.cs:374`).
    For a start it hashes the process key (`:377`). The variables are left out on purpose.
  - **Comparison.** A stored fingerprint that differs gives `InvalidInput` (`:363`). A NULL one, from before `0003` or
    from an older node, is accepted.
  - **Vanished key.** A key that vanished in the `DuplicateKey` arm gives `TooManyConflicts` (`:300-302`), so no
    `Duplicate` names an instance that was never stored.
  - Pinned by `A_key_reused_for_another_request_is_InvalidInput`. It covers another task, another command on the same
    instance, and a start, and checks that the same request is still `Duplicate`.
- **M14 Flakiness risks on a slower CI.** ADDRESSED for the item that was most at risk. The `JobLeaseLost` assertion is
  gone. The test now counts exactly one `JobHandlerAbandoned` per stalling job (`JobRaceTests.cs:157`). That count
  still depends on timing; see N3. The 30 s bounds and the pool sizes stay as they are, to watch on CI, which matches
  the review ("where to watch them").
- **Task 6 M4 No conflict-retry test with variables.** ADDRESSED by `A_conflict_retry_keeps_the_commands_variables`.
  - The variables of the retried completion land once, at version 3; `VariablesChanged` is at versions `[2, 3]`.
  - The caller's `JsonObject` is unchanged afterwards.
  - The consistency checker passes.

**Deferrals in the report, checked against the review's triage:**
- M5: matches Plan 5 recommendation 9.
- M7 and Task 12 M3: match "Before Plan 5".
- M8's second half and Task 12 M1: match "Can wait".
- M9: matches Plan 3 recommendation 7.
- M11: matches "Plan 5 material".
- M12: matches Plan 5 recommendation 9.
- M13: matches "before a second consumer appears".
- M15 and Task 7 N2: match "Can wait; harmless".
- Task 3, Task 4 (M1, M3, M4, and M2 with its Plan 3 constraint), Task 5 M5, Task 6 M1, Task 7 N3, Task 10 M2: each
  matches its triage line.

None of these is in P18's list.

### New Breakage in the Fix Diff

- **N1 (Important). A shutdown release makes every in-flight service handler overlap a rerun at once, including handlers
  that honour their token.**
  - **Mechanism.** On shutdown, `RunHandlerAsync` stops waiting at once: `running.WaitAsync(linked.Token)`
    (`JobExecutor.cs:349`) throws as soon as `ct` is cancelled. A handler that honours the token has only been asked
    to stop and is still unwinding, so the `finally` usually sees `!running.IsCompleted` and logs
    `JobHandlerAbandoned` (`:367-373`). `RunJobAsync` then releases the lease at once (`:268`). Another node takes the
    job at its next poll, within 500 ms, while the first handler may still be running its external call.
  - **Before.** The 60 s lease outlasted the 30 s handler timeout, which is exactly the guarantee
    `JobExecutorOptions.Validated` states (`:46`): otherwise "a job would be taken by a second worker while its
    handler still runs". A concurrent run used to need a handler that ignores its token past the lease. Now every
    rolling deploy gives one for each in-flight service job.
  - **Contract.** `ServiceTaskContext` says an attempt "may run again after a crash or a lost lease", so handlers
    already key on the job id. A *concurrent* run is harder for them than a later one: both runs can pass their own
    "done yet?" check together. Report concern 3 calls this the overlap that lease expiry already allows. It is not:
    lease expiry overlaps only a handler that ignored its token for more than the lease.
  - **Smallest fix.** Release only what no handler still runs:
    - jobs never started (`RunOnceAsync`), timers, timer starts, and service jobs whose handler task has completed;
    - for a running handler, wait a short grace on `running` (for example up to 1–2 s, bounded by the host's shutdown
      timeout), then release only if it ended, and otherwise keep the lease as before.
  - **Test.** Add one: shutdown with a handler that stalls for a moment after its token is cancelled, and assert that
    the lease is kept. `Shutdown_gives_the_lease_back` uses a handler that stops at once, so it stays valid with a
    grace.
  - Reasoned from the code; not executed.
- **N2 (Minor). Migration `0002` blocks the `job` table for the whole of both index builds.**
  - **Mechanism.** The migrator runs each script in one transaction, under its session advisory lock. That is correct:
    `SchemaMigrator.ApplyAsync` and the lock in `MigrateAsync`. `DROP INDEX job_due` comes first and takes `ACCESS
    EXCLUSIVE` on `job` until commit, which falls after both `CREATE INDEX` builds.
  - **Effect.** On a rolling deploy every acquisition of the older nodes, and every commit that writes or deletes a
    job, waits for both builds. That is negligible for a normal queue and seconds for a large timer backlog.
  - **Fix.** Create the two indexes first and drop `job_due` last. The builds then hold only `SHARE`, which still
    blocks writes but no longer blocks reads, and the exclusive lock comes at the end. Or note it for Plan 5's
    deploy runbook.
  - **Rolling deploy otherwise holds.**
    - An older node's unfiltered acquisition and `GetOldestDueAsync` still work, without an index (report concern 1).
    - An older migrator iterates only its own scripts, so it ignores versions 2 and 3.
    - `0003` is a nullable `ADD COLUMN`, which is metadata only.
    - Older nodes insert keys with a NULL fingerprint, which new nodes accept; older nodes ignore the column.
- **N3 (Minor). M14's exact count still depends on timing.**
  - **Mechanism.** `Assert.Equal(stalling.Count, …JobHandlerAbandoned…)` (`JobRaceTests.cs:157`) relies on the
    `finally` at `JobExecutor.cs:367` running inside the 300 ms between the 1 s timeout and the end of the 1.3 s stall.
  - **Effect.** On a starved thread pool a stalling job can finish first and is not counted. A non-stalling handler
    that starts more than 1 s late is counted. Both are much less likely than the lease lapse the old assertion needed.
  - **Fix.** A longer stall (for example 1.8 s) widens the margin. Abandonment does not depend on the lease, so the
    stall need not stay under it.
- **N4 (Minor). The new `TimerConcurrency` rule is untested.** `Every_option_is_checked`
  (`JobExecutorTests.cs:733-738`) has no `TimerConcurrency` case. The rule is validated (`JobExecutorOptions.cs:40`)
  but not pinned.
- **Nits.**
  - `CommandTelemetry.Failed` counts any `OperationCanceledException` as `cancelled`, also one that did not come from
    the caller's token. That is acceptable while every such exception is the caller's.
  - The comment at `PartitionMaintenance.cs:153` ("what was dropped before it is kept as well") means "kept, not
    dropped". The doc line "nothing was dropped" says it plainly.

**Checked and clean** (the controller's six risk areas):

- **Two lanes.**
  - A faulting lane cancels the shared `stop` source (`:104`) and rethrows.
  - The other lane's jobs see `stop.Token` cancelled, so they release and unwind.
  - `Task.WhenAll` surfaces the fault, not the cancelled sibling.
  - `PollingLoop` logs it and restarts both together.
  - Slot accounting: `Release(free)` runs on both catch arms, and `Release(free - acquired.Count)` handles a short
    batch. `RunInSlotAsync` releases in `finally`. Each lane's `finally` waits for all of its own `concurrency` slots
    before `Dispose`, and the waits on stuck handlers end at once on `ct`. There is no leak and no cross-lane
    dependency.
  - Only one thing differs: a faulting lane waits for its own in-flight jobs before it cancels the sibling, at most the
    handler timeout. That is benign.
- **Migrations.** See N2.
- **Fingerprint.** See M10.
  - The fingerprint is never null when a key is given.
  - A NULL fingerprint on a stored key is accepted.
  - A vanished key gives `TooManyConflicts` in the `DuplicateKey` arm.
  - In the start path's `Conflict` arm, a vanished key gives `AlreadyStarted`, which is right: the instance is there.
- **`ReleaseAsync`.**
  - It is fenced by tenant, id, `locked_by` and `locked_until`. A commit or reschedule that already went through
    leaves 0 rows.
  - After a release, the stopping worker's later writes (an abandoned handler's completion) no longer match the fence,
    so they end as `JobGone`.
  - It runs on `CancellationToken.None`, as `GiveBackAsync` does; the lane's `finally` waits for it.
  - `RunOnceAsync` releases only jobs whose body never started. Started ones release themselves.
- **Start insert with `ON CONFLICT DO NOTHING`.**
  - A real duplicate start affects 0 rows, so the outcome is `Conflict` and the batch rolls back.
  - It then gives `AlreadyStarted` with no inner exception, which a test pins.
  - A retried keyed start gives `Duplicate`, by `DuplicateKey` for a new instance id or by `Conflict` and the key
    lookup for the same id.
- **DRY refactors.**
  - `ConsumedJobOf` widens consumption to every `CompleteJob`, `FailJob` and `FireTimer` sent through `ExecuteAsync`,
    which is M1's intent.
  - `AcquiredJob.Lease` equals the old `(WorkerId, LockedUntil)`.
  - `Validated()` with `ValidateOnStart` turns a constructor `ArgumentException` into an `OptionsValidationException`
    at `options.Value` or at host start. Tests are updated, and `Options.Create` callers (`NewExecutor`) are still
    checked in the constructor.
  - The start path no longer calls `ConflictOccurred(StartInstance)`. This is not an observable change: before the
    fix, a second start threw on the key instead of returning `Conflict`, so that counter was never reached.

### Out-of-Scope Observations

- `RunOnceAsync`'s "the result is unchanged" path (`CommandProcessor` `ConsumeAsync`) deletes the job unfenced even
  when a lease is given. This is from before the wave and unchanged by it, and harmless today, since a stale command
  changes nothing.

### Verdict

**Fix round:** All findings addressed. New Important breakage: N1 (a shutdown release overlaps a running handler with
a rerun). New Minor breakage: N2, N3 and N4.

Counts of new breakage: Critical 0 / Important 1 / Minor 3.
