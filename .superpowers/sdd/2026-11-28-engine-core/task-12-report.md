# Task 12 report: bpmn-js end-to-end scenarios

Commit: `94bdeef test(core): bpmn-js end-to-end scenarios`

**Core bugs found: none.** All scenarios pass on the core as committed after Task 11, so there is no `fix(core)`
commit and no source change under `src/`.

## What was built
- `tests/Engine.Core.Tests/Fixtures/bpmnjs-purchase-order.bpmn`: written to the shape of real bpmn-js output, like
  the leave-request fixture. It has `bpmn:` prefixes, `xmlns:ext`, an exporter attribute, a collaboration with one
  participant, `isExecutable="false"`, two lanes (Requester, Approvers), and a `bpmndi` shape or edge for every
  lane, node (boundary events included) and flow. `amount > 10000` is XML-escaped.
  - Flow: start → `request` → xor `isBig`. The condition branch `${amount > 10000}` goes to parallel `fork`, then
    `financeApproval` and `managerApproval`, then `join`, then `createPo` (`erp.create-po`), then `ordered`. The
    default flow `Flow_small` goes straight to `createPo`.
  - Both approvals have an interrupting `P2D` boundary (`financeExpiry`, `managerExpiry`; bpmn-js leaves
    `cancelActivity` out when it is true) to the **terminate** end `expired`.
  - `createPo` has two incoming flows (implicit merge).
- `tests/.../Scenarios/BpmnJsScenarioTests.cs` (9 cases). Every purchase test follows R18 and uses exact
  assertions on `ActiveElementIds`, open tasks and jobs, `Status` and key effects:
  - `Leave_request_approved_path`: assignee, groups and form key; a `send-email` job with 3 retries; completion.
  - `Leave_request_rejected_path`: the default flow reaches `rejected`; no job is ever scheduled.
  - `Purchase_small_amount_skips_approvals` (theory: 500, and 10000 at the boundary): a `createPo` job straight
    away, and the only user task ever created is `request`.
  - `Purchase_big_amount_needs_both_approvals`: both tasks, two `P2D` timer jobs due at start + 2 days. Completing
    finance cancels its timer and leaves the token waiting at `join`. After both complete there is a `createPo` job;
    advancing 3 days fires nothing; then completion.
  - `Purchase_approval_expires_after_two_days` (brief): manager completes first. Nothing happens at 2 days minus
    1 s. At 2 days the instance is `Terminated` with `UserTaskCancelled(finance)`, nothing cancelled for the
    completed manager task, the exact history (R46: expired completes before the join token is cancelled), no open
    jobs or tasks, empty `JoinArrivals`, and no `createPo` job.
  - Added `Purchase_with_no_approvals_expires_and_cancels_the_other_one`: the finance expiry terminates and
    cancels the manager task and its timer, which never fires.
  - Added `Every_lane_node_and_flow_of_a_fixture_is_drawn` (theory over both fixtures): `isExecutable="false"`,
    two lanes, and every lane, node and flow has a DI shape or edge. This keeps the fixtures from drifting away from
    real modeler output.
- Task 11 review Minor: `SubProcessTests.Terminate_in_subprocess_cancels_a_running_nested_subprocess`. `sp` holds
  `a → terminate` and a running `nested` sub-process with task `deep`. Completing `a` cancels `deep` and `nested`
  (exact history), removes both scopes, completes `sp` and activates `after`.

## TDD evidence
RED (tests first, before the purchase fixture existed):
`dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Scenarios"` → `Failed: 6, Passed: 3, Total: 9`. All 6
failures were `FileNotFoundException: Could not find file 'bpmnjs-purchase-order.bpmn'`, as the brief's Step 3
expects. The 3 passes use the leave-request fixture, which already existed, on the finished core.

GREEN after adding the fixture:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Scenarios" -> Passed! Failed: 0, Passed: 9
```
Since every scenario passed on the first run with the fixture, I checked that they can fail. I temporarily removed
`terminateEventDefinition` from the fixture: `Failed: 2, Passed: 7` (both expiry scenarios). I then restored the file
and verified it byte-for-byte (`cmp`).

The nested-terminate test passed first time: it covers behaviour built in Task 11.
```
dotnet test ... --filter "FullyQualifiedName~SubProcessTests|FullyQualifiedName~Scenarios" -> Passed! 25/25
dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 796, Total: 796
```
796 = 786 + 9 scenario cases + 1 sub-process test, so the count matches.

## Files changed
Created: `tests/Engine.Core.Tests/Fixtures/bpmnjs-purchase-order.bpmn`,
`tests/Engine.Core.Tests/Scenarios/BpmnJsScenarioTests.cs`.
Modified: `tests/Engine.Core.Tests/Execution/SubProcessTests.cs`.

## Self-review findings
- Test-only change. No fixture hard-codes behaviour the engine doesn't have. The fixtures parse with no errors
  (`FromFixture` throws and lists the errors otherwise).
- The DI check reads the XML directly, so it is independent of the parser, which ignores `bpmndi`.

## Concerns
- The fixture is hand-written to look like bpmn-js output, not exported from the real modeler, because the modeler
  comes in a later plan. When the modeler exists, re-export both fixtures to confirm the shape matches exactly.

## Analyzer rules turned off (R4)
None.
