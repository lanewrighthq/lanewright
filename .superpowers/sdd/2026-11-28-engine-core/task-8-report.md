# Task 8 report: service tasks, jobs, incidents and retry

Commit: `4c1c3b1 feat(core): service task jobs, incidents and retry`

## What was built
- `Behaviors/ServiceTaskBehavior.cs`: `JobId = NewId()`, token waits (`Job`, job id), `JobScheduled(Service, element,
  DueAt = Now, HandlerType, Retries)`. Registered in `FlowNodeBehaviors`.
- `Handlers/JobCommandHandler<T>` (new base): `Resolve` finds the token with `Wait = Job` and the job id, else
  `null` → stale → input state, no effects, no clone (R36). `IgnoredOnceEnded = true` (see "Decision").
  - `CompleteJobHandler`: `MergeVariables(vars, elementId)` → `Leave`.
  - `FailJobHandler`: `RaiseIncident(token, JobFailed, ErrorMessage, ResumeAt.Enter, jobId)`; nothing cancelled.
- `Handlers/RetryIncidentHandler`: `Resolve` finds the token waiting for the incident, else `IncidentNotFound` before
  any clone. `Apply`: `ResolveIncident` (record removed, `IncidentResolved`), then per `ResumeAt` (R37):
  `Leave` → `ctx.Leave(token)` only (no second user task / job, no `ElementActivated`); `Enter` →
  `ctx.EnterAgain(token)`: queued, so the run records `ElementActivated` and runs the behavior again.
- `RunContext`: `ResolveIncident(token)` (returns the record; `InvalidOperationException` if the token waits for no
  open incident) and `EnterAgain(token)`; `CancelToken` (R16) extended: `Job` → `JobCancelled`; `Incident` →
  `ResolveIncident` and, for `LoopLimitExceeded` only, no `ElementCancelled` (that token never activated its
  element; Task 7 review Minor 1). A `JobFailed` token emits no `JobCancelled` (its job is already consumed).
- `IncidentCodes.JobFailed` (documented: resumes at `Enter`).
- `ICommandHandler.IgnoredOnceEnded` / `CommandHandler.IgnoredOnceEnded` (virtual, false); `Execute` now looks the
  handler up before the status check.
- Task 7 review Minor 2: `Unknown_task_on_active_instance_throws_TaskNotFound` uses a fixed GUID.
  `Cancel_removes_a_token_that_has_an_incident` now asserts `IncidentResolved` and empty `State.Incidents`.

## Decision (deviates from the Task 6 general rule — please check)
`Execute` refuses non-start commands on a non-active instance with `InstanceNotActive`. For **`CompleteJob` and
`FailJob`** it instead returns `(inputState, [])`. Reason: the brief says an unknown/stale job id is *not an
error* because jobs are delivered at least once, and its `Duplicate_complete_job_is_noop` scenario would otherwise
throw whenever the first completion ends the instance (`s → svc → e`); every job of an ended instance is stale.
Task 10's `Stale_timer_after_task_completed_is_noop` needs the same for `FireTimer` (its handler can just derive
from `JobCommandHandler`, or set the flag). All other commands, including `RetryIncident`, still throw.

## TDD evidence
RED 1 (tests only): `dotnet build BpmnEngine.slnx` → `CS0117: 'IncidentCodes' does not contain a definition for
'JobFailed'`. Added just that constant.

RED 2: `dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 25, Passed: 691, Total: 716`: 20 ×
`'svc' cannot run: ServiceTask nodes do not run yet`, 3 × `RetryIncident commands do not run yet`,
1 × `Assert.Contains` (no `IncidentResolved` on cancel), 1 × `Assert.Equal`. Expected.

RED 3 (only `ServiceTaskBehavior` added): `Failed: 23, Passed: 693`: 9 × `CompleteJob`, 7 × `FailJob`,
3 × `RetryIncident commands do not run yet`, 1 × `InstanceNotActive` (stale job after the instance ended — the
decision above), 2 × `Assert.Contains` (cancel without `JobCancelled` / `IncidentResolved`), 1 × `Assert.Equal`.

GREEN:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed! Failed: 0, Passed: 92
dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 716, Total: 716
```

## Tests (`ServiceTaskTests.cs`)
All five brief tests, plus: duplicate complete both when the instance stays active and when it ends (input state
returned, variables not merged); unknown job id for both commands; a task id is not a job id; job commands after
completion / cancellation are no-ops; `FailJob` effects, record and token; a failed job can't be completed or
failed again; retry order (`IncidentResolved` first) and new job id; retry twice → `IncidentNotFound`, state
unchanged; retry on an ended instance → `InstanceNotActive`; `Leave`-phase retry after a service task (no new
job), unfixed cause raises a new incident, and after a user task creates no second task; assignment retry
re-evaluates; retrying `LoopLimitExceeded` tokens enters them and the instance completes; cancel with a waiting
job, with a failed job, and with loop-limit tokens. The harness's R15 check (no effects on the consumed job) is now
exercised by every job command test.

## Files changed
Created: `Behaviors/ServiceTaskBehavior.cs`, `Handlers/{JobCommandHandler,CompleteJobHandler,FailJobHandler,
RetryIncidentHandler}.cs`, `tests/.../Execution/ServiceTaskTests.cs`.
Modified: `Execution/{ICommandHandler,InstanceState,ProcessExecutor,RunContext}.cs`, `Handlers/CommandHandler.cs`,
`Behaviors/IFlowNodeBehavior.cs`, `tests/.../Execution/{ExecutorPipelineTests (stand-in gets the new member),
UserTaskTests}.cs`.

## Self-review findings
- Stale paths return the input instance without cloning; job commands never emit effects for their own job.
- An incident exists exactly while a token waits for it: `ResolveIncident` is the only removal, used by retry and
  cancel; `RetryIncidentHandler` therefore resolves by token.
- `RaiseIncident`'s `jobId` is stored in the record and effect, so the runtime can show which job failed.

## Concerns
- The decision above (job commands on an ended instance are no-ops) is the main thing to confirm.
- **For Task 10:** an `Enter`-phase retry re-runs the activity's behavior. If Task 10 schedules boundary timers on
  activity entry, a retried service task (or user task after `AssignmentError`) that still holds `Boundaries` must
  not schedule them a second time.
- A job command for a **different** process definition's state still throws `ArgumentException` (checked first).

## Analyzer rules turned off (R4)
None.
