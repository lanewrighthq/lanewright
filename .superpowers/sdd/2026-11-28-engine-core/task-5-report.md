# Task 5 report: deploy validation rules

Commit: `1a00ab5 feat(core): deploy-time validation with error codes`

## What was built
- `Parsing/DefinitionValidator.cs`: internal static; the rules about how elements refer to each other and what an
  element may be given where it stands. `ProcessReader.Read` calls it before deciding success, so errors are
  collected with the reading errors and `Definition` stays null.
- `Parsing/DeclaredProcess.cs`: what the document *declares* (elements with kind / scope / supported flag, flows with
  raw refs and "has condition", boundary attachments). Reference rules run on this, not on the built model, so a node
  the reader could not build (service task without `ext:type`, bad timer, unsupported element) does not cause false
  `DanglingFlow` / `InvalidBoundaryAttachment` errors.
- `ParseErrorCodes`: added `NoOutgoingFlow`, `ConditionOnParallelGateway`.
- Moved into the validator: the Task 4 "flow lacks `sourceRef`/`targetRef`" `DanglingFlow` check (one implementation).
  Start-event rules (R6), stray `default` (R27), missing `attachedToRef` (the reader needs it to build the node),
  and R29-R32 stay in the reader. No check exists twice.

Interpretation choices:
- `DanglingFlow`: both ends must be in the scope **the flow itself is drawn in**. One error per bad end.
- `InvalidBoundaryAttachment` also covers an activity in a different scope than the boundary event.
- References containing whitespace are skipped by the validator: R30 already reports them as `InvalidAttribute`.
- A reference to an unsupported element is not reported again (that element already is `UnsupportedElement`).
- `timeCycle` is judged by timer kind, so it is rejected for literal and `${...}` values alike.
- `NoOutgoingFlow` counts a declared flow with that `sourceRef` even if its target is bad (only `DanglingFlow` then).
- `ConditionOnParallelGateway` is reported on the flow id, even if the condition also fails to compile.

## TDD evidence
`ValidationTests.cs` was written first. The first run failed to compile (CS0117: no `NoOutgoingFlow` /
`ConditionOnParallelGateway`). To get a behavioural RED, only the two constants were added.

RED: `dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~ValidationTests"`
```
Failed!  - Failed:    31, Passed:    33, Skipped:     0, Total:    64
```
Failing: `NoOutgoingFlow` rows, `ConditionOnParallelGateway`, `DanglingFlow` by unknown / cross-scope reference,
cycle `InvalidTimer`, exclusive `InvalidDefaultFlow` membership, `InvalidBoundaryAttachment` by wrong target,
`Collects_all_errors` (no `NoOutgoingFlow` on `s`), and the dangling message tests. Expected: those rules did not
exist. The 33 passes are rows Task 4 already implements and the accept-cases.

After implementing, full suite: `Failed: 37, Passed: 560` — all `ValidationTests` passed; the 37 were Task 4 tests.
Codes in that output were only `NoOutgoingFlow` (incomplete fixtures), `InvalidTimer` (fixtures with `timeCycle` on
an interrupting boundary / intermediate catch) and the expected `InvalidAttribute` of the whitespace rows.

GREEN:
```
dotnet build BpmnEngine.slnx -warnaserror  -> Build succeeded. 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                -> Passed!  Failed: 0, Passed: 597, Total: 597
--filter FullyQualifiedName~ValidationTests -> Passed!  Failed: 0, Passed: 64, Total: 64
```
(One process slip: a stray `cat > /dev/null` in my command waited on stdin and hit the 600 s tool timeout. It was my
shell command, not the tests; the task was stopped and the suite run normally.)

## Changes to Task 4 tests
Their documents were not deployable under the new rules. Only XML and the lists that mirror it changed.
- New helper `BpmnXml.ToEnd(ids)` (end event `end` plus a flow from each id); self-loops where node counts are
  asserted (depth test, ignored-elements test) and in the sub-process scope test.
- `Boundary_reads_cancel_activity`: `timeCycle` -> `timeDuration` (cycle is invalid when interrupting).
- `Timer_element_decides_the_timer_kind`: host changed from intermediate catch to timer start event (allows all
  three kinds); asserts the same kind on `StartEvent.Timer`.
- Whitespace theory: bad ids now sit on end events, each document is completed with `ToEnd`; still `Assert.Single`.
  The former `<userTask id=" "/>` and `<startEvent id=...>` rows are therefore end events now.
- Expected lists that gained the added entries: collaboration `Nodes.Keys` (`s`, `end`), ignored-elements
  `Flows.Keys` (`f`, `f-inner`, `f-sp`).
- `Incoming_outgoing_keep_xml_order`: "node without outgoing is empty" now asserted on `end` instead of `a1`.

## Error code map
"V" = `ValidationTests`; "row" = `A_broken_rule_is_reported_under_its_code` unless named. Rows assert that **only**
that code appears.

| Code | Checked in | Test in V (more in `BpmnParserErrorTests`) |
|---|---|---|
| InvalidXml | `BpmnParser.Parse` | `Invalid_xml`, `Rejects_dtd` |
| NoProcess | `BpmnParser.Parse` | `No_process` |
| AmbiguousProcess | `BpmnParser.Parse` | `Ambiguous_process` |
| UnsupportedElement | `ProcessReader` | rows |
| MissingId (R28) | `ProcessReader.ReportMissingId` | only `BpmnParserErrorTests` (not in the brief table) |
| DuplicateId | `ProcessReader.ClaimId` | row |
| MissingStartEvent | `ProcessReader.CheckStartEvents` | row (sub-process), `Missing_start_event_in_the_process` |
| MultipleNoneStartEvents | `ProcessReader.CheckStartEvents` | row |
| DanglingFlow | `DefinitionValidator.CheckFlowEnds` | rows, two dangling `[Fact]`/`[Theory]` tests |
| NoOutgoingFlow | `DefinitionValidator.CheckOutgoingFlows` | rows, `Collects_all_errors` |
| MissingHandlerType | `ProcessReader.ReadServiceTask` | rows, `Collects_all_errors` |
| InvalidAttribute (R28) | `ValueReader`, `ProcessReader.RejectWhitespace` | only `BpmnParserErrorTests` (not in the brief table) |
| InvalidExpression | `ValueReader` | rows |
| InvalidTimer | `ValueReader.ReadTimer`; cycle: `DefinitionValidator.CheckCycleTimers` | rows |
| InvalidDefaultFlow | non-exclusive: `ProcessReader.CheckDefaultFlow`; membership: `DefinitionValidator.CheckDefaultFlows` | rows |
| ConditionOnParallelGateway | `DefinitionValidator.CheckParallelGatewayConditions` | row |
| InvalidBoundaryAttachment | missing ref: `ProcessReader.ReadBoundaryEvent`; target: `DefinitionValidator.CheckAttachments` | rows |

Accept-cases: `What_the_rules_allow_is_accepted` (valid default, condition into a parallel gateway, cycle on a
non-interrupting boundary and a timer start, boundaries on and inside a sub-process).

## Files changed
- Added: `src/Engine.Core/Parsing/DefinitionValidator.cs`, `DeclaredProcess.cs`,
  `tests/Engine.Core.Tests/Parsing/ValidationTests.cs`
- Modified: `Parsing/ParseResult.cs`, `Parsing/ProcessReader.cs`, `Harness/BpmnXml.cs`,
  `Parsing/BpmnParserTests.cs`, `Parsing/BpmnParserErrorTests.cs`

## Self-review
- All checks are linear in the number of declarations (uploads are external input).
- A line over 120 characters and an inaccurate doc comment about dictionary order were fixed before commit.
- `DeclaredProcess.cs` is a file not listed in the plan.

## Concerns (not in the rule table, so deliberately not implemented)
1. Still accepted: a flow **into** a start or boundary event, and a flow **out of** an end event. The executor would
   silently ignore the latter (R14 consumes the token), against "no silent acceptance". No code exists for these.
2. Also not checked: a sub-process or branch from which no end can be reached, and unreachable nodes.
3. Cascade edge cases: a flow without an `id` (or with a duplicate id) is not recorded, so its source may also get
   `NoOutgoingFlow`. A boundary event with no `attachedToRef` and a cycle timer is not built, so the cycle error only
   appears after the attachment is fixed.

## Analyzer rules turned off (R4)
None.

## Follow-up: R33 `InvalidFlowConnection` (closes Concern 1)
Commit: `25777ed feat(core): reject flows into start/boundary events and out of end events`

**What changed**
- New code `ParseErrorCodes.InvalidFlowConnection`. `DefinitionValidator.CheckFlowEnds` reports it on the flow id when a
  flow targets a start or boundary event, or leaves an end event, in every scope. Messages are of the form
  `sequenceFlow 'f' targets start event 's'` / `targets boundary event 'b'` / `leaves end event 'e'`.
- `CheckFlowEnd` became `ResolveFlowEnd` (returns the connected element), so one walk serves both rules and each bad
  end gets one error: an end that dangles (e.g. into a sub-process's start event) or has whitespace is reported only
  as that. A flow with two forbidden ends (end event -> start event) gets two errors, one per cause.
  `NoOutgoingFlow` is unaffected: the flow still counts as its source's outgoing flow.
- Older fixtures that targeted start events were redirected: `Comments_and_cdata...` (to an end event);
  `Ignored_and_foreign...` (to a new end event `inner-end`, added to the expected node list); two whitespace
  `sourceRef` rows (`targetRef="end"`); the nested depth test (each start now leads to the next sub-process, the
  innermost to `innermost-end`, so the node count is `2 * count + 2`).

**TDD**
RED (tests plus the constant only), `dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~ValidationTests"`:
`Failed: 11, Passed: 66, Total: 77` - the new `InvalidFlowConnection` cases, failing because the rule did not exist.
After implementing, the full suite had 5 failures, all the older fixtures listed above.

GREEN:
```
dotnet build BpmnEngine.slnx -warnaserror  -> Build succeeded. 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                -> Passed!  Failed: 0, Passed: 610, Total: 610
--filter FullyQualifiedName~ValidationTests -> Passed!  Failed: 0, Passed: 77, Total: 77
```

**Error code map, new row**

| Code | Checked in | Test in `ValidationTests` |
|---|---|---|
| InvalidFlowConnection | `DefinitionValidator.CheckFlowEnds` / `ReportForbiddenEnd` | rows of `A_broken_rule_is_reported_under_its_code` (none start, timer start, boundary, out of end, in a sub-process), `A_forbidden_connection_names_the_offending_end`, `A_flow_from_an_end_event_into_a_start_event_is_reported_for_each_end`, `A_valid_process_has_no_forbidden_connection` |

Concerns 2 and 3 are unchanged (left for the final review). No analyzer rules turned off.

## Fix report: review Minor findings 1-6
Commit: `cd966cd fix(core): one error per cause in validation, single node-kind table`

1. **Event sub-process.** `ReadSubProcess` reads `triggeredByEvent` first and declares such an element as
   unsupported. New row: an event sub-process with no outgoing flow gives only `UnsupportedElement`.
2. **Whitespace references.** For suppression only, `CheckOutgoingFlows` and `CheckDefaultFlows` match on the value
   with all whitespace removed (`WithoutWhitespace`). The flow-id lookup is now a `ToLookup`, because `f` and
   `f ` strip to the same key (a dictionary would throw; a test row covers it).
   *Interpretation:* an all-blank `sourceRef` (`"  "`) strips to nothing and can match no node. So that the row gives
   one error, such a flow withholds `NoOutgoingFlow` for the nodes **of its scope**, and counts as a possible
   outgoing flow for a gateway's `default`. The document is still rejected; a real missing flow in that scope shows
   after the blank reference is fixed.
   The `sourceRef=" s"` / `"  "` rows no longer add a second flow from `s`; two rows with a gateway `default` and one
   with ids `f` / `f ` were added. All keep `Assert.Single`.
3. `No_process` is a `[Theory]` (empty definitions; collaboration only).
4. `A_broken_rule_is_reported_under_its_code` now uses `Assert.Single` on the full error list. It exposed one row: a
   flow drawn in another scope than both its ends gave two `DanglingFlow`. Fixed in code (`IsDrawnOutsideItsEnds`):
   when both ends exist, share a scope and the flow is outside it, one error names both. Ends that are bad
   independently still give one error each (existing two-error facts unchanged).
5. `A_valid_process_has_no_forbidden_connection` replaced by `Every_kind_of_legal_connection_is_accepted`
   (start->task->sub-process->end, inner start->task->end, boundary->task->end; asserts success).
6. **One kind table.** New `ElementCategory` on `DeclaredElement` (replaces `IsSupported`; `Unsupported` is a
   category), passed by each case of the reader's switch. `ReadNode` requires it, so a new node type cannot omit it.
   `IsActivity` / `IsFlowNode` and every kind-string comparison in the validator are gone; `Kind` is for messages.

**Commands**
RED, tests only, `dotnet test BpmnEngine.slnx`: `Failed: 6, Passed: 609, Total: 615` - the event sub-process row
(finding 1), four whitespace rows (finding 2) and the doubled `DanglingFlow` row (finding 4). The `f` / `f ` row
passed already; it guards the new lookup.

GREEN:
```
dotnet build BpmnEngine.slnx -warnaserror  -> Build succeeded. 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                -> Passed!  Failed: 0, Passed: 615, Total: 615
--filter FullyQualifiedName~Parsing        -> Passed!  Failed: 0, Passed: 215, Total: 215
```

**Remaining related cascades (outside these findings, not changed)**
- An event sub-process drawn with its usual timer or message start still also gets `MissingStartEvent` (and the
  error on its start event), because the start-event rules treat it as an ordinary sub-process. The new row uses a
  none start.
- An absent or empty `sourceRef` still gives `DanglingFlow` plus `NoOutgoingFlow` on the intended source.

No analyzer rules turned off.

## Fix report: unsupported containers are opaque
Commit: `29c1646 fix(core): skip validation inside unsupported containers`
(closes the first "remaining related cascade" above)

**What changed** (`ProcessReader`)
- An event sub-process is declared unsupported, reported, and no longer queued as a scope or added to the model, so
  nothing runs on its contents (start events, outgoing flows, unsupported children, expressions, duplicate ids).
  Elements in the `default` branch (`transaction`, `adHocSubProcess`, ...) were already not read.
- `SkipContent` notes the ids of all BPMN-namespace descendants of both kinds of container. After reading,
  `ReportReusedSkippedIds` reports `DuplicateId` (element id = the reused id) for each one that an element outside
  also uses. Doing it afterwards means the outside element is read normally in either document order, so no flow to
  it starts dangling; an id already reported as duplicate is not reported again.
- A supported sub-process that merely has an unsupported part (e.g. loop characteristics) is still validated inside.

**Tests** (`ValidationTests`): `An_unsupported_container_is_one_error_whatever_is_in_it` (event sub-process with timer
and with message start, `transaction`, `adHocSubProcess`),
`An_id_inside_an_unsupported_container_is_still_taken` (both orders),
`A_duplicated_id_is_reported_once_even_if_a_container_has_it_too`.

**Commands**
RED, tests only, `dotnet test BpmnEngine.slnx`: `Failed: 6, Passed: 618, Total: 624` - both event sub-process
single-error rows (contents were validated) and the four reused-id rows (ids inside `transaction` were not taken;
the event sub-process gave extra errors). The `transaction` / `adHocSubProcess` single-error rows and the
reported-once test passed already and guard that behaviour.

GREEN:
```
dotnet build BpmnEngine.slnx -warnaserror  -> Build succeeded. 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                -> Passed!  Failed: 0, Passed: 624, Total: 624
--filter FullyQualifiedName~Parsing        -> Passed!  Failed: 0, Passed: 224, Total: 224
```

Still unchanged: an absent or empty `sourceRef` gives `DanglingFlow` plus `NoOutgoingFlow`. No analyzer rules turned off.
