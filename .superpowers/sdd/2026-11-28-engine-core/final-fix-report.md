# Final review fix wave — Plan 1

I fixed I1–I4 and M1–M9 as ruled (R47–R52), one commit per theme. M10 (net10.0) waits for the SDK (R19) and was
left untouched. Before each commit I ran `dotnet build BpmnEngine.slnx -warnaserror` (0 warnings, 0 errors) and
`dotnet test BpmnEngine.slnx` (all green). The suite grew from 796 to 912 tests. No analyzer rule was turned off.
None of the findings is disputed.

| # | Commit | Theme | Tests after |
|---|---|---|---|
| 1 | `3327618 fix(core): coalesce and align missed timer cycle occurrences` | R47 / I1 | 824 |
| 2 | `df26ea2 fix(core): cap tokens per instance` | R48 / I2 | 828 |
| 3 | `f509742 fix(core): validate incoming variables at the command boundary` | R49 / I3 | 862 |
| 4 | `1cc92a7 fix(core): token ids in history, no re-activation on retry` | R50 / I4 | 869 |
| 5 | `5b982bd fix(core): stricter deploy validation` | R51 deploy (M1–M4, M8) | 895 |
| 6 | `7f9b14a fix(core): state schema version, richer start history, round-trip harness` | R51 executor (M5–M7, M9) | 912 |
| 7 | `9e221e2 docs(core): runtime caller contract` | R52 | 912 |

---

## 1. R47: cycle misfire, coalesce and align (I1)

**What changed**
- New public `Engine.Core.Timers.TimerCycle(Start, Interval, Repetitions)` holds the single misfire policy.
  `TryFirstAfter(after, out TimerOccurrence?)` returns the first grid time `Start + k·Interval` (k ≥ 1) strictly
  after `after`, and the repetitions left after it.
  - Every grid time counts against `Rn`, whether it fired or was missed.
  - It returns `true` with `null` when every occurrence is at or before `after`.
  - It returns `false` when the time cannot be computed: past the calendar, or more than
    `MaxCalendarSteps = 1000` steps.
- Each grid time is computed from `Start` by multiplying every component (months·k, days·k, time·k), in the order
  `IsoDuration.AddTo` uses, so month ends don't drift.
  - Without Y/M parts (days are exactly 24 h on a `DateTimeOffset`), k comes straight from arithmetic.
  - With Y/M parts, k is estimated from the average month length, then stepped (bounded) to the exact grid time.
- `TimerSpec.ResolveFirst` returns `TimerOccurrence?`; `null` means a cycle has nothing left. A cycle without a
  start counts from now. A failure to compute the first occurrence is still an `ExpressionEvaluationException`
  (TimerError).
- `TimerOccurrence` gains `TimerCycle? Cycle`, keeping its positional shape.
- `BoundaryTimerRef.Interval` is replaced by `BoundaryTimerRef.Cycle` (`TimerCycle?`). Aligning to the grid
  needs the start and the total repetitions, which the interval alone can't give. Within R47 this supersedes
  R44's `Interval`. `DueAt` stays.
- Boundary rescheduling (`BoundaryTimerSupport.Next`) is now `cycle.TryFirstAfter(max(now, fired.DueAt))`. A
  firing coalesces every grid time it missed. Overflow stops the cycle deliberately, as before, and the comment
  says why.
- `BoundaryTimerSupport.Resolve` returns `TimerOccurrence?[]`. A boundary cycle with nothing left gets no job,
  but the activity still starts and `BoundariesScheduled` is set.
  - `ResolveTimer` became `TryResolveTimer(…, out TimerOccurrence?)`, which separates "incident" from "none".
  - The intermediate timer throws `InvalidOperationException` on "none". Deploy validation forbids cycles there,
    so this cannot happen.

**Tests**
- `Timers/TimerCycleTests` (new):
  - first occurrence before the start, on the grid, and between grid times
  - misses count against `Rn`
  - all passed → none
  - month ends without drift (2026-01-31, 02-28, 03-31, 04-30)
  - calendar cycles far from their start (from 1900; P1Y from Feb 29; mixed P1M1DT1H)
  - a pure-time cycle from year 1 to 9999 computed without stepping
  - calendar overflow → `false`
  - exhausted repetitions win over overflow
- `TimerSpecTests`:
  - the review's probe `R/2020-01-01T00:00:00Z/PT1S` → first due = now + 1 s on the grid (literal and `${…}`)
  - `R3/2020-01-01T00:00:00Z/P1D` → `null`
  - a cycle without a start counts from now
  - one-off timers have no cycle
  - `Resolve` helper and expected values updated for the new `Cycle` member
- `TimerTests`:
  - `R/2020-01-01/PT1S` boundary → first job at start + 1 s
  - `R3/<past>/P1D` → no timer job, task created, `BoundariesScheduled` set
  - `R/PT1M` with a two-hour outage → exactly one reminder, next due on the grid (start + 121 min)
  - `R5/PT1H` fired at 03:30 → next 04:00 with 1 remaining, 3 reminders in all
  - `R/2020-01-31/P1M` boundary → jobs on 01-31, 02-28, 03-31, 04-30
- Interpretation of "R/PT1M plus Advance(2h)": `EngineHarness.Advance` sets the clock to each job's due time
  before firing it. That models workers that never fall behind, so it would fire 120 times. The outage test
  therefore moves the clock with `h.Time.Advance(2h)` and then fires the job that was due. That is the situation
  the finding describes.

**Commands / output**
- RED: `dotnet test BpmnEngine.slnx` → `Failed: 28, Passed: 796, Total: 824`. The failures were 18 ×
  `NotImplementedException` from the `TimerCycle` stub and 10 × assertion failures from the old
  "previous due + interval" behaviour.
- GREEN: the first green run had one failure, which was my own wrong expected value (k = 2 of
  `2020-01-31 + P1M1DT1H` is 2020-04-02T02:00). I fixed the test data. Then:
  ```
  dotnet build BpmnEngine.slnx -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                -> Passed! Failed: 0, Passed: 824, Total: 824
  ```

## 2. R48: token cap (I2)

**What changed**
- `ProcessExecutor.MaxTokensPerInstance = 1000` and `IncidentCodes.TokenLimitExceeded` (resumes at `Leave`).
- `RunContext.LeaveVia` is the only place tokens are split: a generic `Leave` with more than one flow, a parallel
  fork, or a firing join.
  - When `flows.Count > 1` and `Tokens.Count + flows.Count − 1 > Max`, it takes no flow. The token stays on its
    node with one incident; nothing is completed and no boundary timer is cancelled.
  - A retry re-runs `Leave`.
  - Non-interrupting boundary firings and sub-process entry add tokens through `AddToken` and are exempt.

**Tests**
- `GatewayTests.A_fork_in_a_loop_stops_at_the_token_limit` uses the review's model: merge → fork with 499 flows
  back to the merge.
  - One `StartInstance`: tokens ≤ 1000, one incident per token, at least one `TokenLimitExceeded`
    (`ResumeAt = Leave`) on the fork, under 10 000 effects, under 2 s.
  - `CancelInstance` is under 2 s and clears every incident. The test ran in 80 ms in all (the review measured
    0.3 s for the start and 13.3 s for the cancel).
- `A_split_that_would_pass_the_token_limit_creates_no_tokens` (a fork with 1001 flows): a single token, an exact
  incident, and a retry that fails the same way.
- `RunContextTests.A_split_may_not_pass_the_token_limit`: exactly at the limit is allowed; one more is refused.
- Three earlier tests hit the cap: `Too_many_node_entries_stop_the_run_with_incidents`,
  `Retrying_a_loop_limit_incident_enters_the_node_the_token_never_reached` and
  `Cancel_records_no_element_for_tokens_the_loop_guard_stopped`. They exercised the loop guard with a start
  event that split into 1001 end events (1001 tokens).
  - They now use `BpmnXml.TwoLongChains()`: a fork into two chains of 600 exclusive gateways. That makes 1001
    entries with only two tokens, and the guard stops `a500` / `b500`.
  - What they assert is unchanged: one incident per queued token, 1000 activations, `ResumeAt = Enter`, a retry
    enters, and cancelling records no `ElementCancelled`.

**Commands / output**
- RED: `Failed: 3, Passed: 825, Total: 828`. The review's figure reproduced exactly: `248503 tokens`. The
  1001-flow fork produced 1001 tokens, and the limit-plus-one RunContext row was not refused.
- After the fix, the three loop-guard tests failed as described and were moved to the chain model. Then:
  ```
  dotnet build BpmnEngine.slnx -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                -> Passed! Failed: 0, Passed: 828, Total: 828
  ```

## 3. R49: validate incoming variables (I3)

**What changed**
- New `ExecutionErrorCode.InvalidVariables`, `ProcessExecutor.MaxVariableDepth = 32` (the variables object
  counts as level 1), and an `innerException` parameter on `ExecutionException`.
- Internal `IncomingVariables.Validate` walks the tree once, iteratively, with an explicit stack.
  - Reading a parsed object's members makes it materialize; a duplicate key then raises `ArgumentException`,
    which becomes `InvalidVariables`.
  - `double` / `float` values that are not finite are rejected.
  - Containers deeper than 32 levels are rejected.
  - The message names the JSON path, for example `'$.o'`, `'$.list[1]'`, `'$.o.f'`.
- It is called in the resolve step, before any clone:
  - `StartInstance`: after the start event is resolved, before any state exists.
  - `CompleteUserTask`: after the task is found, so an unknown task is still `TaskNotFound`.
  - `CompleteJob`: only when the job is live. A stale job command ignores its variables and stays a no-op, like
    every stale job command.
  - `SetVariables`.

**Tests** (`Execution/VariableValidationTests`)
- Seven invalid cases × four commands, with state unchanged and the path in the message:
  - top-level, nested and array-item duplicates from `JsonNode.Parse`
  - NaN; +∞ in an array; −∞ float
  - depth 33
- Depth 32 accepted, and the state still serializes.
- Ordinary values (double, float, decimal, the string "NaN", null, mixed arrays) accepted.
- The review's nested-duplicate case can no longer strand the instance: the duplicate is refused at
  `SetVariables`, and a later completion whose outgoing condition reads `o.a` moves on.
- After a refused completion, the task can still be completed.
- A stale `CompleteJob` with a NaN is a no-op.
- An unknown task is reported before its variables.

**Commands / output**
- RED: `Failed: 30, Passed: 832, Total: 862`. 27 × `No exception was thrown`, and 3 × `Exception type was not an
  exact match`: the top-level duplicates threw a raw `ArgumentException`, as the review found.
- GREEN:
  ```
  dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 862, Total: 862
  ```

## 4. R50: pairable history (I4)

**What changed**
- `HistoryRecorded(Kind, ElementId, Guid? TokenId, At, Data)`: `TokenId` is null for instance-level entries.
  The record's doc states the pairing invariant.
- `RunContext.RecordHistory(kind, elementId, tokenId, data?)`; every element entry passes its token, and a join
  completion passes the consumed token's id.
- `MergeVariables(incoming, Token? source)`: `VariablesChanged` from a completed task or job carries that token;
  from `SetVariables` it carries none.
- The work queue holds `(Token, Entered)`. `EnterAgain(token, entered)` runs the behavior again without a second
  `ElementActivated` when the token had already entered.
  - `RunContext.HadEntered(incident)` returns `Code != LoopLimitExceeded`. It is shared by `RetryIncidentHandler`
    and `CancelToken`, which used the same test.
  - `LoopLimitExceeded` tokens still get their first activation.

**Tests**
- `Execution/HistoryTests` (new):
  - a retried service task (`FailJob`, `RetryIncident`, `CompleteJob`) has exactly
    `[Activated(tok), Completed(tok)]` with the same `TokenId`
  - a retried gateway (`NoMatchingCondition`) and a retried assignment are each activated once
  - element entries carry their token; `InstanceStarted` / `InstanceEnded` carry none
  - `VariablesChanged` carries the job's token, and none for `SetVariables`
  - join tokens pair by id: three activations, then completions for a's and b's tokens; a2's waits
  - a per-token pairing checker runs over those scenarios and over the purchase-order expiry
- Pinned tests updated:
  - `ServiceTaskTests.Retry_of_a_failed_job_enters_the_node_again_with_a_new_job` (the review's `:256`): the
    retry's history is now empty.
  - `GatewayTests.Exclusive_no_match_…`: the retry's first entry is `ElementCompleted(x)`.
  - `RunContextTests`: `EnterAgain` with `entered` false and true; the guard test passes `entered: true`.

**Commands / output**
- I wrote the new tests and the change together; the signature change meant the old code could not compile the
  tests. For a behavioural RED I temporarily made `EnterAgain` ignore its flag: `Failed: 5, Passed: 864`. The
  failures were the two retry tests in `HistoryTests`, the pinned service-task and gateway tests, and the
  `entered: true` row. I then restored the file and verified it with `cmp`.
- GREEN:
  ```
  dotnet build BpmnEngine.slnx -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                -> Passed! Failed: 0, Passed: 869, Total: 869
  ```

## 5. R51: deploy-validation Minors (M1, M2, M3, M4, M8)

**What changed**
- **M1:** `ValueTemplate.Parse` refuses text that contains `${` but is not one whole placeholder. It throws
  `ExpressionSyntaxException` at the index of `${`, which becomes `InvalidExpression` at deploy. Conditions are
  unaffected: `ReadCondition` uses the template only for a whole `${…}` and compiles any other text as an
  expression. Three Task 3 `ValueTemplateTests` rows that pinned the old literal reading (`user-${initiator}`,
  `${initiator} `, `${initiator`) moved to the "rejected at parse" theory, with `hr,${dept}` added.
- **M2:** `ProcessReader.CheckExtensionAttributes`: an `ext:` attribute the element doesn't have →
  `InvalidAttribute` on the element. Only `userTask` (assignee, candidateGroups, formKey) and `serviceTask`
  (type, retries) have any. Other namespaces are still ignored.
- **M3:** `ext:retries` must be between `ServiceTask.MinRetries = 1` and `MaxRetries = 100` → otherwise
  `InvalidAttribute`; the message says what the number means. The Task 4 row "0 → 0" became the accepted rows 1
  and 100.
- **M4:** a timer start event whose value is `${…}` → `InvalidTimer`, because no instance or variable exists
  when it is scheduled.
- **M8:** new `ParseErrorCodes.NoIncomingFlow`. A node that is not a start or boundary event and has no incoming
  flow in its scope is reported.
  - This mirrors `NoOutgoingFlow`, including the unknown-target scope exemption.
  - It is skipped for ids that contain whitespace: those are already `InvalidAttribute`, and no valid flow can
    name them.

**Tests**
- `ValidationTests.A_stricter_rule_is_reported_under_its_code`: 15 rows, each the only error, covering M1 ×4,
  M2 ×4, M3 ×2 and M8 ×5 (task, end event, gateway, sub-process, end event inside a sub-process).
- `An_expression_on_a_timer_start_event_is_rejected` (M4).
- Accepted values: `$initiator` and literal lists, whole-placeholder values, retries 1 and 100, attributes in a
  foreign namespace, an expression on an intermediate timer, a literal timer start.
- M8 made 76 earlier parser tests fail. Each of them had a node that no flow entered; the only new error was
  `NoIncomingFlow`, which I checked.
  - New test helper `BpmnXml.WithIncomingFlows(xml)` adds a flow from the scope's start event to each such node,
    skipping ids that contain whitespace.
  - `ValidationTests.ParseBeside` (whose cases claim "otherwise valid"), `BpmnParserTests.ParseBody` and the
    whitespace theory in `BpmnParserErrorTests` use it.
  - Tests that already passed are unchanged by it, because they had no such node. The new M8 rows parse as
    written.

**Commands / output**
- RED (`NoIncomingFlow` constant only): `Failed: 20, Passed: 875, Total: 895`, the 19 new rows plus M4.
- First implementation: `Failed: 76`, all from M8 in the earlier tests (above). Then:
  ```
  dotnet build BpmnEngine.slnx -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                -> Passed! Failed: 0, Passed: 895, Total: 895
  ```

## 6. R51: executor and state Minors (M5, M6, M7, M9)

**What changed**
- **M5:** `Execute` refuses a state with a token on an element the definition lacks: `ArgumentException`
  (`ParamName = "state"`) naming the element, before any clone. The parameter doc states the invariant (same
  process, same version).
- **M6:**
  - `InstanceState.SchemaVersion` (default and `CurrentSchemaVersion` = 1; `DeepClone` copies it).
  - The source-gen options use `UnmappedMemberHandling = Disallow`.
  - `Deserialize` rejects another schema version with `JsonException`; a missing version reads as 1. Variable
    names inside `variables` are data and stay unrestricted.
- **M7:**
  - `InstanceStarted` history carries `{ businessKey, startEventId, variables }`, a separate deep clone owned by
    the effect.
  - `FailJob.ErrorMessage` is cut to `ProcessExecutor.MaxErrorMessageLength = 4000` characters, ending in `…`,
    never splitting a surrogate pair.
- **M9:** `EngineHarness.RoundTripsState` is on by default. After every command that returned a new state, the
  harness keeps `Deserialize(Serialize(state))`. A stale command's input instance is kept as it is. Every
  scenario and unit test through the harness now runs on stored-and-read state: 912 tests, all green.

**Tests** (`Execution/StateContractTests`)
- An unknown element gives `ArgumentException` naming `'t'`.
- Schema version in the JSON; a missing version is 1.
- An unknown top-level member, an unknown token member, and version 2 → `JsonException`.
- Variables may hold any names.
- Start history with and without a business key and variables; the entry owns its copy.
- Error message cut: below, at and above the limit, and at 100 000; surrogate pair kept whole and the result
  valid UTF-8.
- Harness round trip on by default, stale commands keep the state, and the round trip can be turned off.

**Commands / output**
- RED (constants and properties only): `Failed: 10, Passed: 902, Total: 912`.
- GREEN:
  ```
  dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 912, Total: 912
  ```

## 7. R52: caller contract

**What changed**
- `src/Engine.Core/CONTRACT.md` lists the runtime's duties:
  - pin the definition version
  - apply effects in order, in the state's transaction
  - on a conflict, re-read and re-execute, discarding the earlier effects (ids differ)
  - treat `ExecutionResult.State` as read-only (stale commands return the input)
  - delete the named job row for `CompleteJob` / `FailJob` / `FireTimer` even when `Changed` is false
  - send `FailJob` only when the retries are used up
  - treat `InvalidVariables` on a job command as a failed handler attempt
  - store the state with the serializer
- It also covers the error taxonomy and a limits table: `MaxNodeEntriesPerCommand`, `MaxTokensPerInstance`,
  `MaxVariableDepth`, `MaxErrorMessageLength`, `ExpressionCompiler.MaxStringLength`, `BpmnParser.MaxElementDepth`,
  `TimerSpec.MinimumCycleInterval`, the retries range and `TimerCycle.MaxCalendarSteps`.
- It describes the timer misfire policy.
- A `<remarks>` on `ProcessExecutor` points to it.

**Commands / output**
```
dotnet build BpmnEngine.slnx -warnaserror  -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                -> Passed! Failed: 0, Passed: 912, Total: 912
```

---

## Concerns
- **`BoundaryTimerRef.Interval` → `Cycle`.** R47 needs the grid start and the total repetitions, so this replaces
  R44's `Interval`. `DueAt` stays. The state JSON changes shape (`interval` → `cycle`). No state is stored
  anywhere yet, and the schema stays at version 1.
- **`TimerOccurrence` now carries `Cycle`** beside its positional `Interval`, which is redundant. I kept
  `Interval` so the Task 3 API stays as it was.
- **The R49 check runs only for live job commands.** A stale `CompleteJob` with invalid variables is still a
  no-op, consistent with R36/R39; `CONTRACT.md` says what a live one means.
- **M8 changed many earlier parser tests through `BpmnXml.WithIncomingFlows`.** It touches only documents that
  had a node no flow entered. This is a broad test-side change that should be reviewed.
- **Timing assertions** (< 2 s for the 499-flow model) have large margins: 80 ms measured.
