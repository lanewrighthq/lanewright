<p align="center">
  <img src="assets/brand/lanewright-icon.svg" width="96" alt="Lanewright logo">
</p>

<h1 align="center">Lanewright</h1>

<p align="center">Open-source BPMN engine for .NET</p>

Lanewright runs BPMN process models on .NET and PostgreSQL. It comes with an HTTP API and a browser modeler that draws
only what the engine can run.

> **Status: early development.** There is no release yet. The API, the database schema and the configuration can change
> without notice.

## What is in the box

- **Engine** (`src/`): parses and validates BPMN XML, runs process instances, and keeps their state in PostgreSQL.
- **HTTP API**: deploy definitions, start and cancel instances, read history, set variables, retry incidents, and list,
  claim and complete user tasks. Callers are authenticated with OpenID Connect bearer tokens.
- **Worker**: a job executor for service tasks and timers, an outbox dispatcher and scheduled maintenance. The API and
  the worker run in one process or on separate nodes (`Host:Roles`).
- **Modeler** (`modeler/`): a static page built on [bpmn-js](https://github.com/bpmn-io/bpmn-js). It opens and saves BPMN
  XML, deploys to the engine and marks the elements the engine refused.

## Supported BPMN elements

| Group | Elements |
|---|---|
| Events | Start event, timer start event, end event, terminate end event, intermediate timer event, boundary timer event (interrupting and non-interrupting) |
| Tasks | Service task, user task |
| Gateways | Exclusive gateway, parallel gateway |
| Structure | Sub-process, sequence flows with conditions and defaults |

Pools, lanes, text annotations and groups can be drawn and are accepted by the parser; they do not change how a process runs.

The modeler and the engine share one contract file (`modeler/engine-contract.json`). Tests on both sides compare it with
the parser, so the modeler cannot offer an element the engine does not run.

## Requirements

| Tool | Version |
|---|---|
| .NET SDK | 10.0.4xx (see `global.json`) |
| PostgreSQL | 17 |
| Node.js and npm | Node 24, npm 11 (modeler only) |
| Docker | Only for the integration tests, unless you point them at a running PostgreSQL server |

## Build and test

From the repository root:

```
dotnet build BpmnEngine.slnx -warnaserror
dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj
dotnet test --project tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj
```

The integration tests start a `postgres:17-alpine` container. To use a running server instead, set the environment
variable `ENGINE_TEST_POSTGRES` to its connection string; the role needs `CREATEDB`.

The modeler:

```
npm --prefix modeler ci
npm --prefix modeler run typecheck
npm --prefix modeler test
npm --prefix modeler run build
```

## Run the engine

The host does not start without a database and an identity provider. These three settings have no default:

| Setting | Meaning |
|---|---|
| `Engine:ConnectionString` | The PostgreSQL database. The host creates the schema at start. |
| `Auth:Authority` | The OpenID Connect issuer whose tokens the API trusts. |
| `Auth:Audience` | The audience those tokens must name. |

```
dotnet run --project src/Engine.Host -- \
  --Engine:ConnectionString="Host=localhost;Database=engine;Username=postgres;Password=<password>" \
  --Auth:Authority=https://<your-identity-provider> \
  --Auth:Audience=<audience>
```

The development launch profile listens on `http://localhost:5080`. Then start the modeler with `npm --prefix modeler run dev`.

Every setting, the roles, the health endpoints, logging and telemetry are described in
[docs/operations/engine-host.md](docs/operations/engine-host.md). The modeler has its own page:
[docs/operations/modeler.md](docs/operations/modeler.md).

## Repository layout

| Path | Content |
|---|---|
| `src/Engine.Core` | Parser, validator and the execution model; no database |
| `src/Engine.Expressions` | The expression language for conditions and values |
| `src/Engine.Persistence` | PostgreSQL storage and schema migration |
| `src/Engine.Runtime` | Command processing, job executor, outbox, maintenance |
| `src/Engine.Api` | The HTTP API |
| `src/Engine.Host` | The executable |
| `modeler/` | The browser modeler |
| `tests/` | Unit, integration and load tests |
| `docs/` | Operations and performance notes |

## How it was built

Season 0 of the video series shows the code at the end of phase one (tag [`phase-1`](https://github.com/lanewrighthq/lanewright/tree/phase-1)). Each episode has a video, and most
have an article that explains the decisions.

| Episode | Topic | Video | Article |
|---|---|---|---|
| Trailer | Why a BPMN engine for .NET, and why with AI | [Watch](https://youtu.be/ubzFMyetSDQ) | |
| 2 | Running BPMN without a database | [Watch](https://youtu.be/qmTwEsf-ZMo) | [Read](https://medium.com/lanewrighthq/the-token-model-and-the-state-machine-79441665b16b) |
| 3 | Writing our own expression language | [Watch](https://youtu.be/e5tHS7dxvOg) | [Read](https://medium.com/lanewrighthq/why-not-an-existing-script-engine-79d2db97be4e) |
| 4 | Storage and concurrency | [Watch](https://youtu.be/xpbVBYjQEQU) | [Read](https://medium.com/lanewrighthq/what-happens-when-two-commands-arrive-together-a0647ba74349) |
| 5 | Jobs, timers and the outbox | [Watch](https://youtu.be/mqLutbAIfo4) | [Read](https://medium.com/lanewrighthq/what-if-a-step-runs-twice-bec7bb4266aa) |
| 6 | The API and its security | [Watch](https://youtu.be/kFaP8SWKyaI) | [Read](https://medium.com/lanewrighthq/an-error-response-must-never-leak-a-secret-and-the-test-for-it-d85458b03a2d) |
| 7 | The contract between the modeler and the engine | [Watch](https://youtu.be/K7aQlXtRHZ8) | |
| 8 | The load test: what broke | [Watch](https://youtu.be/qVYOgu970Hc) | |
| 9 | How it was built with AI | [Watch](https://youtu.be/fOoZZ-bHZ9k) | |

## Contributing

Bug reports and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. To report a security problem,
follow [SECURITY.md](SECURITY.md) and do not open a public issue.

## License

[Apache License 2.0](LICENSE)
