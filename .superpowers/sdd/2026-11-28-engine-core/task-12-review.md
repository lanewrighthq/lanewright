# Task 12 review (6cbf8c4..94bdeef)

The range changes only tests and fixtures; nothing under `src/` is touched. I read the whole diff. I ran no tests. The report shows RED (6 `FileNotFoundException` failures for the missing fixture), then GREEN at 796/796 with `-warnaserror` clean. 796 = 786 + 9 scenario cases + 1 sub-process test. The report also says the implementer removed `terminateEventDefinition` as a mutation check, and both expiry tests failed. I did not repeat that check.

### Spec Compliance

- ✅ Spec compliant. The fixture, the five scenarios, R18, R45 and the Task 12 notes are all met:
  - **Process shape:** start → `request` → XOR `isBig`. `${amount > 10000}` leads to the parallel `fork`, the two approvals, the `join`, then `createPo` (`erp.create-po`) and `ordered`. The default `Flow_small` goes straight to `createPo`.
  - **R18:** `RequestedPurchase` passes `amount` at Start and completes `request` with no variables.
  - **R45:** the waiting `sp` and `nested` tokens appear in `ActiveElementIds` in the nested-terminate test.
  - **Core bugs:** none were found, so no `fix(core)` commit was needed.

**Risk checks**

1. **Fixture realism.** The XML has these:
   - `bpmn:`, `bpmndi:`, `dc:` and `di:` prefixes, `xmlns:ext="urn:bpmn-engine:ext:1.0"`, exporter attributes, a collaboration with a participant, and `isExecutable="false"`.
   - Two lanes whose `flowNodeRef`s list all 12 nodes.

   I checked the diagram interchange by hand. All 12 nodes, 2 lanes and 12 flows have a shape or edge, and the participant has one too. The two boundary shapes are centred on the bottom edge of their tasks, at (800,370) and (800,520). The lanes tile the participant. `expired` has a `terminateEventDefinition`. Both boundaries are interrupting (`cancelActivity` is omitted, as bpmn-js does), use `P2D` and flow to `expired`. `Every_lane_node_and_flow_of_a_fixture_is_drawn` pins the DI coverage by reading the XML directly, not through the parser. Clean. The fixture is hand-written, as the report says.
2. **Exact assertions.** No test is a stub. Every scenario asserts `Status` together with a mix of exact `ActiveElementIds`, open tasks and jobs (kind, element, handler type, due time), and key effects.
   - The negative checks cannot pass vacuously. `DoesNotContain(UserTaskCancelled(managerTask))` sits beside a positive `Contains` for finance, and the effect records compare by value.
   - `Leave_request_rejected_path` checks both `ElementCompleted(rejected)` and that no job was ever scheduled.
   - The 10000 theory row pins the strict `>`.
   - Clean.
3. **Scenario coverage.** All five of the plan's scenarios are present, plus the case where neither approval is given.
   - `Purchase_approval_expires_after_two_days`: nothing fires at 2 days minus 1 s. At 2 days the instance is `Terminated`, `InstanceEnded` is the last effect at +2 d, the history of the last command is exact (R46), and `OpenJobs`, `OpenTasks`, tokens and `JoinArrivals` are all empty.
   - The cancellation of `managerApproval`'s boundary on completion is covered only indirectly here (Minor 1). A leaked `managerExpiry` job would still fail `Assert.Empty(h.OpenJobs)`, and `Purchase_big_amount_needs_both_approvals` asserts the same behaviour directly for finance.
4. **Task 11 leftover.** `Terminate_in_subprocess_cancels_a_running_nested_subprocess` checks that three scopes are open before the terminate. After `a` completes it checks:
   - `UserTaskCancelled(deep)` is emitted.
   - Only `after` is active and open.
   - Only the root scope remains.
   - The history is exact: `ElementCancelled deep`, then `ElementCancelled nested`, then `ElementCompleted sp`, then `ElementActivated after`.

   Clean.

### Strengths

- The expiry test asserts the exact history of the firing command, so the interrupt-then-terminate order is pinned.
- The extra case where neither approval is given shows that the terminate end cancels the sibling's task and timer, and that this timer never fires.
- The DI coverage test stops the fixtures from drifting away from modeler output.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **The expiry scenario does not directly assert that completing `managerApproval` cancels its boundary job** (`tests/Engine.Core.Tests/Scenarios/BpmnJsScenarioTests.cs`, `Purchase_approval_expires_after_two_days`). It discards the result of `h.CompleteTask("managerApproval")`, so this step of the scenario is only proven by the empty `OpenJobs` at the end. Fix: capture the `managerExpiry` job id before completing. Then assert `Assert.Contains(new JobCancelled(id), result.Effects)` and that `financeExpiry` is the only job still open.

### Assessment

**Task quality:** Approved

**Reasoning:** The fixture is a faithful, fully drawn bpmn-js-style document. The scenarios assert concrete outcomes across approval, skip, double-approval and expiry paths, and the nested-terminate gap from Task 11 is closed. The one gap is a missing direct assertion on behaviour that other assertions already cover.
