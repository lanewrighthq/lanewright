# Task 0: retarget to net10.0 (P20)

Commit: `a3da547` `build: retarget to net10.0`, on `feat/engine-api`. It sits on top of `9778271` (the Plan 3 document, committed while this task ran), so it is the first code commit of Plan 3.

## Correction to the commit message

The body of `a3da547` says that test filters are now `--filter-class` / `--filter-method` and not `--filter`. **That is wrong.** I wrote it before checking. Under the new runner, VSTest-style `--filter` still works:

| Command (`dotnet test tests/Engine.Integration.Tests --no-build --filter …`) | Result |
| --- | --- |
| `"FullyQualifiedName~Layering"` | 2 tests ran |
| `"FullyQualifiedName~Layering\|FullyQualifiedName~MaintenanceTests"` | 14 tests ran |
| `"FullyQualifiedName~NoSuchTestAnywhere"` | "Zero tests ran", exit code 8 |

`--filter-class` and `--filter-method` work as well. The `--filter` commands in the Plan 3 steps need no change. I did not amend the commit, because the standing rules forbid it. It is not pushed, so it can be reworded if the controller wants that.

## Changes

- **SDK:** `global.json` pins `10.0.404`, with `rollForward: latestFeature`.
- **`global.json` also has `"test": {"runner": "Microsoft.Testing.Platform"}`.** Without it, every `dotnet test` fails on the .NET 10 SDK: `microsoft.testing.platform.msbuild` 2.5.2, which comes with `xunit.v3` 4.0.3, raises "Testing with VSTest target is no longer supported ... on .NET 10 SDK and later". The opt-in is the fix that the error names. `dotnet test BpmnEngine.slnx` works unchanged.
- **Target framework:** `net10.0` in `Directory.Build.props`, the only place it is set. The "net9.0 is temporary" comment is gone.
- **Leftovers:** that comment was the only R19 note in code. `src/Engine.Core/CONTRACT.md` does not mention net9.0, and there is no README. After the change, `git grep` finds no `net9`, `.NET 9`, `9.0.203` or `9.0.23` outside `docs/superpowers/plans` and `.superpowers`, which I did not edit.

## Package versions

| Package | Before | After |
| --- | --- | --- |
| Microsoft.Extensions.Diagnostics.HealthChecks | 9.0.23 | **10.0.15** |
| Microsoft.Extensions.TimeProvider.Testing | 11.0.1 | **10.0.0** |
| Microsoft.Extensions.DependencyInjection, Diagnostics, Hosting, Hosting.Abstractions, Logging, Options | 10.0.15 | unchanged (already the newest 10.0.x) |
| Npgsql | 10.0.4 | unchanged |
| Dapper | 2.1.100 | unchanged |
| Microsoft.NET.Test.Sdk | 18.12.0 | unchanged (no 10.0.x line) |
| Testcontainers.PostgreSql | 4.17.0 | unchanged (no 10.0.x line) |
| xunit.v3 / xunit.runner.visualstudio | 4.0.3 / 4.0.1 | unchanged (no 10.0.x line) |

- No `Microsoft.AspNetCore.*` package is referenced yet. The HealthChecks package is `Microsoft.Extensions.Diagnostics.HealthChecks`.
- Across the 69 resolved packages, no `Microsoft.*` or `System.*` package comes from a line newer than 10.0 (checked in every `project.assets.json`). Restore ran only through `dotnet build` against nuget.org.
- **TimeProvider.Testing:** its only 10.0.x release is 10.0.0. Newer releases of the 10 band exist (10.1.0 to 10.11.1). I followed "10.0.x lines" literally, and every test passes on 10.0.0.

## Warnings fixed

The .NET 10 analyzers raised CA1873 ("evaluation of this argument may be expensive and unnecessary if logging is disabled") at two places. Nothing was suppressed and no rule was turned off.

1. **`JobExecutor.EndAbandonedAsync`:** `ended.Exception?.GetBaseException()` is now read into a local before the log call. A level guard would have been wrong here: reading `Task.Exception` also marks the task's exception as observed, so it must happen at every log level.
2. **`EngineMaintenance`** (`string.Join` as an argument): an `IsEnabled` guard did not satisfy the analyzer, either combined with the count check or nested inside it. Now `Log.PartitionsDropped` takes the `IReadOnlyList<string>`, and the generated log method joins it only when it logs.
   - The message text is the same.
   - The structured property `Partitions` is now the list instead of a joined string.

## Test evidence

A retarget adds no behaviour, so there is no RED step for it. For the one code change whose output could differ, I added assertions to `MaintenanceTests.RunOnce_drops_expired_partitions`: the message is `Dropped the expired partitions a, b, …` and names `history_event_y2026m01`.

- Against the old `string.Join` code: 1/1 passed (run with `-p:TreatWarningsAsErrors=false`, only because CA1873 still blocked the build).
- After the change: 1/1 passed.

Final verification, after deleting every `bin` and `obj`:

| Run | Command | Result |
| --- | --- | --- |
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| 1 | `dotnet test BpmnEngine.slnx` | 1308/1308 (Core 915, Integration 393), 0 skipped |
| 2 | `dotnet test --project tests/Engine.Integration.Tests --no-build` | 393/393, 0 skipped |

The host disk had 15 GB free afterwards. Docker was not pruned.

## Concerns

1. The commit message sentence about filters is wrong (see the correction above).
2. `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` are VSTest packages. `dotnet test` no longer needs them under the new runner, but an IDE's test explorer may. I left them in place, because removing them was not part of this task.
3. The Plan 3 document warns that under `net10.0` a direct reference to a shared-framework package raises NU1510 in a project that references `Microsoft.AspNetCore.App`. No project does yet, so the present references build cleanly. The task that adds the web projects will meet it.

## Disputed findings

None.
