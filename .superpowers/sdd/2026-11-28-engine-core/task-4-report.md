# Task 4 report: process model, `ext` moddle contract, BPMN parser

Status: DONE_WITH_CONCERNS
Commit: `fd577a9 feat(core): process model, ext moddle contract and BPMN parser`

## Built
- `modeler/ext-moddle.json`: `UserTaskProps` (`assignee`, `candidateGroups`, `formKey`) and `ServiceTaskProps` (`type`, `retries`), all `isAttr`.
- Model: `FlowNode` and its 9 records (R5 property shapes), `SequenceFlow`, `ProcessDefinition`. The definition is immutable, uses `FrozenDictionary`, and builds the scope and boundary lookups once. `NoneStartEventId` is `string?` (R6). Its constructor is internal.
- Parsing:
  - `BpmnParser`: XML loading with DTD prohibited and no resolver, then process selection.
  - `ProcessReader` (internal, one per parse): structure, ids, unsupported elements (R7), start rules (R6), wiring of `Incoming`/`Outgoing` from the sequence flows in document order.
  - `ValueReader` (internal): `ext:` values, booleans, conditions, timers, with trimming (R24) and error positions (R26).
  - `BpmnNamespaces`, and `ParseResult` / `ParseError` / `ParseErrorCodes`.
- Tests: `BpmnXml.Wrap` (plus `BpmnXml.Definitions` for multi-process documents), `Fixtures.Read` (R8), the bpmn-js style leave-request fixture, `BpmnParserTests` (the brief's six plus mapping, R6, R7 and R24 cases) and `BpmnParserErrorTests`.
- One change to Task 3 code: `ValueTemplate`'s private `_expression` field is now an `internal Expression` property. Conditions reuse its `${...}` detection and R26 position shift instead of duplicating them. The public API is unchanged.

## How Task 5 plugs in
- Parsing never throws for bad content. All problems go into one list and reading continues. `ProcessReader.Read` returns a definition only if the list is empty. A `DefinitionValidator` can be called at that point with the same list.
- **A node that lacks a required value is left out of the model**: invalid required timer, no `ext:type`, no `attachedToRef`, sub-process without a usable none start. So is an unsupported element. Graph checks that run despite parser errors must not report flows to such nodes as dangling. `ProcessReader._ids` holds every claimed id of supported nodes and flows, but not the ids of unsupported elements.
- A node with only an invalid optional value is kept without it (template, retries, boolean). A flow with a bad condition is kept without the condition.

### Codes
Emitted now, with the names from Task 5's table: `InvalidXml`, `NoProcess`, `AmbiguousProcess`, `UnsupportedElement`, `DuplicateId`, `MissingStartEvent`, `MultipleNoneStartEvents`, `MissingHandlerType`, `InvalidExpression`, `InvalidTimer` (literal values only), `DanglingFlow` (**only** a missing `sourceRef`/`targetRef` attribute), `InvalidBoundaryAttachment` (**only** a missing `attachedToRef`).

Added because the table has no code for them and the model cannot be built (or a value would be silently defaulted) without reporting: `MissingId` (blank or absent id on the process, a node or a flow) and `InvalidAttribute` (`ext:retries` not a whole number >= 0; `cancelActivity` / `triggeredByEvent` not an XML boolean).

**Left to Task 5; until then these documents parse successfully:** `sourceRef`/`targetRef` that names no node or crosses scopes; `NoOutgoingFlow`; `InvalidDefaultFlow`; `ConditionOnParallelGateway`; `attachedToRef` that is not an activity; `timeCycle` on an intermediate or interrupting boundary timer.

## Choices where the brief was silent
- A blank `ext:*` attribute counts as absent (so a blank `ext:type` is `MissingHandlerType`, blank retries is 3). An empty `conditionExpression` is `InvalidExpression`, never "unconditional".
- Unsupported BPMN children of nodes and flows are rejected too (message/error definitions, loop characteristics), so a message start event cannot pass as a none start. Allowed: `documentation`, `extensionElements`, `incoming`, `outgoing`, plus the node's own definition or condition. The error's `ElementId` is the node.
- `subProcess triggeredByEvent="true"` (event sub-process) is `UnsupportedElement`, so it cannot run as an embedded one.
- A timer start event in a sub-process is `UnsupportedElement` (R6 forbids it but names no code). More than one `timerEventDefinition` is also `UnsupportedElement`.
- `MissingStartEvent` for the root counts `startEvent` elements in the XML, so an unsupported start does not also cause a "missing start" error.
- For scope-level errors `ElementId` is the process or sub-process id.
- Sub-processes are read through a queue, not recursively: a deeply nested upload must not overflow the stack.

## TDD evidence
Tests, harness and fixture were written first.

RED 1: `dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Parsing"` failed to compile (`CS0234 ... 'Parsing' does not exist in the namespace 'Engine.Core'`, `CS0246 'BpmnParser'`, `CS0103 'ParseErrorCodes'`).

RED 2: same command after adding the model types (including `ProcessDefinition`'s lookups), `ParseResult`/`ParseErrorCodes` and a stub `Parse` returning `new ParseResult(null, [])`:
```
Failed!  - Failed:    97, Passed:     0, Skipped:     0, Total:    97
  A_condition_error_gives_the_position_in_the_trimmed_text(...): No InvalidExpression for 'f' in:
```
Expected: the stub yields neither a definition nor errors.

GREEN: same command after implementing the parser: `Passed!  - Failed: 0, Passed: 97, Total: 97`.

Before commit:
- `dotnet build BpmnEngine.slnx -warnaserror --no-incremental`: 0 Warning(s), 0 Error(s).
- `dotnet test BpmnEngine.slnx`: `Failed: 0, Passed: 497, Total: 497`.
- `dotnet format whitespace . --folder --verify-no-changes`: exit 0. (Plain `dotnet format BpmnEngine.slnx` cannot load `.slnx` on SDK 9.0.203, so the full format check did not run.)
- `ext-moddle.json` passes a JSON syntax check.

## Files
- New: `modeler/ext-moddle.json`; `src/Engine.Core/Model/{ProcessDefinition,FlowNodes,SequenceFlow}.cs`; `src/Engine.Core/Parsing/{BpmnParser,ParseResult,ProcessReader,ValueReader,BpmnNamespaces}.cs`; `tests/Engine.Core.Tests/Harness/{BpmnXml,Fixtures}.cs`; `tests/Engine.Core.Tests/Fixtures/bpmnjs-leave-request.bpmn`; `tests/Engine.Core.Tests/Parsing/{BpmnParserTests,BpmnParserErrorTests}.cs`
- Changed: `src/Engine.Core/Expressions/ValueTemplate.cs`

## Self-review
- The brief's signatures and R5, R6, R7, R8, R24 are followed. The parser keeps no per-call state.
- XXE: two tests (external entity, bare DOCTYPE) get `InvalidXml`.
- `Deeply_nested_subprocesses_do_not_overflow_the_stack` (5,000 levels on a 256 KB stack) was red only against the stub. I did not also run it against a recursive reader.

## Concerns
1. `default="..."` on anything other than an exclusive gateway (bpmn-js allows it on activities) is ignored. Under R9 that flow would then always be taken. Task 5's `InvalidDefaultFlow` or an explicit rejection should cover it.
2. `MissingId` and `InvalidAttribute` are new codes; Task 5's code table should include them.
3. See "Left to Task 5": until then `Success` does not mean the graph is executable.
4. The moddle file has not been loaded into a real bpmn-js / bpmn-moddle instance (there is no modeler app yet). The fixture is hand-written in bpmn-js's output shape, not exported from it.
5. The parser does not limit document size or element count. The upload limit belongs to the API (Plan 3).

## Analyzer rules turned off (R4)
None.

## Fix report: review round 1 (R27–R32)

Commit: `abdbfc2 fix(core): parser depth limit, reject stray default flows, stricter values`

All six items are fixed; no disputed findings.

### Changes
1. **Important #1, depth (R29):** `public const int BpmnParser.MaxElementDepth = 256`, root element = depth 1. A separate `XmlReader` pass with the same DTD-refusing settings stops at the first deeper element, before any tree is built, and returns `InvalidXml` naming the limit. Well-formed documents are now read twice (deploy path only). The queue-based sub-process reader stays; its comment is updated. `Deeply_nested_subprocesses_do_not_overflow_the_stack` is replaced by `Sub_processes_nested_to_the_depth_limit_are_all_read` plus three limit tests: at the limit, one deeper, and 200,000 levels on a 256 KB stack within 1 s.
2. **Important #2, `default` (R27):** a non-blank `default` on any element in a process or sub-process other than `exclusiveGateway` is `InvalidDefaultFlow` (new code), unsupported elements included. This replaces Concern 1 above.
3. **Minor 1 (R32):** an element inside `conditionExpression` is `InvalidExpression`; inside `timeDuration` / `timeDate` / `timeCycle` it is `InvalidTimer`. The value is rejected before it is read, so descendant text is never merged. Comments and CDATA still work.
4. **Minor 2 (R30):** whitespace anywhere in `id`, `sourceRef`, `targetRef`, `attachedToRef` or `default` is `InvalidAttribute`, with no trimming. The raw value is still used, so one bad value causes one error. For a bad `id`, `ElementId` is the raw id. `id=""` is still `MissingId`; `id=" "` changed from `MissingId` to `InvalidAttribute`. This also covers the process id.
5. **Minor 3 (R31):** `InvalidExpression` positions now count the trimmed leading whitespace again (`ext:` attributes, conditions, timer text). The test is renamed to `A_condition_error_gives_the_position_in_the_raw_text`; attribute and timer cases are added. "Raw" means the value as the XML reader returns it (entities decoded, XML line-end and attribute normalization applied).
6. **Minor 4 (R32):** `MissingId` carries the enclosing `process` / `subProcess` id in `ElementId` (`null` if it has none, and for the process itself). Message: `sequenceFlow without id in subProcess 'sp'`.

### Tests changed on purpose
The three `MissingId` rows now expect `ElementId` `p`; the `id=" "` row became `id=""`, and `id=" "` is covered by the whitespace theory.

### TDD evidence
RED: `dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Parsing"` with the new tests, plus only the two declarations they need to compile (`MaxElementDepth`, `InvalidDefaultFlow`): `Failed: 37, Passed: 96, Total: 133`. The failures cover all six items (no depth error, 200,000 levels not rejected within 1 s, no `InvalidDefaultFlow`, merged child text accepted, no whitespace error, trimmed positions, `MissingId` without container). New tests that passed already are controls: nesting at the limit, sub-processes at the limit, comments and CDATA, empty `default`.

GREEN: same command: `Failed: 0, Passed: 133, Total: 133`.

### Final verification
- `dotnet build BpmnEngine.slnx -warnaserror --no-incremental`: 0 Warning(s), 0 Error(s).
- `dotnet test BpmnEngine.slnx`: `Failed: 0, Passed: 533, Total: 533`.
- `dotnet format whitespace . --folder --verify-no-changes`: exit 0.
- The 200,000-level test takes 44 ms.

### Still open
- The 1 s bound is a wall-clock assertion (about 20x headroom here); it could be flaky on a very slow CI machine.
- The depth limit does not bound document size or element count (still the API upload limit, Plan 3).
- The earlier list "Left to Task 5" and Concerns 4–5 still apply.

No analyzer rules turned off.
