# The engine host

`Engine.Host` is the one executable of the engine. It picks the roles of a node, binds and validates every options
class, sizes the connection pool, serves the health endpoints, exports telemetry and times the shutdown. Everything
is configured through the .NET configuration: `appsettings.json`, environment variables (`Engine__Jobs__BatchSize`)
and the command line (`--Engine:Jobs:BatchSize=64`).

An unconfigured host does not start: `Engine:ConnectionString` has no default, and a value out of range stops the host
at start with a message that names the option.

## Roles

`Host:Roles` is a comma-separated list of `api` and `worker`, in any case; the default is `api,worker`. An empty
value or any other name stops the host while it is built.

| Role | What it adds |
|---|---|
| `api` | The HTTP API. |
| `worker` | The loops: the job executor (service tasks, timers, timer starts), the outbox dispatcher and the maintenance. |

Every role prepares the database at start (the schema and the monthly partitions) and serves the health endpoints, so
a worker-only node still answers probes. Every configuration section is bound in every role, but an options class is
validated only by the role that uses it: `Api:*` on a worker-only node is ignored, even if it is wrong.

## Listening address

The address is Kestrel's own setting, not the engine's: `--urls=http://0.0.0.0:8080` or `ASPNETCORE_URLS`. TLS, forwarded
headers, CORS, rate limits and request timeouts are not configured by the host; they belong to the deployment in front of it.

## Configuration

Each section binds to one options class. The defaults are the ones in the code.

| Section | Options class | Key defaults |
|---|---|---|
| `Engine` | `EngineOptions` | `ConnectionString` (required, no default), `MigrateOnStartup` `true`, `MaxPoolSize` unset (sized by the roles, see below), `MaxAutoPrepare` unset (the connection string's value, else 64) |
| `Engine:Commands` | `CommandProcessorOptions` | `MaxStateBytes` 262144, `MaxConflictRetries` 10, `ConflictBackoffBase` 5 ms, `ConflictBackoffMax` 200 ms |
| `Engine:Jobs` | `JobExecutorOptions` | `BatchSize` 32, `MaxConcurrency` 16, `TimerConcurrency` 4, `PollInterval` 500 ms, `LeaseDuration` 60 s, `HandlerTimeout` 30 s, `ShutdownGrace` 2 s, `RetryBackoffBase` 10 s, `RetryBackoffMax` 10 min |
| `Engine:Outbox` | `OutboxOptions` | `BatchSize` 500, `PollInterval` 250 ms |
| `Engine:Maintenance` | `MaintenanceOptions` | `Interval` 1 h, `MonthsAhead` 2, `RetentionMonths` 12, `IdempotencyRetention` 24 h, `DeleteBatchSize` 10000 |
| `Engine:Health` | `HealthOptions` | `JobLagDegraded` 10 s, `JobLagUnhealthy` 60 s, `OutboxLagDegraded` 30 s, `OutboxLagUnhealthy` 5 min |
| `Host` | `EngineHostOptions` | `Roles` `api,worker`, `ShutdownTimeout` 30 s |
| `LogFile` | `LogFileOptions` | The daily log file, see Logging: `Path` `logs/engine-.log` (empty: no file), `RetainedFileCountLimit` 31, `FileSizeLimitBytes` 100 MiB |
| `Telemetry` | `TelemetryOptions` | `OtlpEndpoint` unset (no OpenTelemetry), `ServiceName` `bpmn-engine` |
| `Api` | `ApiOptions` | `MaxRequestBodyBytes` 1 MiB, `MaxDeploymentBytes` 4 MiB, `DefaultPageSize` 50, `MaxPageSize` 200 |
| `Auth` | `AuthOptions` | `Authority` and `Audience` (both required, no default; the authority is an absolute https URI, or http when `RequireHttpsMetadata` is `false`), `RequireHttpsMetadata` `true`, `TenantClaim` `tenant`, `UserClaim` `sub`, `GroupsClaim` `groups`, `RoleClaim` `roles`, `RequireTenantClaim` `false` |

`Auth` is validated by the API role only, like `Api`: a worker-only node needs no identity provider. The API trusts the
tokens of `Auth:Authority` (signing keys from its OpenID Connect metadata) that name `Auth:Audience`. The claims are read
by the names above, as the identity provider issued them (no claim-name mapping): one claim per group and per role. A
token without the tenant claim is for the `default` tenant, unless `Auth:RequireTenantClaim` is `true`, which refuses it.
A claim that is invalid (a tenant outside `[A-Za-z0-9][A-Za-z0-9._-]{0,63}`, a user or group longer than 256 characters
or with a character the database cannot store, a missing user) or that has more than one value (tenant, user) is refused
with `403 invalid-identity`; it is never replaced by the default.

### Roles and tenants

The roles are values of the `roles` claim of the token (one claim per role). A token with none is a normal user.

| Role | May |
|---|---|
| `engine-admin` | Everything: deploy and read definitions, start and read instances and their history, cancel, set variables, retry incidents, and list, claim and complete any task |
| `engine-deployer` | Deploy and read definitions |
| `engine-service` | Read definitions, start and read instances and their history |
| none (a user) | `GET /me`, and the tasks: list their own (`assignee` is their user id) or those of their groups, claim and complete the ones they are a candidate for |

**A multi-tenant installation must set `Auth:RequireTenantClaim` to `true`.** With the default `false`, a token without the
tenant claim (a claim mapper missing at the identity provider, say) is for the `default` tenant, with no sign that
anything is wrong.

Rules the host adds to the options classes' own: `Engine:ConnectionString` must not be blank, and
`Host:ShutdownTimeout` must be at least `Engine:Jobs:ShutdownGrace` plus 5 s.

## Connection pool

A node holds at most `Engine:MaxPoolSize` connections. When it is not set, the host sizes the pool by the roles of the
node. At start it asks the server for its limits and logs a warning (`PoolExceedsServer`) when the pool is larger than
the connections the server leaves to ordinary roles; a server that cannot be asked is logged and the node runs on.

```
Per node:  pool = A + W            (Engine:MaxPoolSize, when set, replaces the sum)
           A = 32                                         if the node has the api role, else 0
           W = Jobs:MaxConcurrency + Jobs:TimerConcurrency + 4   if it has the worker role, else 0
               (4 = job acquisition, outbox dispatcher, maintenance, health checks)
Cluster:   Σ pool over every node that can run at once (include the rolling-deploy surge)
             ≤ max_connections − superuser_reserved_connections − reserved_connections − 10
               (10 = migrations, psql sessions, monitoring, replication)
Example:   max_connections 200, 4 api+worker nodes + 1 surge node at the defaults:
           5 × (32 + 16 + 4 + 4) = 280 > 200 − 3 − 0 − 10 = 187  →  set Engine:MaxPoolSize = 37 (5 × 37 = 185)
Sizing:    an api node holds a connection ~2 round trips per command; at 4000 commands/s and ~4 ms held,
           the cluster needs about 16 busy connections (Little's law), so 32 per api node is headroom, not need.
```

The pool size is `Engine:MaxPoolSize` and nothing else: the host always sets it (from the roles when the operator does
not). A `Maximum Pool Size` (or `MaxPoolSize`) in the connection string as well stops the host at start, with a message
that says to use `Engine:MaxPoolSize`: the option would replace the keyword without a word. (`Max Auto Prepare` works the
other way round: `Engine:MaxAutoPrepare` wins over the connection string, and the connection string wins over the default
of 64.)

## Shutdown

`Host:ShutdownTimeout` (30 s) is how long the host waits for its services to stop. On a stop signal the job executor
asks its running handlers to stop and gives them `Engine:Jobs:ShutdownGrace` (2 s). A handler that ends inside the
grace gives its job back at once, with no attempt counted. A handler that does not keeps the lease of its job, which
runs out on its own, so that no second worker runs the job beside it. The timeout leaves room for that grace, for
Kestrel to drain the requests in flight, and for the last commits; that is why it must be at least the grace plus 5 s.

An orchestrator's termination grace period must be longer than `Host:ShutdownTimeout`.

## Uploads

An upload larger than 64 KB is buffered by ASP.NET Core in a temporary file, so the host needs a writable temporary
directory (the system's, or the one `ASPNETCORE_TEMP` names). When it has none (a full disk, a read-only root file
system), every larger deployment is refused with 400 "not a valid multipart form", and the host logs the I/O error as a
warning, `UploadUnreadable`, with the exception.

## Service task failures

A service-task handler's exception is the failure the engine stores: `"{Type}: {Message}"` becomes the message of the
incident and of the history event, is kept for the history retention (`Engine:Maintenance:RetentionMonths`), and is shown
by the API to `engine-admin` (incidents) and to `engine-admin` and `engine-service` (history) callers. **A handler must put
no secret and no system detail the tenant should not see in an exception message** (a host name, an SQL statement, a
login). The same message is also in the log file (see Logging).

## Idempotency-Key

Every command of the API (start, cancel, set variables; the task and incident commands) takes an optional
`Idempotency-Key` header. The API passes it to the engine unchanged, and the engine applies it.

Optional, 1 to 128 characters. A key names one command on one target, for the whole tenant, for at least 24 hours (the
default of `Engine:Maintenance:IdempotencyRetention`). A request whose key was applied before is not run again: it gets
the first request's status and body, with the header `Idempotent-Replayed: true`. A key is matched on the command and
its target - the process key for a start; the instance, task or incident id otherwise - and never on the body: the same
key on the same target with other variables, another business key or another reason is a replay of the first request,
and its body is ignored. A replay is answered to whoever sends the key: for a task that is already gone, the API cannot tell
who could have completed it, so a retry with the key and the task id gets the first answer, which holds only the instance id.
The same key on another command or target is refused with 422 `idempotency-key-reused`. After
that time the key is forgotten when the maintenance runs, and may be used again.

Only worker nodes expire keys: the maintenance is a loop of the `worker` role (hourly, `Engine:Maintenance:Interval`). So
a key lives between the retention and the retention plus one interval, and in a cluster without a worker node it lives
for good. An empty or longer key is refused with 400 `invalid-input`.

## Health endpoints

All three answer without a token, in every role.

| Endpoint | Checks | Use |
|---|---|---|
| `GET /health/live` | none | Liveness: the process answers. |
| `GET /health/ready` | `engine-database`, `engine-started` | Readiness: the database answers and the host has started every service. |
| `GET /health` | all five | Monitoring. |

The health endpoints are probes of the host, not operations of the API. They are the exception to the API's rule that every
error body is an RFC 7807 problem: `/health/ready` answers 503 as `text/plain` and `/health` in its own JSON shape (below),
they are not in the OpenAPI document, and they are not counted in `engine.api.problems`. (Kestrel's own refusals, such as an
oversized header, are the other exception.) `/health` runs four database queries, one of them the outbox scan, for a
caller who needs no token, and `/openapi/v1.json` is generated on each request: do not route `/health*` and `/openapi` from
the public side, or cache them.

`/health` answers `{ "status": "Healthy", "entries": { "<check>": { "status": "Healthy", "description": "…" } } }` with
the checks `engine-database`, `engine-jobs`, `engine-outbox`, `engine-partitions` and `engine-started`. The report has
no exception text. An unhealthy report is an HTTP 503; healthy and degraded are 200. The lag checks (`engine-jobs`,
`engine-outbox`) use the `Engine:Health` thresholds and are not part of readiness: a lagging node still serves.

## Logging

The engine and the API log through `ILogger`, as always. The host adds a daily rolling log file, written by Serilog as one
more logger provider next to the console (and, on Windows, the Event Log): every provider keeps the filters of the
`Logging` section, which is where the levels are set, for all of them. The default is `Information`, and
`Microsoft.AspNetCore` `Warning`.

| | Default |
|---|---|
| File | `logs/engine-<yyyyMMdd>.log`, rolled every day (`LogFile:Path`; an empty path switches the file off) |
| Where | A relative path is relative to the application's folder (where the host's files are), whatever the working directory of the process is, so a Windows service writes next to its files and not to `System32`. An absolute path is used as it is |
| Kept | 31 files (`LogFile:RetainedFileCountLimit`); older ones are deleted when a new file starts |
| Size | 100 MiB a file (`LogFile:FileSizeLimitBytes`); past it the file rolls on (`engine-<date>_001.log`) instead of growing or stopping |
| Entry | `2026-12-02 12:00:00.000 +03:00 [INF] Category: message`, and under an entry that has one the exception: its type, message and stack trace. Nothing is summarized or left out |

Change them like any setting, for example `--Logging:LogLevel:Default=Debug`, `--Logging:LogLevel:Engine.Runtime=Warning`,
`LogFile__Path=/var/log/engine/engine-.log` or `LogFile__RetainedFileCountLimit=7`. A level for one provider only is
`Logging:Console:LogLevel:Default` (`Logging:EventLog:...`, `Logging:Serilog:...` for the file).

**Protect the log like a secret store, wherever it goes.** An exception is logged with its message, and a message that
comes from outside the engine (the database, a service task's handler, the identity provider's library) can carry a data
value or, in the worst case, a secret. That text reaches every provider that is on: the file, the **console** (every entry
too, with its exception) and the telemetry (see Telemetry). Give the folder to the service account only, and do not ship or
share the files before that is decided (a central log collector is a decision of its own). The engine's own log calls never
write a token, a password, an authorization header, a cookie or a connection string.
## Telemetry

OpenTelemetry is registered only when `Telemetry:OtlpEndpoint` is set, so that a node without a collector has no
exporter failing in the background. It exports all three signals, logs, metrics and traces, over OTLP/gRPC, as the
service `Telemetry:ServiceName`. The meters and the database spans are what .NET and Npgsql emit; the request spans come from
`OpenTelemetry.Instrumentation.AspNetCore`, the host's one instrumentation package (the framework's own request span has
no route, method or status).

| Signal | What is exported |
|---|---|
| Logs | Every entry of the log, as it reaches the other log providers (the file, see Logging): level, category, the rendered message and the exception. The OpenTelemetry provider is one more next to the file, not instead of it |
| Metrics | `Engine.Runtime`, `Engine.Api`, `Microsoft.AspNetCore.Hosting` (requests, with the route and the status), `Microsoft.AspNetCore.Server.Kestrel` (connections), `Microsoft.AspNetCore.Authentication`, `Microsoft.AspNetCore.Authorization`, `System.Runtime` (GC, thread pool, memory), `Npgsql` (the connection pool) |
| Traces | `Engine.Runtime`; one span per API request, named `GET /tasks`, with the method, the route and the status (`/health/*` is left out: the probes say nothing about the API, and the metrics still count them); `Npgsql`, one span per command with the SQL text and the database name, **only inside another activity** (an API request, an engine command): the idle polling of a worker has no parent and makes no span |

What a span and a log never carry: the value of a query string (it holds user ids, as `?assignee=`), the `Authorization` header,
cookies or tokens. The instrumentation redacts the values of the query (its default) and records no header. The engine's
data source has a fixed name, `engine`, so the Npgsql pool metrics (tagged with the name) do not carry the connection string,
which is the default name (host, user, database, options); the host also removes Npgsql's `db.npgsql.data_source` span tag.
The SQL text has parameter names and no values. Tests fail if any of this changes.

**Exceptions are not redacted (Q9).** A span of a failed database command carries the exception's type, message and stack
trace, and a log record carries the exception too, like the log file and the console do: all of them hold what the exception
says, which can include a data value. Treat the collector and its storage like the log file.

**Local development.** `appsettings.Development.json` sets `Telemetry:OtlpEndpoint` to `http://127.0.0.1:4317` (the
collector of a local SigNoz, gRPC), and `Properties/launchSettings.json` starts the host as `Development`
(`dotnet run --project src/Engine.Host`), so a developer's node exports there. The SigNoz UI is at `http://localhost:18099`.
`appsettings.json` has no endpoint: a node in any other environment exports nothing until the setting (or
`Telemetry__OtlpEndpoint`) is given. The tests clear it.