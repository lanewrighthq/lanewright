# Final whole-branch review — Plan 1 (Engine.Core + Engine.Expressions)

Range `011b169..94bdeef` (22 commits, 86 files). Reviewed from the review package in three passes
(execution core; parser/validator/timers/expressions; tests and harness), then checked against the spec,
the plan and rulings R1–R46.

**How the findings were verified.** Every Important finding below was reproduced with a throwaway console
probe built from a copy of `src/` at `94bdeef` (same `Directory.Build.props`, Release, 0 warnings), kept
outside the repo in
`/private/tmp/claude-501/-Users-apple-Desktop-bpmn/b8cc5a20-3d91-4d51-af09-2ee69a00b880/scratchpad/probe/Probe/Program.cs`.
I did not re-run `dotnet test BpmnEngine.slnx`: nothing I found casts doubt on the controller's 796/796.

---

## Strengths

- **The pure-function contract holds.** `ProcessExecutor.Execute` keeps no state, takes time and ids only
  from `TimeProvider`/`IIdGenerator`, and never mutates its input. No `DateTime.Now`, `Guid.NewGuid`, IO,
  mutable statics, `#pragma` or `SuppressMessage` anywhere in `src/`; `Engine.Core` has no package
  reference and `Engine.Expressions` references only Core.
- **The cross-task rulings hold across all element types together**, not just per task:
  - R16: `RunContext.CancelToken` is the only cancellation path (cancel instance, interrupting boundary,
    terminate, sub-process recursion all go through it).
  - R38: `LeaveVia` is the only place a token changes element; it cancels and clears boundary timers.
  - R36/R39: resolve-before-clone with a token index; stale job/timer commands return the input instance.
  - R37: every `RaiseIncident` call site passes the right `ResumeAt`.
  - R15: the consumed job never appears in an effect (the harness enforces this on every command).
  - R41: per-token join history. R42/R43: resolve boundaries → start activity → schedule once, identical
    in user task, service task and sub-process.
- **Untrusted input is handled seriously.** DTD prohibited with a null resolver; depth pre-pass (R29);
  non-recursive scope reading; expression source/nesting limits with flat operator chains; linear capped
  string concatenation; decimal overflow and out-of-range numbers become incidents, not crashes; both
  regexes are linear. Parse time is linear: 7.4 MB / 80 000 nodes in 0.9 s; 20 000 broken elements
  (100 001 errors) in 0.15 s.
- **Hot path is cheap.** Deserialize → `CompleteUserTask` (merge, assignee expression, gateway condition)
  → serialize on an 8.8 KB state: about 33 µs and 36 KB allocated per command, single thread. 4000
  commands/s is roughly 13 % of one core for Core's share.
- **Persisted state is faithful.** The purchase-order scenario run with a serialize/deserialize round trip
  between every command gives the same effects and the same final JSON as without (decimals such as
  `1.10` and `20000.50` survive verbatim).
- **Tests check behaviour, not shape.** All five Review Focus items are pinned with real assertions
  (exact histories, `Assert.Same` on untouched state, join counters). The harness fails loudly on effects
  for unknown tasks/jobs/incidents, which makes every scenario test an effect-consistency test too.
- Deviations from the plan (handler classes, `RunContext`, `IncidentResume`, `BoundaryTimerRef.DueAt`/
  `Interval`, `InvalidFlowConnection`) are each covered by a ruling and are improvements.

---

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

#### I1. A cycle timer replays every missed occurrence one by one

- **Where:** `src/Engine.Core/Timers/TimerSpec.cs:68-96` (`ResolveFirst`),
  `src/Engine.Core/Execution/Behaviors/BoundaryTimerSupport.cs:113-134` (`Next`).
- **What:** The first due date is `start + interval` and each next one is `previous due + interval`, with
  no regard for the current time. Probe (now = 2026-11-29): non-interrupting boundary
  `R/2020-01-01T00:00:00Z/PT1S` on a user task → first job due `2020-01-01 00:00:01`, then `…:02`, `…:03`,
  `…:04` — each firing schedules the next one in the past.
- **Why it matters:** A cycle with a fixed start date drifts into the past simply because time passes. A
  daily reminder `R/2026-12-01T09:00:00Z/P1D` on a task created six months later fires about 180 times in
  one burst, each firing sending a token down the reminder path (180 e-mails). The same happens to
  `R/PT1M` after a two-hour worker outage, for every waiting instance at once. With a 1 s interval this is
  the hot loop R25 was written to prevent. The spec is silent; nobody modelling a reminder expects it.
- **Fix:** Decide the misfire policy once and put it in one public place (for example
  `TimerOccurrence.Next(DateTimeOffset now)` in `Engine.Core.Timers`), used by both `ResolveFirst` and the
  boundary rescheduling: advance to the first occurrence after `now`, arithmetically for pure-time
  intervals and by bounded stepping for calendar ones, and decide whether skipped occurrences count
  against `Rn`. Plan 2 needs the same routine for timer start events and today has none: `Next` is
  private to `BoundaryTimerSupport`.

#### I2. The loop guard bounds node entries, not tokens — one command can create ~250 000 tokens

- **Where:** `src/Engine.Core/Execution/RunContext.cs:59` (`AddToken`), `:83` (budget check), `:481`
  (`StopRun`), `:198-202` (`RemoveToken`).
- **What:** `MaxNodeEntriesPerCommand` counts entries, but one entry of a fork creates one token per
  outgoing flow, and R34 then gives every queued token its own incident. Probe: a 27 KB model (start →
  exclusive merge → parallel fork with 499 flows back to the merge), one `StartInstance`:
  248 503 tokens, 248 503 incidents, 250 504 effects, 124 MB of state JSON, 156 MB live heap, 0.3 s.
  One `RetryIncident` on it doubles the tokens. `CancelInstance` on it takes **13.3 s**, because each
  cancelled token costs a linear `List.Remove` plus a linear incident lookup.
- **Why it matters:** Review Focus #1 wants a runaway model to stop cheaply. It stops, but only after
  building a state 500 times over the 256 KB cap, which Plan 2 can only reject after serializing it. A
  modelling mistake (a fork inside a loop without a wait state) or a hostile deployer turns each start
  into ~300 MB of garbage; a handful per second starves a worker. It also breaks the "3–4 rows per step"
  anti-goal: one incident row per token.
- **Fix:** Bound tokens as well as entries. Simplest: a `MaxTokensPerInstance` constant (the spec expects
  ≤ 10 parallel branches; something like 1000 is generous) checked in `AddToken`/`LeaveVia`; when a split
  would exceed it, raise one incident on the splitting token (`ResumeAt = Leave`) instead of creating the
  tokens. With that cap the quadratic cancel is irrelevant. Add a test with the model above.

#### I3. Variables from outside are never validated at the command boundary (ledger: Task 2 M1)

- **Where:** `src/Engine.Core/Execution/ProcessExecutor.cs:105` (start), `RunContext.cs:322-335`
  (`MergeVariables`), `src/Engine.Expressions/Evaluator.cs:31-35` (`ReadPath`).
- **What (all reproduced):**
  1. Top-level duplicate key (`{"a":1,"a":2}` from `JsonNode.Parse`) → `ArgumentException` out of
     `Execute`. This includes `CompleteJob`, a command the design says is never an error.
  2. Nested duplicate key (`{"o":{"a":1,"a":2}}`) with no expression touching it in that command: the
     command succeeds, the duplicate is serialized verbatim, and after a round trip every command that
     evaluates `o.a` throws `ArgumentException` — `CompleteUserTask` failed on both attempts. Only
     `SetVariables` or `CancelInstance` gets the instance out.
  3. Variables nested 63 levels or deeper, or a `NaN`/infinite number, pass `Execute` and throw
     (`JsonException`, `ArgumentException`) only in `InstanceStateSerializer.Serialize`.
- **Why it matters:** These surface as untyped exceptions in the Plan 2 command loop. For job commands
  that means a job that can never be completed (a poison job); for case 2 an instance that cannot move.
  A `jsonb` column would silently drop the duplicate on storage, but the in-command cases remain, and
  Core should not depend on the storage format to stay consistent. Relying on Plan 3 to reject bad input
  leaves workers (Plan 2, and HTTP workers in phase 2) uncovered.
- **Fix:** One iterative check of incoming variables in the resolve step (before the clone) of
  `StartInstance`, `CompleteUserTask`, `CompleteJob` and `SetVariables`: walk the tree once (this forces
  the lazy objects to materialize), reject duplicate keys, non-finite numbers and nesting beyond a stated
  limit, and throw `ExecutionException` with a new code such as `InvalidVariables`. Cost is linear in the
  incoming variables only. The controller should rule what a job command with invalid variables becomes
  (typed error that the runtime turns into a failed job is the obvious choice).

#### I4. The history stream cannot be paired per token, which R41 assumes Plan 2 will do

- **Where:** `src/Engine.Core/Execution/RunContext.cs:91` and `:367` (`EnterAgain`),
  `src/Engine.Core/Execution/Effects.cs:51` (`HistoryRecorded`); pinned by
  `tests/Engine.Core.Tests/Execution/ServiceTaskTests.cs:256`.
- **What:**
  1. An Enter-phase retry records `ElementActivated` again for a token that was already activated.
     Probe, service task failing once: `Activated(svc)` … `IncidentRaised` … `IncidentResolved`,
     `Activated(svc)` … `Completed(svc)` — two activations, one completion. The same applies to
     `AssignmentError`, `TimerError`, `NoMatchingCondition` and gateway `ConditionError` retries. Only
     `LoopLimitExceeded` tokens were genuinely never activated.
  2. `HistoryRecorded` carries no token id, so when two tokens are on the same element (two waiting at a
     join, a non-interrupting boundary path taken twice) activations and completions can only be matched
     by counting.
- **Why it matters:** R41 changed the join precisely so that every activation has one completion per
  token. The retry path, written in Task 8 before that ruling, breaks the same invariant, and without a
  token id the invariant cannot be used anyway. Plan 2 fixes the `history_event` shape; changing the
  effect afterwards means migrating stored history.
- **Fix:** Add `Guid? TokenId` to `HistoryRecorded` (null for instance-level entries; this is a gap in
  the plan's own signature, not an implementer error). Skip `ElementActivated` when a token re-enters a
  node it already activated — for example `EnterAgain(token, activated)` fed from
  `incident.Code != LoopLimitExceeded`, the test `CancelToken` already uses — and update the pinned test.

### Minor (Nice to Have)

- **M1. A value that contains `${` but is not one whole placeholder is silently literal.**
  `src/Engine.Core/Expressions/ValueTemplate.cs:36`. Probe: `ext:assignee="user-${initiator}"` → assignee
  is the text `user-${initiator}`; `ext:candidateGroups="hr,${dept}"` → groups `hr` and `${dept}`. The
  task becomes visible to nobody, with no error. The plan allows only whole-value expressions, so reject
  the rest at deploy (`InvalidExpression`) in the spirit of "no silent acceptance".
- **M2. Unknown or misplaced `ext:` attributes are ignored.**
  `src/Engine.Core/Parsing/ProcessReader.cs:301-306`, `ValueReader.cs:17`. Probe: `ext:asignee` (typo) and
  `ext:type` on a user task deploy cleanly. Report any attribute in the engine's own namespace that the
  element does not support.
- **M3. `ext:retries` accepts `0` and `2147483647`.** `ValueReader.cs:42-55`. `JobScheduled.Retries` is
  documented as "how often the runtime tries", so 0 is undefined for Plan 2. Give it a range and say what
  the bounds mean.
- **M4. A timer start event whose value reads variables can never resolve.** `ProcessReader.cs:285-294`
  accepts `${wait}` on a root start event; no instance and so no variables exist when the runtime
  schedules it. Reject expressions on start timers, or document that they are evaluated with empty
  variables and what the runtime does on failure.
- **M5. `Execute` identifies the definition by key only.** `ProcessExecutor.cs:55`. A state run against
  another version of the same process throws `KeyNotFoundException` (probe) — or, if the ids happen to
  exist, runs under the wrong graph. Core cannot know versions, but it can turn a token on an unknown
  element into a clear `ArgumentException`, and the doc comment should state the invariant.
- **M6. The state JSON has no schema version and silently drops unknown members.**
  `src/Engine.Core/Execution/InstanceStateSerializer.cs:21-26`. With stateless nodes and rolling deploys,
  an older node reading a newer state would write it back without the new fields. Add a version number
  now (missing = 1 is still possible later) and consider `JsonUnmappedMemberHandling.Disallow`.
- **M7. Two effect payloads Plan 2 will want.** `InstanceStarted` history has no data (business key,
  start event id, initial variables) although finished instances are deleted from the hot table
  (`ProcessExecutor.cs:111`). `FailJob.ErrorMessage` goes into the state unbounded
  (`Handlers/FailJobHandler.cs:13`), so a stack trace counts against the 256 KB cap — truncate in Core or
  require it of the runtime.
- **M8. A flow node with no incoming flow is accepted.** `DefinitionValidator.cs`. Probe: an orphan user
  task feeding a parallel join deploys, and that join then waits forever with no incident. Rejecting
  nodes that are neither start nor boundary events and have no incoming flow is one cheap rule (ledger
  Task 5 item).
- **M9. No test runs a scenario the way Plan 2 will.** `tests/Engine.Core.Tests/Harness/EngineHarness.cs`
  keeps the in-memory state between commands. My probe shows a round trip changes nothing today; a
  harness switch that serializes and deserializes after every `Execute` would keep it that way.
- **M10. The target framework is still `net9.0` (R19).** `Directory.Build.props:4`, `global.json`. A
  ruled, temporary deviation; .NET 9 is a short-support release, so retarget before Plan 2 adds Npgsql
  and hosting code, while the analyzer fallout at level 10 is still small.

---

## Deferred-minor triage

- Task 2 M1, malformed `JsonNode` input escapes as `ArgumentException` — **fix now**: it is I3, and the
  nested case can strand an instance.
- Task 2 M2, syntax error messages echo the offending token — **can wait**: bounded by the 4096-character
  source limit; Plan 3 can cap message length and error count.
- Task 2 M3, `Long_operator_chains_run_on_a_small_stack` swallows the evaluation exception — **can
  wait**: test hygiene; the stack-safety claim it exists for is still asserted.
- Task 2 note, `Evaluate` returns the context's own `JsonObject`/`JsonArray` — **closed**: no caller in
  Core stores an evaluation result in the state (assignee and groups are copied strings, timers are
  values, conditions are bools). Keep the doc comment.
- Task 2 note, reads of large parsed-JSON strings allocate per reference — **can wait**: linear, bounded
  by source length × state cap; needs a deployer-written expression to hurt. Measure in Plan 5.
- Task 2 re-review, wall-clock < 1 s and allocation < 1 MB assertions may flake — **can wait**: margins
  are orders of magnitude; revisit when CI exists.
- R4 note, "a wanted rule stays off until final review" — **closed**: nothing is suppressed in `src/`
  (no root `.editorconfig`, no `SuppressMessage`, no `#pragma`); tests disable only CA1707 and CA1515 as
  the plan says.
- Task 4 concerns, no document size or element-count limit; moddle file not loaded in bpmn-js — **can
  wait**: parsing is linear (measured above); the limit belongs to Plan 3's upload and the round trip to
  Plan 4.
- Task 5, default-flow check O(G×M) on whitespace-variant flow ids — **can wait**: the worst case needs
  ids that differ only in whitespace, so input size grows with it, and the document is rejected anyway.
- Task 5, absent/empty `sourceRef` gives `DanglingFlow` plus `NoOutgoingFlow`; cascade cases for id-less
  flows — **can wait**: one extra line on a document that is rejected either way.
- Task 5, unreachable nodes / no reachable end not checked — **can wait for Plan 2**; decide before the
  modeler ships (M8 covers the cheap half).
- Task 7, `LoopLimitExceeded` tokens get `ElementCancelled` though never activated — **closed** in Task 8
  (`RunContext.CancelToken`, `Cancel_records_no_element_for_tokens_the_loop_guard_stopped`).
- Task 3 concerns, one-off timers report 0 remaining; `${…}` dates keep their offset — **can wait**:
  rescheduling checks `Interval`, and `timestamptz` normalizes.
- Task 9 concern, which waiting token a join consumes — **can wait**: deterministic (first in
  `State.Tokens`), and the tokens differ only by id.
- Task 12, expiry scenario does not assert the manager boundary's `JobCancelled` — **can wait**: covered
  by `Assert.Empty(h.OpenJobs)` with a harness that throws on unknown jobs, and directly by
  `Completing_task_cancels_boundary_job`.
- Task 12 concern, fixtures are hand-written — **can wait**: Plan 4 re-exports them from the modeler.

---

## Declined to judge

- Scheduling timer start events and de-duplicating the instances they start — runtime work (Plan 2).
- Enforcing the 256 KB state cap (spec 5.12) — applied after `Serialize`, in Plan 2.
- What the runtime does with a job or timer command for an instance row it has already deleted — R39
  covers only the case where an ended state is passed in; the missing-row case is Plan 2's.
- Whether `CompletedBy` may complete a task (assignee, candidate group, claim) — authorization, Plan 3.
- Upload size limit, cap on returned parse errors, process key charset for URLs — Plan 3.
- Whether `modeler/ext-moddle.json` loads in real bpmn-moddle — Plan 4.
- `user_task.due_at` (spec table) has no `ext:` attribute in phase 1 — not in the plan.
- `ext:inputs/outputs` ("if needed" in the spec) and sub-process-local variables — excluded by the plan's
  single variable scope.
- Detecting join deadlocks in general (beyond M8) — no BPMN engine rejects these at deploy; phase 2 at
  most.
- Tenant id, definition version and hash on the Core model — owned by Persistence (Plan 2).
- Ordering of history entries that share one `At` within a command — effect order is the order; storing
  a sequence is Plan 2's.
- That a boundary timer stays armed while its activity's token sits in a Leave-phase incident — a
  deliberate choice pinned by `Leave_that_raises_an_incident_keeps_boundary_timers`.
- Length limits on `CancelInstance.Reason`, `BusinessKey` and element ids — API input limits, Plan 3.

---

## Recommendations

1. Send I1–I4 to the implementer as one fix wave; M1, M5 and M6 are small enough to ride along. I1 and
   I3 each need a controller ruling first (misfire policy; what an invalid-variables job command becomes).
2. Before writing the Plan 2 brief, put the caller's obligations in one place (doc comment on
   `ProcessExecutor` or a short contract file). They are currently spread over rulings and comments:
   - delete the named job row for `CompleteJob`/`FailJob`/`FireTimer` even when `Changed` is false;
   - apply effects in order, in the same transaction as the state write;
   - on a version conflict, re-read and re-execute and discard the earlier effects (ids differ per run);
   - treat `ExecutionResult.State` as read-only — for a stale command it is the input instance;
   - always pass the definition version the instance started on;
   - send `FailJob` only when retries are used up.
3. Retarget to `net10.0` (M10) before Plan 2 starts.
4. Add the round-trip harness mode (M9) so every existing scenario also guards the persisted format.

---

## Assessment

**Ready to build Plan 2 on?** With fixes.

**Reasoning:** The architecture, the rulings and the tests are sound and nothing corrupts state in normal
operation, but four contract-level gaps (cycle catch-up storms, unbounded token creation, unvalidated
variables, unpairable history) are cheap to close in Core now and expensive once the runtime, the job
executor and stored history depend on the current behaviour.

---

## Re-review of the fix wave (94bdeef..9e221e2)

Scope: findings I1–I4, M1–M9 and R52, verdicted against the seven themed commits. I read every source hunk in full, and the test hunks for the pinned and helper changes. The source hunks are `TimerCycle`, `TimerSpec`, `BoundaryTimerSupport`, `RunContext`, `ProcessExecutor`, the handlers, `IncomingVariables`, `InstanceState`, the serializer, the parser and validator changes, and `CONTRACT.md`. For the R47 check I made one focused read outside the diff: `IsoDuration.AddTo` (`src/Engine.Core/Timers/IsoDuration.cs:50-58`).

I ran no tests. The fix report names the covering tests for each commit and shows RED, then GREEN, ending at 912/912 with `-warnaserror` clean. M10 is not done, by R19.

The controller decision to replace `BoundaryTimerRef.Interval` with `Cycle` (`TimerCycle`: start, interval, total repetitions), revising R44 and keeping schema version 1, is implemented as described (`InstanceState.cs`, `BoundaryTimerRef`). The harness round trip (M9) now runs every timer test through the serializer, so the new `cycle` member's round trip is exercised across the whole timer suite.

### Finding Verdicts

- **I1 / R47, coalesce and align cycles: ADDRESSED.** One public routine, `Engine.Core.Timers.TimerCycle.TryFirstAfter`, is used by `TimerSpec.ResolveFirst` and by the boundary `Next`. I checked the grid arithmetic as asked:
  - **No month-end drift.** `TryAt(k)` computes `Start.AddMonths(months·k).AddDays(days·k).AddTicks(time·k)` from `Start` every time, never by adding up previous due dates. This is the same order as `IsoDuration.AddTo`, which also folds years into months and clamps once (`IsoDuration.cs:50-58`). So the k = 1 grid time equals `AddTo(start)`. The 01-31 → 02-28 → 03-31 → 04-30 test pins it.
  - **Missed occurrences count against `Rn`.** The index comes from time alone: pure-time `floor((after − Start)/step) + 1`, calendar the bounded search. `RemainingRepetitions = total − index`, and `index > total` returns "none". So every grid time at or before `after` is consumed whether it fired or not. In `R5/PT1H` fired at 03:30, the next is 04:00 with 1 remaining.
  - **No past due dates.** Both paths return the first index whose time is strictly greater than `after`.
    - Pure time: if `after` lies exactly on the grid, `index = n + 1`; if `after < Start`, `index = 1`.
    - Calendar: the loop only exits when `at(index) > after` and `at(index − 1) ≤ after`.
    - `ResolveFirst` passes `ctx.Now`; `Next` passes `max(now, fired.DueAt)`.
    - The grid is strictly increasing in k (months ≥ 1 or step ≥ 1 s by R25, with no negative parts), so this is the first occurrence after `after`.
  - **Bounded stepping.**
    - Pure-time intervals are pure arithmetic in `checked` long ticks, with overflow returning `false`.
    - Calendar intervals start from `elapsed / averageStep` (Gregorian mean month). That estimate is within a few indices of the answer, because month lengths deviate from the mean by a bounded number of days per k-step. The search then steps at most `MaxCalendarSteps = 1000` times.
    - Exhausted repetitions short-circuit before the grid time is found.

  `ResolveFirst` turns a failure into `TimerError` and returns `null` for an exhausted cycle. A boundary with an exhausted cycle schedules no job, but the activity starts and `BoundariesScheduled` is set (`BoundaryTimerSupport.Schedule`). The intermediate timer's `null` throws `InvalidOperationException`. That cannot happen, because `CheckCycleTimers` forbids cycles there. The review's probe (`R/2020-01-01/PT1S` → first due at now + 1 s) and the two-hour `R/PT1M` outage (one reminder, next on the grid) are both tests.
- **I2 / R48, token cap: ADDRESSED.**
  - The check sits in `LeaveVia` (`flows.Count > 1 && Tokens.Count + flows.Count − 1 > MaxTokensPerInstance`). It returns before any history, boundary cancellation or move, with one `TokenLimitExceeded` incident that resumes at `Leave`.
  - Every split path goes through `LeaveVia`: the generic `Leave`, `LeaveAlongAll` (fork and firing join) and `LeaveVia(token, flow)`. The last is single-flow, so it can never split.
  - The only other token creators are start (one token), sub-process entry (+1 per entry, bounded by model nesting depth per token, not a split), and non-interrupting boundary firings (one per `FireTimer`, exempt by ruling).
  - At a firing join, the over-cap case leaves the consumed tokens removed and their `ElementCompleted` recorded, while the firing token waits. Its retry re-runs the generic `Leave`, which on a parallel gateway (no conditions by validation) takes the same flows as `LeaveAlongAll`. History still pairs.
  - The review's 499-flow model now stays at ≤ 1000 tokens, and cancel takes 80 ms in total.
- **I3 / R49, variable validation: ADDRESSED.**
  - `IncomingVariables.Validate` is one iterative walk with an explicit stack. Enumerating a parsed object materializes it, so a duplicate key's `ArgumentException` becomes `InvalidVariables` with the JSON path. It also rejects non-finite `double`/`float` values and objects or arrays deeper than 32.
  - It runs before any clone on every live command that carries variables:
    - `StartInstance`: after the start event is resolved, before the command's variables are copied.
    - `CompleteUserTask` and `CompleteJob`: in `Resolve`, after the target is found.
    - `SetVariables`: in `Resolve`.
  - The remaining commands carry no variables: `FailJob` (only a message, now cut, M7), `FireTimer`, `RetryIncident` and `CancelInstance`. A stale `CompleteJob` skips validation and stays a no-op (R36/R39), which is consistent and disclosed.
  - Depth 32 leaves the stored JSON at depth 33, well under STJ's 64.
- **I4 / R50, history token ids, no re-activation: ADDRESSED.**
  - `HistoryRecorded` gains `Guid? TokenId`. Every element entry passes its token, a join completion passes the consumed token, and instance entries and `SetVariables` pass null.
  - The work queue carries `(Token, Entered)`. `RetryIncidentHandler` uses `EnterAgain(token, HadEntered(incident))`, so only `LoopLimitExceeded` tokens, which never entered, get their first activation. Node entries still count against the loop guard.
  - A retried token is the only queued item in its command, so it cannot be caught by the guard with `Entered = true`.
  - `CancelToken` shares `HadEntered`. A per-token pairing checker runs over the retry, join and expiry scenarios.
- **M1 (partial `${`): ADDRESSED.** `ValueTemplate.Parse` throws `ExpressionSyntaxException` at the index of `${` unless the whole value is one placeholder, which becomes `InvalidExpression`. `ReadCondition` keeps compiling non-placeholder text as an expression, so a condition holding `"${"` inside a string literal still works.
- **M2 (unknown/misplaced `ext:`): ADDRESSED.** `CheckExtensionAttributes` uses a per-element allow-list (`userTask`: assignee, candidateGroups, formKey; `serviceTask`: type, retries) and reports anything else as `InvalidAttribute`. Foreign namespaces are still ignored. See the Minor below.
- **M3 (retries range): ADDRESSED.** `ServiceTask.MinRetries = 1` and `MaxRetries = 100` are enforced in `ValueReader.ReadRetries`, and the message says what the number means.
- **M4 (expression on a timer start): ADDRESSED.** `ReadStartEvent` reports `InvalidTimer` for `timer.Value.IsExpression`.
- **M5 (wrong version): ADDRESSED.** `Execute` checks every token's `ElementId` against `definition.Nodes` and throws `ArgumentException("state")` before the status check and any clone. The invariant is in the parameter doc and in `CONTRACT.md` §1.
- **M6 (schema version, unknown members): ADDRESSED.** `SchemaVersion` defaults to 1 and is copied by `DeepClone`. The source-gen options have `UnmappedMemberHandling = Disallow` (top-level and nested members). `Deserialize` rejects any other version, and the variables' own keys stay data.
- **M7 (start history, error length): ADDRESSED.** `InstanceStarted.Data = {businessKey, startEventId, variables}`, with its own deep clone. `FailJob.ErrorMessage` is cut to `MaxErrorMessageLength = 4000` including the `…`, without splitting a surrogate pair: `keep = Max − 1`, then one less when `message[keep − 1]` is a high surrogate.
- **M8 (no incoming flow): ADDRESSED.** New `NoIncomingFlow`, which mirrors `NoOutgoingFlow`. It exempts start and boundary events, unsupported elements, ids with whitespace (already `InvalidAttribute`), and scopes with an all-blank `targetRef`. I checked the broad test-side `BpmnXml.WithIncomingFlows` helper the implementer flagged:
  - It only adds `auto-in-*` flows from a scope's own valid start event to same-scope nodes no flow enters.
  - It never targets start or boundary events and skips whitespace ids. So it cannot create `InvalidFlowConnection` or cross-scope `DanglingFlow` errors, and cannot remove the errors the rows assert.
  - The M8 rows themselves are parsed without it (`false` flag).
- **M9 (round-trip harness): ADDRESSED.** `RoundTripsState` is on by default. Every new state is `Deserialize(Serialize(…))`, and a stale command's input instance is kept as it is.
- **R52 (`CONTRACT.md`): ADDRESSED.** The file lists all eight caller duties from the ruling, the error taxonomy, the limits and the timer policy. `ProcessExecutor` has a `<remarks>` pointer to it. One inaccuracy is listed below.

### New Breakage in the Fix Diff

- Critical: none. Important: none.
- **Minor: the `CONTRACT.md` limits table overstates one outcome** (`src/Engine.Core/CONTRACT.md`, row `TimerCycle.MaxCalendarSteps`). The row says "The cycle stops (no further occurrence)". That is true only for rescheduling (`BoundaryTimerSupport.Next`). When a cycle's **first** occurrence cannot be computed, `TimerSpec.ResolveFirst` throws `OutsideTheCalendar`, which gives a `TimerError` incident on the activity. Plan 2's timer start events will meet this first-occurrence case. Fix: change the row to "first occurrence: `TimerError` / start not scheduled; later occurrences: the cycle stops".
- **Minor: `ext:` on an unsupported element gives a second error** (`ProcessReader.CheckExtensionAttributes`, called before the switch for every scope element). `<scriptTask id="x" ext:type="a"/>` gives `UnsupportedElement` and `InvalidAttribute` on `x`. Since Task 5 the rule has been that nothing about an unsupported element is validated further. Fix: skip the check in the `default` branch, or after `DeclareUnsupported`.

### Out-of-Scope Observations

- `IncomingVariables.Validate` descends only into `JsonObject` and `JsonArray` nodes. A `JsonValue` that wraps a CLR object, or a `JsonElement` of object kind (possible only through `JsonValue.Create` in code, never from `JsonNode.Parse`), is not walked, and could still fail later in `Serialize`. Plan 2 should build command variables with `JsonNode.Parse` only; the contract could say so.
- Tokens from non-interrupting boundary firings (exempt by R48) count toward the instance's tokens but are never refused. An endless `R/PT1S` reminder whose path waits accumulates one waiting token per firing. Past 1000, every later split in that instance raises `TokenLimitExceeded`. This is a consequence of the ruling, not a defect, but worth one sentence in `CONTRACT.md`.
- `TimerOccurrence` still carries the positional `Interval` beside the new `Cycle.Interval` (disclosed). Plan 2 should use `Cycle`.

### Verdict

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Ready to build Plan 2 on?** Yes. The four contract-level gaps are closed with tests that reproduce the original probes: cycle catch-up, unbounded tokens, unvalidated variables and unpairable history. The caller contract exists in one place. The three remaining items are documentation-level and can ride along with Plan 2's first task: the contract row, the `ext:` cascade, and the net10.0 retarget (R19).
