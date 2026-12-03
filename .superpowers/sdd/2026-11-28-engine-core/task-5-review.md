### Spec Compliance

- ✅ Spec compliant. Every rule in the brief table, plus R33, is enforced. The two cascades and the one `[Fact]` row below are Minor.
- ⚠️ Cannot verify from diff: I did not re-run the RED/GREEN results (610/610, 0 warnings). I ran no tests; the findings below come from reading the code.

**Risk checks**

1. **Coverage and duplication.** `ValidationTests.cs` has a case for every table code and for `InvalidFlowConnection`. `NoProcess` is a `[Fact]` (Minor 3). `MissingId` and `InvalidAttribute` (R28) are not in the table and are tested in `BpmnParserErrorTests`. I grepped `BpmnParser.cs` and `ValueReader.cs` for `ParseErrorCodes`, cycle and default-flow logic, and read all of `ProcessReader.cs`. No rule is implemented twice:
   - `DanglingFlow`: the reader's copy is removed.
   - `InvalidDefaultFlow`: the reader covers non-exclusive elements (`ProcessReader.cs:375`); the validator covers membership on exclusive gateways.
   - `InvalidBoundaryAttachment`: the reader covers an absent ref (`:294`); the validator covers the target.
   - `InvalidTimer`: the cycle-placement rule exists only in the validator.
   - R6 start-event rules exist only in the reader.
2. **One error per cause.** I traced these through `DeclaredProcess`: unsupported, unbuildable (no `ext:type`, bad timer), dangling, forbidden-end and whitespace references. Unbuildable nodes cause no false reference errors, and each flow end gets at most one of `DanglingFlow` or `InvalidFlowConnection`. All new errors carry an element id. Two false second errors remain (Minor 1 and 2). Neither replaces or hides the real error. The deferred Concern 3 (id-less or duplicate-id flows) is not made worse beyond what the new rules necessarily add.
3. **Partial models.** `ToDictionary` over declared flows (`DefinitionValidator.cs:139`) cannot throw, because `ClaimId` (`ProcessReader.cs:396`) records no second flow with the same id. Reference lookups use `TryGetValue` or `GetValueOrDefault`, and null refs are handled (`DefinitionValidator.cs:58`, `:124`). `ConnectNodes` and the `ProcessDefinition` constructor run only with zero errors (`ProcessReader.cs:42-44`). `Definition` is null on that other branch. A missing key always comes with a `MissingId` error.
4. **Cost.** Each check is one pass over flows, elements, nodes or attachments. Source and default-flow membership use a `HashSet` and a `Dictionary` built once (`DefinitionValidator.cs:103`, `:139`). No node scans all flows or all nodes. It is linear.

### Strengths

- Running reference rules on what the document *declares*, not on the built model, stops the obvious cascades. `ValidationTests.cs` pins this with the unsupported-target and unbuildable-`serviceTask` rows.
- `ResolveFlowEnd` returns the resolved element, so one walk serves both dangling and R33, with one error per bad end.
- The old `DanglingFlow` check was moved, not copied.
- The theory rows require that no other error code appears. The accept cases guard against rules that are too strict.
- In the changed Task 4 tests, the visible hunks change fixtures and the expectations that follow from them. The timer-kind test's move to a start event is justified, since cycle is now invalid on an intermediate catch.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **An event sub-process also gets a false `NoOutgoingFlow`.** See `ProcessReader.cs:148-155` and `DefinitionValidator.cs:106`.
   - `ReadSubProcess` declares the element as supported, then reports `UnsupportedElement` for `triggeredByEvent`.
   - A correctly drawn event sub-process never has an outgoing flow, so the user is also told to add one, which BPMN forbids.
   - This contradicts the contract at `DeclaredProcess.cs:22` ("An unsupported element is already reported, so no other rule applies to it").
   - The existing row at `BpmnParserErrorTests.cs:101` produces both errors. It still passes because the assertions at `:109-110` only count `UnsupportedElement` on `x` and exclude `MissingStartEvent`.
   - Fix: when `triggeredByEvent` is true, mark the declaration `IsSupported: false`, and add an only-this-code row.
2. **Whitespace in `sourceRef` also gives a false `NoOutgoingFlow`.** See `DefinitionValidator.cs:103-107`.
   - For `<userTask id="t"/>` with one flow `sourceRef=" t"`, the result is `InvalidAttribute` on the flow plus `NoOutgoingFlow` on `t`. The raw `" t"` goes into `sources` and does not match `t`.
   - The same input on an exclusive gateway whose `default` names that flow also gives `InvalidDefaultFlow` (`:146`).
   - The report says whitespace references are skipped by the validator. These two paths do not skip them.
   - The tests hide it: `BpmnParserErrorTests.cs`, rows `sourceRef=" s"` and `sourceRef="  "` of `Whitespace_in_an_id_or_a_reference_is_reported`, add a second good flow from `s` with `ToEnd("s")`.
   - A fix could let these two checks match on the whitespace-stripped reference, for suppression only. The model stays rejected either way.
3. **`NoProcess` is a `[Fact]`.** The brief asks for a `[Theory]` row per table code (`ValidationTests.cs:49-51`). The behaviour is covered.
4. **The theory does not check "one error per cause".** `AssertOnly` (`ValidationTests.cs:25-33`) accepts any number of errors with the expected code, on any extra elements, as long as one matches the id. A doubled `InvalidTimer` or an extra `NoOutgoingFlow` would pass. Fix: use `Assert.Single` in `A_broken_rule_is_reported_under_its_code`; the dedicated two-error facts already cover the two-error cases.
5. **`A_valid_process_has_no_forbidden_connection` adds nothing** (`ValidationTests.cs:184-187`). A valid parse has an empty error list, so `DoesNotContain` is weaker than `AssertValid("")`.
6. **The supported-kind list now exists twice.** `IsFlowNode` and `IsActivity` (`DefinitionValidator.cs:198-202`) repeat the reader's switch (`ProcessReader.cs:74-113`) as strings. A new node type added only to the reader would silently skip `NoOutgoingFlow` and fail attachment checks. Fix: record the category on `DeclaredElement` when declaring it, or keep a single kind table.

### Assessment

**Task quality:** Approved

**Reasoning:** The rules are complete, linear, not duplicated, and safe on partial models, and invalid documents cannot yield a `Definition`. The two extra-error cascades are worth a small follow-up fix, but they affect only the error list of uploads that are already correctly rejected.

## Re-review 1 (25777ed..29c1646)

Paths: `src/Engine.Core/Parsing/` for source, `tests/Engine.Core.Tests/Parsing/` for tests. I ran no tests. The fix report names the covering tests and shows RED then GREEN output (624/624, 0 warnings).

### Finding Verdicts

1. **Event sub-process gives only `UnsupportedElement`**: ADDRESSED. It is declared `Unsupported` and returns before being queued or modelled (`ProcessReader.cs:161-170`). The only-this-error row is at `ValidationTests.cs:75`, and the `Assert.Single` at `:134` enforces it.
2. **Whitespace references give one error**: ADDRESSED. Stripped matching is used only to suppress `NoOutgoingFlow` (`DefinitionValidator.cs:131-145`) and `InvalidDefaultFlow` (`:178-195`). The model is still rejected. The masking `ToEnd("s")` is gone from the `" s"` and `"  "` rows. Gateway-default rows and the `f` / `f ` row were added (`BpmnParserErrorTests.cs:273-280`), all under `Assert.Single`. An all-blank source withholds `NoOutgoingFlow` for its whole scope. The report discloses this, and it is a reasonable reading because the intended source cannot be known.
3. **`NoProcess` is a `[Theory]`**: ADDRESSED (`ValidationTests.cs:48-53`, two rows).
4. **The theory asserts a single error**: ADDRESSED. `Assert.Single(AssertOnly(...))` is at `ValidationTests.cs:134`. No existing row was removed or loosened. The doubled `DanglingFlow` it exposed is fixed in code (`IsDrawnOutsideItsEnds`, `DefinitionValidator.cs:45-53`, `:70-75`). It fires only when both ends exist, share a scope, and the flow is outside that scope, so ends that are bad independently still get one error each.
5. **Weak connection test replaced**: ADDRESSED. `Every_kind_of_legal_connection_is_accepted` (`ValidationTests.cs:190`) asserts success. It is narrower than its name: it has no exclusive or parallel gateway, intermediate catch or timer start. Gateway and timer-start connections are accepted in `What_the_rules_allow_is_accepted`. I saw no accept case with a flow into an intermediate catch among the rows I reviewed. Adding one chain through those kinds would make the name true (Minor).
6. **One node-kind table**: ADDRESSED. `ElementCategory` (`DeclaredProcess.cs:23`) is a required argument of `ReadNode` and `Declare` (`ProcessReader.cs:136`, `:183`). `IsActivity`, `IsFlowNode` and every kind-string comparison are gone. The only remaining `.Kind` use on a declared element is the message at `DefinitionValidator.cs:150`; `:204-205` are `TimerKind`.
7. **Unsupported containers are opaque**: ADDRESSED. Both paths call `SkipContent` (`ProcessReader.cs:124`, `:164`) and neither reads the content. `ReportReusedSkippedIds` (`:43`, `:211`) runs after reading, so the result does not depend on document order, and it does not repeat an existing `DuplicateId`. Tests cover timer and message event sub-processes, `transaction` and `adHocSubProcess` (`ValidationTests.cs:214-218`), reuse of an inner id in both orders (`:237-241`), and the report-once case (`:255`). A supported sub-process is still queued and validated.

### New Breakage in the Fix Diff

- Critical: none. Important: none.
- **Minor: the default-flow check can be quadratic on malformed input** (`DefinitionValidator.cs:178-195`).
  - `flowsById` groups every flow whose id is the same once whitespace is stripped. Each gateway whose `default` names that key scans the whole group with `Any`, calling `WithoutWhitespace` on both sides for each flow.
  - With G gateways using `default="f"` and M flows with ids `f` plus distinct whitespace variants, none leaving those gateways, the cost is O(G×M), with allocations.
  - The previous dictionary lookup was O(1) per gateway. This weakens risk check 4 and the "linear on external input" claim. It happens only on documents that get rejected anyway.
  - Fix: build one `HashSet` of (stripped flow id, stripped source) pairs, plus a set of stripped ids that have an unknown source. Then do two lookups per gateway.

### Out-of-Scope Observations

- An absent or empty `sourceRef` still gives `DanglingFlow` plus `NoOutgoingFlow` on the intended source, while an all-blank one now suppresses the second error. The report discloses this; leave it for the final review.

### Verdict

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Task quality:** Approved
