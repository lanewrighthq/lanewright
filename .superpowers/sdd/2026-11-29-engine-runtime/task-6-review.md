# Task 6 review: command processor

Base `d85d184`, head `9cdb243` (one commit), diff `review-t6-r0.diff` (21 files, +1738). I read it in two passes:
first the production code, then the harness and the tests.

Outside the diff I read only four things:
- `src/Engine.Core/Execution/ProcessExecutor.cs:125, 145` and `RunContext.cs:353`. For risk 1: whether a retry may
  reuse the same command object, and whether `Execute` changes the state it is given.
- `src/Engine.Core/CONTRACT.md:18-24`, duties 3 to 5.
- `src/Engine.Core/Execution/Effects.cs`, which I had already read for Task 5.
- The plan's K19, K21, K22 and K24 rows.

I re-ran no tests. The controller verified 0 warnings, Core 914/914 and Integration 174/174. Nothing in the code
raised a doubt that those runs do not answer.

## Spec Compliance

- ✅ **Spec compliant.** This includes F2, F8, F14, F15, F17 and P8, plus P10 as the controller clarified it.
  - **Produced API:** it matches the brief.
    - `EngineErrorCode` has exactly the five codes; `EngineException` and `CommandStatus` match.
    - `CommandResult`, `IProcessEngine` and `ProcessEngine(DefinitionStore, CommandProcessor, IIdGenerator)` match.
    - `CommandRequest` has `IdempotencyKey` and `ConsumedJobId`.
    - `CommandProcessorOptions` has the brief's defaults (`MaxIdempotencyKeyLength` 128, 262 144 bytes, 10 retries,
      5 ms and 200 ms).
    - `CommandProcessor`'s constructor and its three methods match, and so do `StorableText.IsStorable`, `Sanitize`
      and `EnsureVariables`.
    - `EngineOptions` and `AddEngineRuntime` match.
  - **`ExecuteAsync`:** it follows the algorithm's steps 1 to 7 (`CommandProcessor.cs:45-79, 194-254`).
    - The input check (step 1) runs once, before the loop.
    - The definition is loaded by `stored.DefinitionId` (CONTRACT 1, `:202`).
    - A `JsonException` from `Deserialize` is not caught (CONTRACT 8, `:205`).
    - For an `ExecutionException`, an already-applied key gives `Duplicate`; otherwise the exception is rethrown with
      `throw;` (`:214-223`).
    - When the state did not change, the job is consumed and the result is `Unchanged` (`:225-229`).
    - The size rule is checked, then the commit's outcome is mapped (`:237-254`).
  - **Missing-row rule (K22):** each case follows the brief, in the brief's order (`:258-288`).
  - **Size rule (K21):** `BringsVariables` names exactly `StartInstance`, `CompleteUserTask`, `CompleteJob` and
    `SetVariables` (`:334-335`). Refusal needs both "over the cap" and "larger than the old state". For a start the
    old size is 0 (`:105`). For any other command it is `Serialize(Deserialize(stored))`, which pre-flight A17 asks
    for (`:239`).
  - **`PrepareStart`, `StartAsync`, `ProcessEngine`:** they follow the brief, with F8's input check first (`:93`,
    `ProcessEngine.cs:24`).
  - **DI:** `AddEngineRuntime` registers all eleven services with `TryAdd*` as singletons, in the brief's list
    (`EngineServiceCollectionExtensions.cs:32-42`). It adds no `AddHealthChecks` (F23) and no hosted service.
  - **Harness:** `RuntimeHarness` registers things in the order the brief gives. The data source, the fake clock and
    `ConflictBackoffBase = 0` come first, then the intercepting store, then `AddEngineRuntime`, then `configure`
    (`RuntimeHarness.cs:99-114`). It adds `AddLogging` (F15) and builds with `ValidateOnBuild` and
    `ValidateScopes`.
  - **Tests:** all 31 tests the brief lists are present and match their specs. The two counts in the brief's tests,
    `CommitCalls` 11 and 3, are asserted as differences from the count before the test (see the deviations below).
- **Deviations the report states.** I checked each one and accept each one:
  1. **Relative `CommitCalls`.** The harness's own start also goes through the intercepting store. Asserting the
     brief's numbers as a difference keeps the brief's meaning (`CommandProcessorTests.cs:168, 185, 192, 200`).
  2. **`CompletedBy` and `CancelInstance.Reason` are checked in the processor** (`CommandProcessor.cs:173-190`). This
     is stricter than the brief. Task 10's management operations get the check too, and it adds no new behaviour a
     caller could depend on.
  3. **A duplicate start becomes `ExecutionException(InstanceAlreadyStarted)`**, with the `PostgresException` as its
     inner exception (`:126-133, 141`).
     - P8 requires the Npgsql type not to reach the caller and names no code. `EngineErrorCode` has no fitting code.
     - The Core code says exactly what happened, and the change stays within K24's two closed sets of errors.
- **Extra:**
  - `src/Engine.Runtime/Backoff.cs` is the shared helper F27 asks for.
  - `tests/.../Runtime/CommandPrimitivesTests.cs` holds the unit tests for that helper and for `StorableText`.
  - One `<remarks>` sentence was added to `IInstanceStore.CommitAsync` (`IInstanceStore.cs:114-117`). It records
    P10 and Task 5's M1.
  - All three are justified. They are noted as M5 only because the file list was exact.
- ⚠️ **Cannot verify from this diff (forward checks):**
  - **Task 7, size refusal on `CompleteJob`.** A `CompleteJob` that would grow the state past the cap throws
    `EngineException(StateTooLarge)`, and its job is not consumed. Task 7 must count that as a failed handler
    attempt that ends in an incident. It is not an infrastructure error under K30, which would back off and retry
    forever.
  - **Task 7, unchecked text in `FailJob`.** `EnsureCommandInput` does not check `FailJob`'s error text, and that text
    ends up in `incident.message` and in history. Task 7 must send handler error text through
    `StorableText.Sanitize`, or a NUL in an exception message fails the commit.
  - **Task 7 and P10.** An exception from `ExecuteAsync` propagates without the commit being sent again. The job
    executor must re-run the whole job.
  - **Task 8.** `TimerStartRunner` must build a new `StartInstance` (a new id) for every attempt. `PrepareStart` cannot
    detect a repeated id when the instance ends at its first command (M1).
  - **Plan 3.** `InstanceAlreadyStarted` arrives as an `ExecutionException`, not as an `EngineException`. The HTTP
    mapping must cover it.

## Strengths

- **The conflict loop is small and right** (`CommandProcessor.cs:56-78`).
  - Each attempt is a full `RunOnceAsync`: load, take `now`, execute, build a new commit.
  - A conflict returns `null`. Nothing carries over from the earlier attempt except the request itself.
  - The wait uses full jitter over the capped exponential and goes through `Task.Delay(…, time, ct)`, so the test
    clock controls it.
- **Every refusal comes before any write, and the tests prove that nothing was stored.** After each refusal they
  check the version, the open tasks, the outbox count, `process_instance` and `idempotency_key`
  (`StateLimitTests.cs:29-58`, `CommandProcessorTests.cs:286-345`).
- **The keyed paths are complete.** A repeat is caught at all three places it can show up:
  - the row is gone (`:260-263`);
  - the core refuses the command (`:214-223`);
  - the store reports `DuplicateKey` (`:247-251`).

  Each place has a test (`IdempotencyTests.cs:53, 67, 81`). The concurrent keyed starts and completions are tested
  too (`:40, 98`).
- **`StorableText` follows F2 closely** (`StorableText.cs:55-131`).
  - The walk is iterative, so deep variables cost no stack.
  - When an object's members are first read, an `ArgumentException` or an `InvalidOperationException` becomes
    `InvalidVariables`, and the message names the JSON path.
  - Every value is checked before the run, except the handler's `CompleteJob` variables.
  - The five-case theory pins the path for each kind of failure: a value, a nested array element, an unreadable
    name, a name holding NUL, and a duplicate key (`CommandProcessorTests.cs:306-324`).
- **The tests' new edge cases are worth having.**
  - `A_failed_commit_is_never_resubmitted` (`:220-240`) pins P10.
  - `Now_is_read_before_the_run` (`:243-253`) uses `AutoAdvanceAmount`, which makes it a real check of P8: read
    after the run, `started_at` would come after `ended_at`.
  - `Conflict_backoff_waits_and_retries_in_real_time` (`:205-217`) exercises the delay path that is not zero.
- **The harness is built only through DI** (F14). It owns its database unless one is shared with it, and it never
  disposes the shared `NpgsqlDataSource` (`RuntimeHarness.cs:88-125`).

## Task-specific risks (one focused check each)

1. **Conflict retry (K18/K19, CONTRACT 3, P8).** I checked `CommandProcessor.cs:56-78, 194-254` against
   `ProcessExecutor.cs:125, 145`.
   - **Retries.** The attempt counter starts at 1, and the processor throws after attempt
     `MaxConflictRetries + 1`. That is 11 commits, which is 10 retries, as K19 says. `Gives_up_after_MaxConflictRetries`
     asserts 11 (`CommandProcessorTests.cs:189-202`).
   - **Backoff.** The wait is `Random.Shared.NextDouble() × min(200 ms, 5 ms × 2^(n−1))`. `Backoff.Exponential` is
     table-tested (`CommandPrimitivesTests.cs:8-20`).
   - **Discarding the lost attempt.** Each attempt runs `Execute` again on the newly loaded state and builds a new
     `InstanceCommit`. `Conflict_reexecutes_…` proves that the first run's task id was never written and that the
     final version is 3 (`CommandProcessorTests.cs:163-186`).
   - **Typed error.** Running out of retries throws `EngineException(TooManyConflicts)` (`:66-68`).
   - **P8.** `now` is read before `Execute` on both paths (`:103-104`, `:208-212`).
   - **Reusing the command.** Every attempt reuses `request.Command`, including its `JsonObject`. This is safe only
     because Core deep-clones the command's variables (`ProcessExecutor.cs:145`, `RunContext.cs:353`) and the input
     state (`ProcessExecutor.cs:125`). For the same reason the old-size measurement (`:239`) sees a state that
     `Execute` did not change. No retry test uses a command that brings variables (M4).
   - **Pass.**
2. **Idempotency (F8, P10).** I checked `CommandProcessor.cs:147-170, 214-223, 244-263` and `IdempotencyTests.cs`.
   - **A repeated keyed command applies nothing.** It gives `Duplicate` with the first command's instance, whether
     the row is gone, the core refuses it, or the commit reports `DuplicateKey`. In the last case the store rolls the
     commit back (P9).
   - **A key that fails does not count as used.** `Failed_command_does_not_burn_its_key` (`IdempotencyTests.cs:113-126`)
     shows it.
   - **Bad keys.**
     - Empty, NUL and a lone surrogate give `InvalidInput` (`:140-153`).
     - 129 characters gives `InvalidInput`, and 128 is accepted (`:155-163`).
     - The check covers starts (F8, through `PrepareStart` and `ProcessEngine.StartAsync`) and every
       `ExecuteAsync`.
   - **A repeated command that changes nothing.** A keyed repeat of a command that changes nothing returns
     `Unchanged`, not `Duplicate`, because step 4 of the brief comes first. Nothing is applied either way. That is
     correct.
   - **Pass.**
3. **Missing rows and the state cap (K21, K22, CONTRACT 5).** I checked `CommandProcessor.cs:225-229, 258-288,
   297-335`.
   - **Missing rows:**
     - a `UserTask` target gives `TaskNotFound`, and an `Incident` target gives `IncidentNotFound`;
     - an `Instance` target with a consumed job consumes it and gives `Unchanged`;
     - otherwise `FindAsync` decides between `InstanceNotActive` and `InstanceNotFound`.

     Review Focus 3 covers all four of the brief's cases (`CommandProcessorTests.cs:86-113`).
   - **Job consumption (R15 / CONTRACT 5).** The job is consumed on the missing-row path (`:275-279`). It is also
     consumed when the state did not change, without any commit: `Stale_job_command_deletes_the_job_row` asserts
     that `CommitCalls` did not move (`CommandProcessorTests.cs:127-140`).
   - **Cap.** The cap applies only to the four commands that bring variables, and only when the new state is larger
     than both the cap and the old state.
     - An instance that ends is never measured; its serialized state is empty (`:308-311`).
     - `FireTimer` on an oversized state is applied (`StateLimitTests.cs:74-96`).
     - A command that shrinks the state is applied (also `StateLimitTests.cs:74-96`).
   - **Pass.**
4. **Input safety (F2, P8, K24).** I checked `CommandProcessor.cs:89-143, 173-190, 214-235` and `StorableText.cs`.
   - **F2.** `EnsureVariables` runs before `Execute` for `StartInstance` (`:100`), `CompleteUserTask` and
     `SetVariables` (`:183, 186`). It runs after the run only for `CompleteJob` (`:232-235`).
   - **Invalid UTF-16 and duplicate keys** become `InvalidVariables`, with the JSON path in the message
     (`StorableText.cs:102-131`).
   - **P8.** A repeated active start (23505 on `process_instance_pkey`) becomes `InstanceAlreadyStarted`, or
     `Duplicate` when the key was applied. It never reaches the caller as a `PostgresException`
     (`CommandProcessorTests.cs:256-268`). The one leftover edge is in M1.
   - **K24.** Core's `ExecutionException` passes through unchanged, rethrown with `throw;` (`:222`). Only an
     already-applied key turns it into `Duplicate`, which the brief asks for.
   - **Pass, except M1.**
5. **Shape for later tasks (F14, F15, F17).** I checked `EngineServiceCollectionExtensions.cs`, `RuntimeHarness.cs`,
   `IProcessEngine.cs:22-49` and `CommandRequest.cs:7-10`.
   - **Registrations.** Every one is a `TryAdd*` singleton, so a host or a test can register its own first.
   - **No direct constructor calls.** The harness resolves `IProcessEngine`, `CommandProcessor` and the intercepting
     store from the container. Neither tests nor production code construct a `CommandProcessor` directly (F14).
   - **Room for later tasks.** `Services`, `realTime` and a shared `database` give Tasks 7 to 11 what they need: a
     fake or real clock, two harnesses on one database, and `ActivatorUtilities` for executors.
   - **CONTRACT duty 9 (F17).** It is documented on both `variables` parameters of `IProcessEngine` and on
     `CommandRequest.Command`.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. P8 has one edge left: a repeated start of an instance that ends at its first command**
  (`CommandProcessor.cs:126-133`, together with Task 4's `PostgresInstanceStore.cs:143-156`).
  - **What happens.** Committing the same `StartInstance` again inserts into `instance_summary`, not
    `process_instance`. So the `process_instance_pkey` filter never matches:
    - With a real clock, the second run's `ended_at` differs. A second summary row is written without a word
      (Task 4 M2, accepted).
    - With a frozen clock, the insert collides on a partition's primary key, such as
      `instance_summary_default_pkey`. The `PostgresException` then escapes to the caller, which is the outcome P8
      rules out.
  - **Reach.** Only callers that build `StartInstance` themselves can trigger it. `ProcessEngine` always makes a new
    id, so in production this is the accepted duplicate row, not an exception.
  - **Fix.** Make Persistence report every repeated version-0 insert as `Conflict`, which `StartAsync` already maps
    to `InstanceAlreadyStarted`:
    - add `WHERE NOT EXISTS` guards on both tables to the summary insert (Task 4 M2's fix);
    - write the active insert as `ON CONFLICT (tenant_id, id) DO NOTHING`.
  - **Cost.** The second part needs a controller ruling: it changes Task 4's mandated `23505` test. In exchange the
    catch block and M2 go away.
- **M2. Runtime knows a schema detail of Persistence** (`CommandProcessor.cs:5, 28, 126-127`).
  - **What happens.** The processor catches `PostgresException` and matches the literal constraint name
    `process_instance_pkey`.
  - **Why it matters.** If the primary key is renamed, or a partition-level name ever applies, the P8 mapping is
    lost silently. Only `A_second_start_…` would notice.
  - **Fix.** Move the translation into `PostgresInstanceStore`. M1's `ON CONFLICT` route gives this for free.
    Otherwise expose the name as a constant in Persistence.
- **M3. `CommandProcessorOptions` is never validated** (`CommandProcessorOptions.cs`, `Backoff.cs:13-15`).
  - **What happens.** `ConflictBackoffMax < ConflictBackoffBase` passes configuration, then throws an untyped
    `ArgumentOutOfRangeException` at the first conflict, in the middle of a command, under load.
  - **Other bad values.** A negative `MaxConflictRetries`, or a `MaxStateBytes` of zero or less, is accepted
    without a word.
  - **Fix.** Register an `IValidateOptions<CommandProcessorOptions>`, or chain `.Validate(…)` on
    `AddOptions<CommandProcessorOptions>()` in `AddEngineRuntime`, so that a bad setting fails when the options are
    first resolved.
- **M4. No conflict retry is tested with a command that brings variables** (`CommandProcessorTests.cs:163-217`).
  - **What happens.** All three retry tests complete tasks with `vars: null`. The retry reuses the same
    `CompleteUserTask`, and its `JsonObject`, on every attempt.
  - **Why it works today.** Core deep-clones the command's variables (`ProcessExecutor.cs:145`,
    `RunContext.cs:353`).
  - **Why it matters.** If Core ever stopped cloning, a retried command would attach the same nodes to a second
    state ("node already has a parent") or lose them. No test would notice.
  - **Fix.** Add one test: a single conflict on `CompleteTaskAsync(id, "a", new() { ["x"] = 1 })`, then assert that
    `x` is in the stored state.
- **M5. Files outside the brief's file list:** `src/Engine.Runtime/Backoff.cs`,
  `tests/Engine.Integration.Tests/Runtime/CommandPrimitivesTests.cs`, and the `IInstanceStore.cs` remark.
  - All three are justified (F27, P10, Task 5 M1).
  - They are noted only because the file list was exact. Task 7's brief should name `Backoff` as the helper to
    reuse.

## Assessment

**Task quality:** Approved

**Reasoning:** The retry loop, the missing-row rule, the size rule and the three keyed paths are correct, and each
has a test that checks what was stored, not just the result. They match K18 to K24, CONTRACT 1, 3, 4, 5 and 8, and
the F and P rulings. What remains is one edge of P8 that Task 4 left open (an instance ending at its first command),
the schema coupling that comes with it, missing options validation, and one retry test that should carry variables.

Counts: Critical 0 / Important 0 / Minor 5.
