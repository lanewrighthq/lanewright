# Episode 1: Draw a process, deploy it, run it

- **Length:** 6 to 8 minutes
- **Status:** shot list only. The words are written after the development setup exists, because every step below must
  be run on camera exactly as written.
- **Needs:** a development setup that starts PostgreSQL, an identity provider and the engine with one command; a token
  for a user with the role `engine-deployer` or `engine-admin`.

## What the viewer must see

A process goes from a drawing to a finished instance, and the engine refuses a drawing it cannot run.

## Shot list

| # | Shot | What it proves |
|---|---|---|
| 1 | Start the stack with one command; the health endpoint answers | It runs on a laptop |
| 2 | Open the modeler; paste the token; **Check token** shows the user and the roles | The token stays in the page's memory only |
| 3 | Draw: start event, user task "Approve request", exclusive gateway, two service tasks, end event | The palette shows only what the engine runs |
| 4 | Deploy; the engine answers with the definition and its version | Deploy validates and versions |
| 5 | Start an instance through the API | One request starts a process |
| 6 | List the user tasks; claim and complete "Approve request" with a variable | The user task waits for a person |
| 7 | Read the instance history: the gateway took the branch the variable chose | Conditions are evaluated by the engine |
| 8 | Break the model on purpose (a service task without a handler type); deploy again | The engine refuses it, and the modeler marks the element |

## Open questions before the script

- Which identity provider does the development setup use, and how does the viewer get a token in one step?
- Is there a service task handler that can be shown without writing code on camera?
- Shot 8 follows `modeler/test/roundtrip/invalid/missing-handler-type.bpmn`. The other files in that folder are
  alternatives (`invalid-timer`, `no-outgoing-flow`, `invalid-condition`); pick the one with the clearest message.
