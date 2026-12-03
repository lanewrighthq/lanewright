# Engine.Core: the runtime's side of the contract

`ProcessExecutor.Execute(definition, state, command)` is a pure function: it reads the state, never changes it,
and returns a new state with the effects that make it real. Everything outside (storage, jobs, tasks, history,
retries) belongs to the runtime (Plan 2). The engine stays correct only if the runtime keeps these rules.

## Per command

1. **Pass the definition the instance started on.** Pass the same process **and the same version** every time.
   A state whose `DefinitionKey` differs from `definition.Key`, or that has a token on an element the definition
   lacks, is refused with `ArgumentException`. Two versions that share element ids cannot be told apart, so the
   version must be pinned per instance.
2. **Apply the effects in order, in the same transaction as the state write.** The `Effects` list is ordered.
   For example, a `JobCancelled` may follow the `JobScheduled` it cancels, and history entries pair per token in
   list order. Write the state and the rows the effects describe (jobs, tasks, incidents, history, instance
   end) together, or not at all.
3. **On a version conflict, re-read and re-execute; discard the earlier effects.** Ids (tokens, tasks, jobs,
   incidents, scopes) come from the `IIdGenerator` and differ per run. Effects of a run whose state was not
   stored must never be applied.
4. **Treat `ExecutionResult.State` as read-only.** A stale command returns the *input instance* itself with no
   effects (`Changed == false`). Mutating it would mutate the state you passed in.
5. **Delete the job row named by `CompleteJob`, `FailJob` and `FireTimer`, even when `Changed` is false.** That
   job is consumed by the caller. The engine never emits `JobScheduled` or `JobCancelled` for it: not on
   success, and not when the command is stale (job already gone, its activity finished, instance ended).
6. **Send `FailJob` only when the job's retries are used up.** `JobScheduled.Retries` (1 to 100) is how often the
   runtime tries the job. Each failed attempt before the last is the runtime's business; only the last becomes an
   incident (`JobFailed`).
7. **Treat `InvalidVariables` on a job command as a failed handler attempt.** The handler produced variables the
   state cannot hold: a duplicate key, a non-finite number, or nesting beyond `MaxVariableDepth`. Count it as one
   failed try of the job, and `FailJob` it when the retries are used up. On `StartInstance`, `CompleteUserTask`
   and `SetVariables` it is the caller's error, reported to the client.
8. **Store the state with `InstanceStateSerializer`.** Reading refuses unknown members and other schema
   versions (`JsonException`), so an older node never writes back a newer state with parts of it lost. A state
   without `schemaVersion` is version 1.
9. **Build command variables with JsonNode.Parse only.** The variable check walks objects and arrays. A JsonValue that wraps a CLR object, or an object-kind JsonElement (possible only through JsonValue.Create in code), is not walked and can still fail in Serialize. Re-parse anything a handler built in code.

## Errors

- `ExecutionException` with a `Code` means the command does not apply. Nothing changed, so report it:
  `InstanceNotActive`, `InstanceAlreadyStarted`, `TaskNotFound`, `IncidentNotFound`, `UnknownStartEvent`,
  `InvalidVariables`.
- `CompleteJob`, `FailJob` and `FireTimer` on an ended instance, or for a job nobody waits for, are not errors.
  They return `Changed == false`.
- Problems inside the process (conditions, assignments, timers, failed jobs, loops, too many tokens) are not
  exceptions. They are incidents in the state (`IncidentRaised` effect), resolved by `RetryIncident`.
- Any other exception is a bug. Do not retry it blindly.

## Limits

| Limit | Value | Where | What happens |
|---|---|---|---|
| `ProcessExecutor.MaxNodeEntriesPerCommand` | 1000 | per command | The run stops; each queued token gets a `LoopLimitExceeded` incident. |
| `ProcessExecutor.MaxTokensPerInstance` | 1000 | per instance | A split that would exceed it takes no flow: a `TokenLimitExceeded` incident on the splitting token. |
| `ProcessExecutor.MaxVariableDepth` | 32 | incoming variables | `ExecutionException(InvalidVariables)`. |
| `ProcessExecutor.MaxErrorMessageLength` | 4000 | `FailJob.ErrorMessage` | Cut to the limit, ending in `…`. |
| `ExpressionCompiler.MaxStringLength` | 65 536 | strings built by expressions | Evaluation error, so an incident. |
| `BpmnParser.MaxElementDepth` | 256 | BPMN XML nesting | `InvalidXml` at deploy. |
| `BpmnParser.MaxIdLength` | 255 | every element id, the process id (the process key) among them | `InvalidAttribute` at deploy, once, without the id; the element is not read. |
| `BpmnParser.MaxReportedErrors` | 100 | errors listed for one document | Later errors are dropped; one last `TooManyErrors` entry says so. |
| `TimerSpec.MinimumCycleInterval` | 1 s | timer cycles | `InvalidTimer` at deploy, `TimerError` incident for an expression. |
| `ServiceTask.MinRetries` to `ServiceTask.MaxRetries` | 1 to 100 | `ext:retries` | `InvalidAttribute` at deploy. |
| `TimerCycle.MaxCalendarSteps` | 1000 | year and month cycles | First occurrence: a TimerError incident (a timer start event is refused at deploy). Later occurrences: the cycle stops (no further occurrence). |

An id is limited, a reference to one is not: the values of `sourceRef`, `targetRef`, `default` and `attachedToRef` are echoed in
the errors as written (a dangling flow names both ends). The echo is bounded by the size of the document, which the API limits,
and by the 100 errors; it is not multiplied by the number of elements as an over-long id once was.

Tokens created by non-interrupting boundary firings are never refused, but they count toward MaxTokensPerInstance. An endless reminder whose path waits adds one token per firing; past 1000, every later split in that instance raises TokenLimitExceeded.

## Timers

A cycle fires on its grid `start + k·interval`; the grid starts at the cycle's own start, or when the timer was
created if it has none. Missed grid times count against `Rn`. A job is always scheduled on the first grid time
strictly after now, so after an outage a cycle fires once, not once per missed occurrence
(`Engine.Core.Timers.TimerCycle`). A cycle with every occurrence in the past schedules nothing. Timer start
events are scheduled by the runtime with the same routine; their values cannot be expressions.
