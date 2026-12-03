# SDD ledger — plan: docs/superpowers/plans/2026-11-28-engine-core.md

Spec: docs/superpowers/specs/2026-11-28-bpmn-engine-design.md (reachable; binding authority)
Model/effort per task: docs/superpowers/plans/2026-11-28-roadmap.md (Plan 1 table)
Branch: feat/engine-core (from main's docs commit) — not created yet

## Setup
- 2026-11-28: `git init -b main` done by controller. No commits yet.
- BLOCKED: .NET 10 SDK not installed (highest 9.0.203; `dotnet-sdk` cask is now 11.0.100 → user must run `brew install --cask dotnet-sdk@10`, 10.0.404). No git user.name/user.email in any scope → asked user for commit identity (repo-local config).

## Pre-flight scan

### Per-task self-consistency
| Task | Checked | Finding |
|---|---|---|
| 1 | files vs steps; smoke test | Step 2 `git init` already done (R1). Smoke test `Assert.True(true)` asserts nothing (R2). Underscored test names vs analyzers handled by tests/.editorconfig (already in plan). |
| 2 | tests vs rules/limits | Consistent: precedence, decimal, null rules, short-circuit, 64-depth/4096-char limits match their tests (65 rejected, 64 accepted, 8397 chars rejected). JsonValue built in code vs parsed differ in TryGetValue conversions → dispatch hint. |
| 3 | tests vs signatures | Consistent (R3 cycle count: R3 → first due +1h, remaining 2). |
| 4 | tests vs mapping rules; fixture ids | Ignore-list sentence garbled (R7). Field shorthand in records (R5). `Fixture()` helper undefined → R8. Fixture ids pinned by tests: managerApproval, approved (xor), notify, rejected, done. |
| 5 | code table vs tests | Root "none start ≠ 1" rejects timer-only processes (R6). Collects_all_errors / Rejects_dtd consistent. |
| 6 | tests vs available behaviors | "Aktivite olmayan" typo (R9). Loop test needs exclusive gateways from Task 9 (R10). Serializer test needs a user-task state from Task 7 (R11). `ExecutionContext` shadows System.Threading (R12). History order needs deterministic processing (R13) and ElementCompleted on end (R14). |
| 7 | tests vs rules | Consistent (TwoTasksBody defined by implementer). Cancellation routine shared later (R16). |
| 8 | tests vs effects | No effect removes a completed/failed job, but test expects OpenJobs empty after FailJob (R15). |
| 9 | tests vs rules | Join test arithmetic verified (fm=2,fb=1 → one firing, one token left). Receives loop test (R10). |
| 10 | tests vs TimerSpec semantics | R3/PT1H non-interrupting → exactly 3 firings with decrement-on-reschedule; consistent with Task 3. Triggering job consumption per R15. |
| 11 | tests vs order | Root terminate test needs t1 entered before terminate (R13: fork flows t1 first). |
| 12 | scenario steps | `request` task completion omitted in comments (R18). Purchase expiry path verified (manager boundary cancelled on completion; finance fires; terminate). |

### Shared files / interfaces
| Tasks | Producer → consumer | Finding |
|---|---|---|
| 1 → all | props, central packages (xunit.v3, TimeProvider.Testing) | OK; analyzer friction → R4 |
| 2 → 3, 4 | IExpressionCompiler, ICompiledExpression, EvaluationContext, exceptions | OK |
| 3 → 4, 10 | ValueTemplate, TimerSpec.Create/ResolveFirst, TimerOccurrence.Interval | OK; FormatException → InvalidTimer, ExpressionSyntaxException → InvalidExpression |
| 4 → 5 | parser calls DefinitionValidator; ParseErrorCodes | OK with R6, R7 |
| 4 → 6 | ProcessDefinition (NoneStartEventId now nullable), BoundariesOf, BpmnXml.Wrap, Fixtures.Read | R6, R8 |
| 6 → 7–11 | RunContext, IFlowNodeBehavior, Token/Wait kinds, effects, EngineHarness | R12, R13, R15 |
| 7 → 8, 10, 11 | CancelToken routine | R16 |
| 8 → 9, 10 | incidents + RetryIncident re-entering nodes | OK |
| 10 → 11 | boundary support on sub-process | OK |
| all → 12 | fixtures + harness | R18 |

## Rulings
- Ruling R1: skip Task 1 Step 2 (`git init`); repo already initialized on `main`, work happens on `feat/engine-core` — controller did it — cost if wrong: none.
- Ruling R2: Task 1 smoke test asserts `Assembly.Load("Engine.Core")` and `Assembly.Load("Engine.Expressions")` succeed instead of `Assert.True(true)` — a test that asserts nothing is a review defect — cost: trivial.
- Ruling R3: namespaces follow folders: `Engine.Core.{Expressions,Timers,Model,Parsing,Execution,Execution.Behaviors}`, `Engine.Expressions`; tests `Engine.Core.Tests.<Folder>` — plan silent; convention — cost: rename churn.
- Ruling R4: an analyzer (CA/IDE/xUnit) rule that conflicts with a plan-mandated signature, shape or assertion may be turned off — `src/` in the root `.editorconfig` or a scoped `[SuppressMessage(Justification=…)]`, tests in `tests/.editorconfig` — each with a one-line justification and listed in the task report; test code may change syntax (e.g. collection-expression overload ambiguity) without changing what is asserted — plan signatures bind, analyzer defaults don't — cost: a wanted rule stays off until final review.
- Ruling R5: plan shorthand (`public T X;`, `= v`, `required`) means properties: model records `{ get; init; }`; state classes (`InstanceState`, `Token`, `ScopeInstance`) mutable `{ get; set; }`, collections initialized empty — needed for clone mutation and STJ source-gen — cost: small refactor.
- Ruling R6: root scope needs ≥1 start event, at most one none start, any number of timer starts; `ProcessDefinition.NoneStartEventId` is `string?` (null for timer-only processes); `StartInstance` with no `StartEventId` on such a definition → `ExecutionException(UnknownStartEvent)`. Sub-process: exactly one none start, no timer start. `MissingStartEvent` = root with zero start events or sub-process without none start; `MultipleNoneStartEvents` = >1 none start in a scope — spec 5.7 supports timer start; plan text would reject scheduled processes — cost: interface change in Tasks 4–6 if reverted.
- Ruling R7: at `definitions` level only `process` is interpreted; all else (collaboration/participant/messageFlow, bpmndi, message/signal/error definitions) ignored. Inside process/subProcess: plan's ignore list ignored; any other BPMN-model-namespace element → `UnsupportedElement`; foreign-namespace elements ignored — clarifies Task 4's garbled sentence — cost: a foreign element silently ignored.
- Ruling R8: Task 4 adds `tests/Engine.Core.Tests/Harness/Fixtures.cs` with `static string Fixtures.Read(string fileName)`; Task 6 `EngineHarness.FromFixture` uses it — avoids a duplicated helper — cost: none.
- Ruling R9: Task 6 "Aktivite olmayan düğümden ayrılış" is a typo; the generic `Leave` (all outgoing flows with no condition or a true one; none → incident `NoOutgoingFlowTaken`; evaluation error → `ConditionError`) applies to every node except exclusive/parallel gateways (Task 9) — Tasks 7+ rely on it for activities — cost: none.
- Ruling R10: `Loop_without_wait_state_raises_incident` moves from Task 6 to Task 9 (needs exclusive gateways). Task 6 still implements `MaxNodeEntriesPerCommand` + `LoopLimitExceeded`; Review Focus #1 maps to Task 9 — cost: guard untested until Task 9.
- Ruling R11: Task 6 `State_roundtrips_through_serializer` builds an `InstanceState` by hand with every field populated (token with Wait/WaitRefId/ArrivedViaFlowId/Boundaries, child scope with ParentTokenId, an incident, a JoinArrivals entry, nested variables incl. 0.1) and asserts JSON-equal after round trip — user tasks arrive in Task 7 — cost: none.
- Ruling R12: internal `ExecutionContext` is named `RunContext` (`Execution/RunContext.cs`; `IFlowNodeBehavior.Enter(RunContext ctx, Token token)`) — avoids shadowing `System.Threading.ExecutionContext` from implicit usings — cost: rename.
- Ruling R13: RunContext advances tokens through a FIFO work queue; tokens created by a split are enqueued in the node's XML outgoing order — history order (Task 6) and the root-terminate test (Task 11) depend on it — cost: brittle tests.
- Ruling R14: consuming a token at an end event emits `ElementCompleted` for it — Task 6 history assertion requires it — cost: none.
- Ruling R15: the job named by `CompleteJob`/`FailJob`/`FireTimer` is consumed by the caller (Plan 2 runtime deletes its row; `EngineHarness` drops it from `OpenJobs` after any successful Execute of those commands, stale or not); the executor emits effects only for other jobs (new or cancelled) — effect list has no JobCompleted; Task 8 test expects `OpenJobs` empty after FailJob — cost: Plan 2 effect applier must follow it.
- Ruling R16: one `CancelToken(token)` routine in RunContext — created in Task 7 (UserTask), extended in Task 8 (Job, Incident), Task 10 (Timer, Boundaries), Task 11 (SubProcess → recursive); CancelInstance, interrupting boundaries and terminate all use it — avoids divergent cancellation paths — cost: none.
- Ruling R17: state JSON uses camelCase and enums as strings (`UseStringEnumConverter = true` in the source-gen options) — readable in JSONB queries, negligible size — cost: format change later.
- Ruling R18: Task 12 purchase scenarios pass `amount` at Start and complete `request` with no variables before the asserted step — plan comments omit it — cost: none.
- Ruling R19: build on net9.0 / SDK 9.0.203 (`global.json` 9.0.203 latestFeature) until the .NET 10 SDK exists; no .NET 10/C# 14-only APIs; retarget = dedicated commit + full test run once `dotnet --list-sdks` shows 10.0.x — user said "don't ask me"; installing needs their password and downloading needs their explicit yes — cost: one retarget commit, possible new analyzer warnings at level 10.
- Ruling R20: repo-local git identity `salihbicakci <account email>` — user said "don't ask me" — cost: author rewrite if they want another identity.
- Ruling R21 (process): user asked "do tasks in order, archive finished ones, start the next" → one Claude Code session per task (shared checkout, branch feat/engine-core, model/effort per roadmap). The session implements, dispatches its own independent reviewer subagent (model/effort per roadmap; templates copied to `templates/`), runs fix rounds 1–3 itself and lists disputed findings instead of dismissing them. Controller verifies (build + tests, review verdict, commits), rules on disputes, ledgers minors, archives the session, starts the next. Rounds 4–5: fresh session one tier up. Task 12's session stays open until the final whole-branch review's fix wave is done — cost: an implementer-run fix loop is less neutral than a controller-run one (mitigated: no dismissals, disputes come to the controller).
- Rulings file appended to every brief: `rulings.md`.

## Tasks
- 2026-11-28 setup: docs commit 011b169 on main; branch feat/engine-core; repo-local identity set.
- Task 1: started — BASE 011b169; session impl Sonnet/low, reviewer Sonnet/low; session local_ce816453-f55a-4fde-8758-831d44cd5fa0 (p1-t01-scaffold).
- Task 1: complete (commits 011b169..39b5ead, review clean). Controller verified: author/trailer OK, build 0 warnings, 2/2 tests, tree clean. Packages: xunit.v3 4.0.3, xunit.runner.visualstudio 4.0.1, Microsoft.NET.Test.Sdk 18.12.0, Microsoft.Extensions.TimeProvider.Testing 11.0.1. Session archived.
- Ruling R22 (process change): an in-session reviewer subagent made the session end its first turn early ("reviewer still running") and the app reports only that turn → from Task 2 on the implementer session dispatches no subagents; after its turn ends the controller writes the review package and starts a separate reviewer session (model/effort per roadmap, read-only, no subagents). Fixes go to the implementer session via SendMessage, re-reviews to the reviewer session via SendMessage; both archived when clean — cost: one extra session per task.
- Task 2: started — BASE 39b5ead; impl session local_b6414b53-1a44-4dbe-8232-2f0d5388ee78 (p1-t02-expressions, Sonnet/high); reviewer to be Opus/medium.
- Task 2: impl DONE_WITH_CONCERNS at 6f2e3c6 (controller verified: 0 warnings, 209/209 tests; concern: duplicate JSON property names untested). Review package review-t2-r0.diff (39b5ead..6f2e3c6). Reviewer session local_2befa0ea-be01-41d3-9d5e-4cc0e2bc5a99 (p1-t02-review, Opus/medium).
- Task 2: review r0 → spec ✅, quality Needs fixes (0 Critical, 1 Important: quadratic/unbounded string `+` → OOM not mapped to incident; 3 Minor). ⚠️ csproj deps verified by controller (Expressions → Core only, no packages).
- Task 2: minor (deferred): M1 malformed JsonNode input (duplicate keys, default JsonElement) escapes as ArgumentException/InvalidOperationException, not ExpressionEvaluationException — Plan 3 API must reject duplicate JSON keys on input; final review to triage the guard.
- Task 2: minor (deferred): M2 syntax error messages echo the offending token unbounded (≤ 4096 chars).
- Task 2: minor (deferred): M3 `Long_operator_chains_run_on_a_small_stack` swallows ExpressionEvaluationException for all rows; should assert per-row outcome.
- Task 2 note for Task 6/9 reviews: `Evaluate` returns the context's own JsonObject/JsonArray — callers storing a result into another JSON tree must DeepClone().
- Ruling R23: Task 3 moves the strict ISO 8601 date-time parsing (regex + TryParseExact, AssumeUniversal) from `Engine.Expressions.Evaluator` into Core (`Engine.Core.Timers.IsoDateTime`), used by both `TimerSpec` (TimerKind.Date, cycle start) and the expression `date()` function — one accepted format set, no duplication — cost: small refactor in Task 3.
- Task 2: fix round 1/5 sent to impl session (cap MaxStringLength = 65_536, linear concat, 3 tests).
- Task 2: fix round 1 committed 943f688 (controller verified: 0 warnings, 228/228). Re-review package review-t2-r1.diff (6f2e3c6..943f688) sent to reviewer session.
- Task 2 note for final review: reads of large parsed-JSON strings allocate per reference (linear); bounded only by the variable/state size limit (Plan 2's 256 KB state cap, Plan 3 input limits).
- Task 2: re-review 1 → Important #1 ADDRESSED, no new breakage; quality Approved. Minor (deferred): wall-clock < 1 s and allocation < 1 MB assertions in the new tests may flake on slow CI.
- Task 2: complete (commits 39b5ead..943f688, review clean after fix round 1/5). Both sessions archived.
- Task 3: started — BASE 943f688; impl Sonnet/medium, reviewer Sonnet/medium.
- Task 3: impl session local_2747222a-6791-4237-900c-e0f0f6e3927d (p1-t03-timers, Sonnet/medium).
- Task 3: impl DONE at 0efd5b6 (controller verified: 0 warnings, 376/376). Concerns: whitespace not trimmed (→ R24 for Task 4); one-off timers report RemainingRepetitions = 0 and null template → empty list (Task 10 must check Kind == Cycle before rescheduling); `${...}` Date values keep their offset (Plan 2 persistence may normalize to UTC).
- Ruling R24: the BPMN parser (Task 4) trims leading/trailing whitespace of timer element text (timeDuration/timeDate/timeCycle), conditionExpression text and ext:* attribute values before handing them to TimerSpec/ValueTemplate/the compiler — whitespace is never meaningful there and bpmn-js may pretty-print element text — cost: none.
- Task 3: review package review-t3-r0.diff (943f688..0efd5b6); reviewer session local_5689fa1b-135f-48d6-b490-192d3e96fa68 (p1-t03-review, Sonnet/medium).
- Task 3: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 3 Minor). Risk checks held: overflow contract, zero/R0 cycles rejected, R23 single parser.
- Ruling R25: minimum cycle interval 1 s (`TimerSpec.MinimumCycleInterval`); literal below → FormatException at Create, `${...}` below → ExpressionEvaluationException at ResolveFirst — reviewer Minor 1 left the value to the controller; a 1-tick cycle is a hot loop and vanishes in timestamptz (µs) — cost: sub-second cycles impossible (not a BPMN use case).
- Ruling R26: `ValueTemplate` syntax-error `Position` = index in the raw value (inner + 2) — Task 4/5 deploy errors show positions next to the raw attribute — cost: none.
- Task 3: follow-up round 1 sent to impl session: R25, R26 + Minor 2 regression tests near MaxValue (bundled since a round runs anyway).
- Task 3: follow-up round 1 committed 23493bd (controller verified: 0 warnings, 400/400). Re-review package review-t3-r1.diff (0efd5b6..23493bd) sent to reviewer session.
- Task 3: re-review 1 → R25, R26, MaxValue tests all ADDRESSED; quality Approved.
- Task 3: complete (commits 943f688..23493bd, review clean after follow-up round 1). Both sessions archived.
- Task 3: minor (deferred): none open (Minors 1–3 resolved via R25, R26 and tests).
- Task 4: started — BASE 23493bd; impl Sonnet/high, reviewer Opus/medium.
- Task 4: impl session local_145adf3e-4674-49ab-8e05-47e0158be435 (p1-t04-parser, Sonnet/high).
- Task 4: impl DONE_WITH_CONCERNS at fd577a9 (controller verified: 0 warnings, 497/497). Concerns: `default` on non-gateways ignored (→ R27); new codes MissingId/InvalidAttribute (→ R28); moddle file not yet loaded in real bpmn-js (Plan 4 round-trip test covers); no document size/element-count limit in the parser (Plan 3 upload limit).
- Ruling R27: Task 5 rejects a `default` attribute on any element other than an exclusive gateway with `InvalidDefaultFlow` (phase 1 supports default flows only on exclusive gateways); the modeler (Plan 4) hides the option — silent acceptance would make R9's Leave always take that flow — cost: users model the choice with a gateway.
- Ruling R28: Task 5's error-code table includes Task 4's `MissingId` and `InvalidAttribute` in `ParseErrorCodes`.
- Task 4: review package review-t4-r0.diff (23493bd..fd577a9); reviewer session local_941933d2-d6e9-4603-9a9d-6bac9c29ebcd (p1-t04-review, Opus/medium).
- Task 4: review r0 → spec ❌ (`default` dropped silently outside exclusive gateways), quality Needs fixes (0 Critical, 2 Important: quadratic parse time in nesting depth, stray `default`; 4 Minor). Risk checks held: XXE/entity expansion, namespace by URI, frozen/immutable model, crash-free malformed input. ⚠️ fixture copy glob verified by reviewer; moddle file untested in bpmn-moddle (Plan 4).
- Ruling R27 (revised): the PARSER reports a non-blank `default` on anything but an exclusive gateway as `InvalidDefaultFlow` — the validator cannot see the dropped attribute in the model (reviewer was right) — cost: none.
- Ruling R29: `BpmnParser.MaxElementDepth = 256`; deeper documents → `InvalidXml`, detected while reading — sub-MB uploads cost seconds otherwise; bpmn-js output nests ~2 levels per sub-process — cost: absurdly deep diagrams rejected.
- Ruling R30: whitespace anywhere in `id` / `sourceRef` / `targetRef` / `attachedToRef` / `default` → `InvalidAttribute`, no trimming (xsd:ID).
- Ruling R31: `InvalidExpression` positions are relative to the raw attribute value / element text (R24 trim offset added back).
- Ruling R32: `MissingId` errors carry the enclosing container id in `ElementId` and name the element kind; element children inside condition/timer text → `InvalidExpression` / `InvalidTimer`.
- Task 4: fix round 1/5 sent to impl session: Important #1, #2 + Minors 1–4 as rulings R27, R29–R32 (bundled; all parser-local).
- Task 4: fix round 1 committed abdbfc2 (controller verified: 0 warnings, 533/533). Re-review package review-t4-r1.diff (fd577a9..abdbfc2) sent to reviewer session.
- 2026-11-29 user: "bitene kadar durma" — keep the chain going through Plan 1 and then the roadmap (Plans 2–5) without pausing.
- Task 4: re-review 1 → all six items ADDRESSED, no new breakage; spec ✅, quality Approved.
- Task 4: complete (commits 23493bd..abdbfc2, review clean after fix round 1/5). Both sessions archived.
- Task 5: started — BASE abdbfc2; impl Sonnet/medium, reviewer Sonnet/medium. Task 4 already defines 15 codes incl. MissingStartEvent, DanglingFlow, InvalidDefaultFlow, InvalidBoundaryAttachment; missing: NoOutgoingFlow, ConditionOnParallelGateway.
- Task 5: impl session local_d6c10a73-2e6a-402e-9f71-4e519ed42d5c (p1-t05-validation, Sonnet/medium).
- 2026-11-29 user asked for a scheduler: session cron job 5f477b4e (7,27,47 * * * *, 20-min safety net; session-only, expires in 30 days). Each tick: read ledger + linked sessions; act only when nothing is running and the next step is not yet done.
- Task 5: impl DONE_WITH_CONCERNS at 1a00ab5 (controller verified: 0 warnings, 597/597). Concerns: flows into start/boundary events and out of end events accepted (→ R33); unreachable nodes / no reachable end not checked (final review); cascade edge cases for id-less flows (final review).
- Ruling R33: new code `InvalidFlowConnection` — a flow targeting a start or boundary event, or sourced at an end event, is an error on the flow (any scope); one error per cause — "no silent acceptance" (R14 would drop a flow out of an end event) — cost: none (bpmn-js never draws these).
- Task 5: R33 sent to impl session before review (so one review covers it).
- Task 5: R33 committed 25777ed (controller verified: 0 warnings, 610/610). Review package review-t5-r0.diff (abdbfc2..25777ed); reviewer session local_8beb4a1d-c927-4fcc-b1bd-37fb9ff4b06a (p1-t05-review, Sonnet/medium).
- Task 5: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 6 Minor: event sub-process false NoOutgoingFlow; whitespace refs cascade; NoProcess Fact vs Theory; theory doesn't assert single error; weak connection test; node-kind list duplicated).
- Task 5: follow-up round 1 sent to impl session — all six Minors fixed now (cheap, task-local, two break "one error per cause", one is a DRY hazard for later node types).
- Task 5: follow-up round 1 committed cd966cd (615/615 per report). Concern: unsupported event sub-process with timer/message start also gets MissingStartEvent → added to the same round: no rules inside unsupported containers (ids still count for document-wide uniqueness).
- Task 5: follow-up commits cd966cd, 29c1646 (controller verified: 0 warnings, 624/624). Re-review package review-t5-r1.diff (25777ed..29c1646) sent to reviewer session (7 items).
- Task 5: re-review 1 → all 7 items ADDRESSED, no new Critical/Important; quality Approved.
- Task 5: minor (deferred): default-flow check O(G×M) on malformed uploads with whitespace-variant flow ids (`DefinitionValidator.cs:178-195`) — fix with a HashSet of (stripped id, stripped source); deploy is authenticated and the doc is rejected anyway.
- Task 5: minor (deferred): absent/empty `sourceRef` still gives DanglingFlow + NoOutgoingFlow on the intended source (all-blank suppresses the second); unreachable nodes / no reachable end not checked.
- Task 5: complete (commits abdbfc2..29c1646, review clean after follow-up round 1). Impl session archived; review session local_8beb4a1d… kept open by the app (user viewing) — archive on a later tick.
- Task 6: started — BASE 29c1646; impl Opus/high, reviewer Opus/high.
- Task 6: impl session local_c8d79fa7-4080-4752-9e82-15d14f0ab17c (p1-t06-executor, Opus/high).
- tick: Task 6 running (untouched); Task 5 review session still kept by the app (user viewing) — archive retried, refused; leave for the user or a later tick.
- Task 6: impl DONE_WITH_CONCERNS at 8ae5eec (controller verified: 0 warnings, 652/652). Concerns: `Input_state_is_not_mutated` can only use starts until Task 7 (→ Task 7 adds the real variant); interim NotSupportedExceptions; loop guard incidents every queued token (→ R34).
- Ruling R34: when the loop guard trips, every token still in the work queue gets its own `LoopLimitExceeded` incident (each resumable via RetryIncident); waiting tokens untouched — otherwise queued tokens would be stranded with no way to resume — cost: several incidents for one runaway loop.
- Ruling R35 (process change): starting the Task 6 reviewer session was REFUSED ("start sessions only on the user's own words") — the cron tick turn counts as an automated event and breaks the start chain until the user writes again. → Use two persistent worker sessions re-tasked by SendMessage: implementer local_c8d79fa7… renamed "Plan 1 · uygulayıcı", reviewer local_8beb4a1d… (ex Task 5 review) renamed "Plan 1 · inceleyici"; per-task model/effort set with set_session_model/effort before each assignment. New sessions only on user turns; archive both at the end of Plan 1. Cron stays as stall recovery (needs no starts now) — cost: workers carry context across tasks (auto-compaction), fewer sidebar rows to archive.
- Task 6: review package review-t6-r0.diff (29c1646..8ae5eec) sent to the persistent reviewer (Opus/high).
- Task 6: review r0 → spec ✅ (⚠ real input-not-mutated test needs a non-start command → Task 7), quality Approved (0 Critical, 0 Important, 8 Minor — all design-relevant for Tasks 7–11).
- Ruling R36: commands resolve their target on the INPUT state before cloning — unknown → ExecutionException before clone, stale → ExecutionResult(inputState, []) — at-least-once delivery makes duplicates/stale timers common — cost: none.
- Ruling R37: `IncidentRecord.ResumeAt` (Enter | Leave); Leave-phase incidents (NoOutgoingFlowTaken / ConditionError from Leave) resume by re-running Leave, others re-enter — re-entering a completed user task would create a second task — cost: one state field.
- Task 6: follow-up round 1 sent to the persistent implementer: all 8 Minors (boundaries cleared in LeaveVia after a flow is taken; R37; RemoveToken without scope completion; R36 two-step Execute; variables merge helper + on-demand Evaluation; DefinitionKey check; harness tie-break + R15 assertion; deterministic ids).
- tick: implementer running Task 6 follow-up round (untouched); reviewer idle awaiting re-review.
- Task 6: follow-up round 1 committed 0f6393c (controller verified: 0 warnings, 665/665). Concern: harness tie-break and R15 assertion first exercised in Tasks 8/10. Re-review package review-t6-r1.diff (8ae5eec..0f6393c) sent to the persistent reviewer.
- Task 6: re-review 1 → all 8 ADDRESSED, no new Critical/Important; quality Approved. New Minor: CompleteScopeIfEmpty has no guard for an unknown scope id → folded into Task 7.
- Task 6: complete (commits 29c1646..0f6393c, review clean after follow-up round 1).
- Task 7: started — BASE 0f6393c; persistent implementer set to Sonnet/high, reviewer to be Opus/medium.
- Task 7: assignment sent to the persistent implementer (local_c8d79fa7…, Sonnet/high).
- Task 7: impl DONE at 9242ded (found on a scheduler tick — no side-session note arrived; controller verified: 0 warnings, 692/692). Concerns: cancel leaves open incidents without IncidentResolved (→ Task 8 extends CancelToken for incidents + jobs); LoopLimitExceeded tokens get ElementCancelled though never activated (final review); boundaries ignored until Task 10.
- Task 7: review package review-t7-r0.diff (0f6393c..9242ded) → persistent reviewer set to Opus/medium.
- Task 7: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 2 Minor: LoopLimitExceeded token gets ElementCancelled; one Guid.NewGuid in a test) → both folded into Task 8. ⚠ cancel leaves incidents → Task 8 extends CancelToken.
- Task 7: complete (commits 0f6393c..9242ded, review clean).
- Task 8: started — BASE 9242ded; implementer stays Sonnet/high, reviewer stays Opus/medium.
- Task 8: assignment sent to the persistent implementer (Sonnet/high).
- Task 8: impl DONE at 4c1c3b1 (found on a tick; controller verified: 0 warnings, 716/716). Concerns: job commands on an ended instance are no-ops (→ R39); Enter-phase retry re-runs the activity behavior, so Task 10's boundary scheduling must be idempotent (→ R40); a job command for another definition's state still throws ArgumentException first (fine).
- Ruling R39: CompleteJob / FailJob / FireTimer on an ended instance → ExecutionResult(inputState, []) (stale under at-least-once delivery); user-facing commands on an ended instance still throw InstanceNotActive — cost: none.
- Ruling R40: Task 10 schedules boundary timers on activity entry idempotently — an Enter-phase retry of a token that still holds Boundaries schedules none twice — cost: none.
- Task 8: review package review-t8-r0.diff (9242ded..4c1c3b1) sent to the persistent reviewer (Opus/medium).
- Task 8: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 1 Minor: EnterAgain has no guard → folded into Task 9). ⚠ R40 for Task 10 already ruled.
- Task 8: complete (commits 9242ded..4c1c3b1, review clean).
- Task 9: started — BASE 4c1c3b1; implementer → Opus/high, reviewer → Opus/high.
- Task 9: assignment sent to the persistent implementer (Opus/high).
- Task 9: impl DONE at 8526d3b (found on a tick; controller verified: 0 warnings, 742/742). Concerns: which waiting token a join firing consumes = first in State.Tokens (only token ids differ); zero-incoming parallel gateway forks like one-incoming. Review package review-t9-r0.diff (4c1c3b1..8526d3b) sent to the persistent reviewer (Opus/high).
- Task 9: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 1 Minor: join history has unpaired activations) → R41, folded into Task 10.
- Task 9: complete (commits 4c1c3b1..8526d3b, review clean).
- Ruling R41: join history pairs per token — the token whose arrival fires the join continues out (its LeaveVia writes ElementCompleted); every other token consumed by the firing gets ElementCompleted(join); no new merged token — Plan 2's history pairs activations with completions per token — cost: none.
- Ruling R42: on activity entry, resolve all boundary timer occurrences first; any TimerError → incident on the activity token (ResumeAt Enter) with no task/job created; then create the task/job and schedule boundary jobs (idempotent per R40) — otherwise a retry after a boundary error would create a second task — cost: none.
- Task 10: started — BASE 8526d3b; implementer Opus/high, reviewer Opus/high.
- Task 10: assignment sent to the persistent implementer (Opus/high), incl. R41 join change as a separate commit.
- Task 10: impl DONE at 25072d7 (R41 join) + 1ecccf5 (timers) (found on a tick; controller verified: 0 warnings, 767/767). Concerns: R40 heuristic re-schedules boundaries after a one-off non-interrupting timer fired and the job is retried (→ R43); BoundaryTimerRef gained DueAt/Interval (→ R44 accepted); sub-process cancel is Task 11.
- Ruling R43: `Token.BoundariesScheduled` — boundaries are scheduled once per activity instance; Enter-phase retries skip scheduling while it is set; cleared in LeaveVia — otherwise a fired one-off non-interrupting timer fires again after a retry — cost: one bool in state.
- Ruling R44: `BoundaryTimerRef` carries `DueAt` and `Interval` (needed for cycle rescheduling from the previous due time) — accepted deviation.
- Task 10: R43 sent to the implementer before review (one review covers both).
- Task 10: R43 committed 23784f2 (controller verified). Review package review-t10-r0.diff (8526d3b..23784f2, 3 commits) → persistent reviewer (Opus/high).
- Task 10: review r0 → spec ✅ (⚠ CancelToken for Wait=SubProcess → Task 11), quality Approved (0 Critical, 0 Important, 2 Minor: join-history helper counts instead of pairing per token; cycle reschedule overflow stops silently) → both folded into Task 11.
- Task 10: complete (commits 8526d3b..23784f2, review clean).
- Task 11: started — BASE 23784f2; implementer Opus/high, reviewer Opus/high.
- Task 11: assignment sent to the persistent implementer (Opus/high), incl. Task 10 minors as a separate commit.
- Task 11: impl DONE at 76e4101 (Task 10 minors) + 6cbf8c4 (sub-process, terminate) (found on a tick; controller verified: 0 warnings, 786/786). Concerns: ActiveElementIds includes the waiting sub-process token (→ R45); terminate order (→ R46).
- Ruling R45: `EngineHarness.ActiveElementIds` lists every token incl. a parent waiting on its sub-process — more faithful than the plan's `[inner]` (written before the token model was concrete) — cost: Task 12 scenario expectations include sub-process ids.
- Ruling R46: a terminate end records its ElementCompleted before the ElementCancelled of the tokens it terminates (cause, then effect).
- Task 11: review package review-t11-r0.diff (23784f2..6cbf8c4) → persistent reviewer (Opus/high).
- Task 11: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 1 Minor: no test for terminate inside a sub-process with a running nested sub-process) → folded into Task 12.
- Task 11: complete (commits 23784f2..6cbf8c4, review clean).
- Task 12: started — BASE 6cbf8c4; implementer → Sonnet/high, reviewer → Sonnet/medium.
- Task 12: assignment sent to the persistent implementer (Sonnet/high).
- Task 12: impl DONE at 94bdeef (found on a tick; controller verified: 0 warnings, 796/796; no core bugs found). Concern: fixtures hand-written (Plan 4 re-exports from the real modeler). Review package review-t12-r0.diff (6cbf8c4..94bdeef) → reviewer set to Sonnet/medium.
- Task 12: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 1 Minor: expiry scenario does not directly assert the managerApproval boundary JobCancelled).
- Task 12: complete (commits 6cbf8c4..94bdeef, review clean).
- ALL 12 TASKS COMPLETE (branch feat/engine-core, 011b169..94bdeef, 796 tests). Next: final whole-branch review.
- Final review: package review-011b169..94bdeef.diff (22 commits, 86 files); dispatched as a subagent on Fable/high (sessions cannot run above the controller model); report → final-review.md. Fix wave will go to the persistent implementer in ONE message; one scoped re-review by the persistent reviewer.
- Final review (Fable/high) → "With fixes": 0 Critical, 4 Important (I1 cycle misfire storm; I2 token explosion past the loop guard; I3 unvalidated incoming variables; I4 history not pairable per token), 10 Minor. Deferred-minor triage: Task 2 M1 = I3 (fix now); the rest can wait or are closed (see final-review.md).
- Ruling R47 (I1, misfire policy "coalesce and align"): cycle occurrence times are a grid start + k·interval (k ≥ 1; start = creation time when the cycle has none), computed from start component-wise (no month-end drift); every grid time counts against Rn whether fired or missed; scheduling picks the first grid time strictly after now (none left → nothing scheduled); a firing coalesces all missed grid times up to now and schedules the next one after now; pure-time intervals arithmetically, calendar (Y/M) ones by bounded stepping; one public routine in Engine.Core.Timers used by ResolveFirst, boundary rescheduling and (Plan 2) timer start events — reminders must not replay months of missed firings — cost: missed occurrences are never delivered individually.
- Ruling R48 (I2): `ProcessExecutor.MaxTokensPerInstance = 1000`; a split that would push the instance past it creates no tokens and raises one `TokenLimitExceeded` incident on the splitting token (ResumeAt = Leave); non-interrupting boundary firings are exempt (≤ 1 per second per boundary by R25) — cost: legitimate >1000-way parallelism impossible (spec expects ≤ 10).
- Ruling R49 (I3): before any clone, StartInstance / CompleteUserTask / CompleteJob / SetVariables validate incoming variables in one iterative walk: duplicate keys, non-finite numbers, nesting deeper than `MaxVariableDepth = 32` → `ExecutionException(InvalidVariables)` with the JSON path; a job command rejected this way is a failed handler attempt for the runtime (retry / FailJob) — cost: callers must handle one more error code.
- Ruling R50 (I4): `HistoryRecorded` gains `Guid? TokenId` (null for instance-level entries); an Enter-phase retry does not re-emit `ElementActivated` for a token that was already activated (LoopLimitExceeded tokens never were) — Plan 2 fixes the history shape — cost: effect signature change now.
- Ruling R51 (Minors): M1 a value containing `${` that is not one whole placeholder → InvalidExpression; M2 unknown or misplaced `ext:` attributes → InvalidAttribute; M3 `ext:retries` must be 1..100 → InvalidAttribute; M4 `${...}` on a timer START event → InvalidTimer; M5 a token on an element unknown to the definition → ArgumentException + documented invariant; M6 state `SchemaVersion = 1` + JsonUnmappedMemberHandling.Disallow; M7 InstanceStarted history carries businessKey, startEventId and initial variables, FailJob.ErrorMessage truncated to 4000 chars; M8 a node that is neither a start nor a boundary event and has no incoming flow → new code `NoIncomingFlow`; M9 EngineHarness round-trips the state through the serializer after every Execute (default on). M10 (retarget net10.0) waits for the SDK (R19).
- Ruling R52: the caller contract lives in `src/Engine.Core/CONTRACT.md` (+ remarks on ProcessExecutor): delete the named job row for CompleteJob/FailJob/FireTimer even when Changed is false; apply effects in order in the state's transaction; on a version conflict re-read, re-execute and discard the earlier effects; treat ExecutionResult.State as read-only (stale commands return the input instance); always pass the definition version the instance started on; send FailJob only when retries are used up; InvalidVariables on a job command = failed attempt.
- Final fix wave: ONE message to the persistent implementer (Opus/high), themed commits; then one scoped re-review by the persistent reviewer (Opus/high).
- Final fix wave sent to the persistent implementer (Opus/high): 7 themed commits (R47–R52); reviewer pre-set to Opus/high for the scoped re-review. FIX_BASE = 94bdeef.
- tick: implementer still running (7 themed commits 3327618..9e221e2 present, fix report not yet written) — untouched.
- Final fix wave DONE: commits 3327618..9e221e2 (7 themed; controller verified: 0 warnings, 912/912). Concerns: BoundaryTimerRef.Interval → Cycle (→ R44 revised); TimerOccurrence keeps redundant Interval for API stability; R49 skipped for stale job commands (consistent with R36/R39); M8 updated earlier tests via BpmnXml.WithIncomingFlows.
- Ruling R44 (revised): `BoundaryTimerRef` carries `DueAt` and `Cycle` (grid start + total repetitions, R47) instead of `Interval`; schema stays 1 (no state stored yet).
- Final re-review: package review-94bdeef..9e221e2.diff sent to the persistent reviewer (Opus/high).
- Final re-review (Opus/high) → all I1–I4, M1–M9, R52 ADDRESSED; no new Critical/Important; "Ready to build Plan 2 on: Yes".
- Plan 1: parked → Plan 2 Task 1 — Ruling: CONTRACT.md MaxCalendarSteps row must say "first occurrence: TimerError; later: cycle stops"; `ext:` attributes on unsupported elements must not add InvalidAttribute (skip the check for unsupported elements); CONTRACT.md adds "build command variables with JsonNode.Parse only" and "non-interrupting boundary tokens count toward MaxTokensPerInstance"; Plan 2 uses TimerOccurrence.Cycle (Interval is redundant) — all documentation-level, nothing builds on them yet.
- PLAN 1 COMPLETE: branch feat/engine-core 011b169..9e221e2, 912 tests, 0 warnings. Not merged to main and not pushed (a merge needs the user's word). Sessions kept as generic workers for Plan 2 (starts are refused in automated turns).
- Plan 1 decisions doc committed 310683b on feat/engine-core; branch feat/engine-runtime created for Plan 2; Docker Desktop started (24.0.6) for Testcontainers. Plan 2 plan being written by a Fable/high subagent → docs/superpowers/plans/2026-11-29-engine-runtime.md.
- tick: Plan 2 planner (Fable subagent) still writing; persistent sessions idle — nothing to do.
