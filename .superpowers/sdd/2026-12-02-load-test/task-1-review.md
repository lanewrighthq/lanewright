# Plan 5 Task 1 review (Sonnet / medium) — 45ae65e..8214520
**Verdict:** fix first (small fixes only). Critical: 0. Important: 2.

Checked: build with `-warnaserror` is clean (0 warnings, 0 errors). `dotnet test BpmnEngine.slnx --list-tests` finds only Engine.Core.Tests and Engine.Integration.Tests; Engine.LoadTests is not in the normal suite. `git ls-files artifacts` is empty; `.gitignore` covers `.env` (line 7) and `artifacts/` (line 66). No tuning, schema, index or migration change (src diff = 3 modifiers + 2 InternalsVisibleTo). I did not run the integration suite, load.ps1, docker or any database.

## Critical
None.

## Important

1. **Disk budget check ignores WAL growth and run growth (T4).** `tests/Engine.LoadTests/env/load.ps1:190-197` (`Get-UsedBytes`, `Assert-DiskBudget`), used at `:262` (clone) and `:290` (seed). "Used" is what is on disk now (volume + artifacts + image). "Planned" is only the template size (clone) or `instances * 7000` (seed). The check never adds the WAL that can still grow up to `max_wal_size` (16 GB), nor what a run writes. Units are right (`du -sk` * 1024; limit * 2^30, documented). Scenario: the report's own table says a template plus two 30-minute run databases reach 87 GiB. When the second clone is made, the check sees only what is on disk now (the WAL may be well below its cap) plus 12.6 GiB for the clone, so it passes. The run then grows the database and the WAL and goes over 80. The one gate the plan relies on does not stop the case the report itself marks "over budget". Fix: add named reserve settings next to `$DiskBudgetGb` (WAL cap minus WAL now; a run-growth allowance per clone) and add them to the planned bytes; test that the script passes them.
2. **DRY: same logic and same strings in several files (owner rule: mandatory).**
   - Loopback test copied: `Hosting/DatabaseGuard.cs:83-88` (`IsThisMachine`) and `Hosting/LoadHost.cs:80-89` (`IsLoopback`): same "localhost or IPAddress.IsLoopback after trimming brackets". Make one helper and use it in both.
   - Config key typed twice: `Hosting/LoadHost.cs:19` (`ConnectionStringKey`) and `Commands/ToolSettings.cs:8` (`ConnectionString`), both `"Engine:ConnectionString"`. Use one constant.
   - Engine-owned names typed as literals: `Commands/SeedCommand.cs:37` (`--Host:Roles=worker`; the host owns `WorkerRole`/`RolesKey` in `src/Engine.Host/EngineHostOptions.cs:14-16`), `SeedCommand.cs:42` (`Engine:MaxPoolSize`), `LoadHost.cs:49-50` (`Auth:Authority`, `Auth:Audience`). A rename in the engine would break the tool silently. Make them named constants in one place and add a test that binds them to the real options (build the host, read the options).

## Minor

1. **Vacuous assertion.** `tests/Engine.Integration.Tests/Load/DatabaseGuardTests.cs:73` asserts the script contains `"5432"`. The script has `$PgPort = 55432` (`load.ps1:35`) and "5432" is a substring of "55432", so it passes even if the port rule is deleted. Assert the line `$SharedServerPort = 5432` with a regex.
2. **`Assert-Settings` is dead code.** `load.ps1:58-62` compares the constant 55432 to 5432 and can never throw. The real protection is the compose mapping and `DatabaseGuard`. Remove it or make it check something that can change (the port text in the compose file).
3. **T6 script test is a blacklist.** `LoadEnvironmentTests.The_script_names_no_container_of_the_owners...` only checks that a few foreign words are absent. A new `docker rm -f other` would pass. Better: assert every `docker ` line uses `$ContainerName`, `$ComposeProject` or the compose file. The script is safe today by reading (all docker calls use `bpmn-load-pg` or project `bpmn-load`; `destroy` needs `-Force`; `down --volumes` is project-scoped), so this is test strength only.
4. **Guard accepts any non-local host.** `DatabaseGuard.cs:38` refuses 5432 only on this machine's loopback (J21 says so). A remote host with an `engine_load_*` database passes. Accepted by J21; noted only.
5. **Half-made database on failure.** `Invoke-CreateDb` (`load.ps1:244-248`) leaves a database without the extension if `CREATE EXTENSION` fails, and the next `createdb` says "exists". Drop it by name in a catch.
6. **Verb names are literals in `Program.cs:55-61`**, while `BudgetCommand.cs:18-19` and `DatasetCommand.cs:11` use constants. Pick one style.
7. **Docker VHDX growth is not counted** (+5.3 GB measured in Task 1). Counted usage is volume + artifacts + image, as the plan lists; say so in the Task 3 report.

## Spec / safety / rule checks (pass unless listed above)
- T6: every docker call in `load.ps1` is on `bpmn-load-pg`, project `bpmn-load`, or an image id read from that container. Compose publishes `127.0.0.1:${LOAD_PG_PORT}:5432` (55432); volume, container and network carry the `bpmn-load` prefix; the password is `${POSTGRES_PASSWORD:?}` (no value in the file). `.env` is generated with random values and never printed (a test scans the print lines).
- T4: one named setting `$DiskBudgetGb = 80` (`load.ps1:30`), checked before seed and before clone, tested for presence. See Important 1 for what is counted.
- J1: `Payloads.Text` is a SHA-256 chain; stored size is asserted with `pg_column_size` and TOAST. J2: `InstancePlan` has `Route` and `Index`; `RouteSequence.For` is the one function; exact 40/40/20 asserted. J3/T5: `CREATE EXTENSION` in `createdb`, container only. J18: key from `Load:SigningKey`, generated into git-ignored `.env`.
- Data access: the tool's SQL is constant text with `$1` parameters (`Database/StatSql.cs`). In PowerShell, database names reach SQL only after `Assert-LoadName` (anchored, case-sensitive pattern) and `ALTER DATABASE` quotes the name. No injection path found.
- No empty catch. `DatabaseGuard.Parse` and `LoadTokens.Decode` rethrow a new message without the inner exception on purpose (the inner text may quote a secret). Disposables use `await using`. I/O is async except startup reads of embedded files.
- Test quality: the new tests can fail. The report shows RED with `new string('x', n)` (2 tests fail). `Seed_is_the_stationary_half_and_half`, `Seeded_instances_carry_the_route...`, `Run_refuses_a_dataset_that_does_not_match` and the DiskBudget boundary test assert exact numbers. Weak spots are Minor 1 and 3 only.

## Deviations judged
1. Namespace `Populations` instead of `Population`: acceptable (real name clash; type names unchanged).
2. `InstancePlan` has `Route`; `Payloads.Variables(plan, profile)`: acceptable, it is what J2 asks.
3. `LoadTokens` as an instance from config: acceptable and better (J18 wants a setting).
4. `LoadHandlerMode` enum and `TimeProvider` in the handler: acceptable (testable; J7 `ignore` mode is Task 2).
5. Extra `LoadProfile` fields and `Read`: acceptable (needed by seed and ci).
6. `Estimated` flag on counts: acceptable; sums only, within `RunRules.EstimateTolerance`.
7. J1 compression bound 30 % instead of 10 %: acceptable. Base64 text cannot do better in a gzip test; the real check is the stored size (asserted and measured), and the repeated-text control keeps the test honest.
8. Extra verbs and files (`budget`, `dataset clone`, `DiskBudget`, `Commands/`): acceptable; they serve T4 and J19 and are small.
9. Repo suites run on the dedicated container: acceptable (S6/G8 mode; T6 forbids the shared one).
10. Step 7 only half done (token and `/me`, no modeler page): acceptable, it needs a person; leave it open for the owner.
11. `seed` refuses a template that has a dataset file; `clone` drops its half-made clone: acceptable and safe.

## Fix re-review (Sonnet / low) — 8214520..263ce1e
**Verdict:** ready. Build with `-warnaserror`: 0 warnings, 0 errors. No change under `src/`. I did not run tests, load.ps1, docker or a database.
- Important 1 closed: `load.ps1:220-233` passes added bytes, run-database count, `$RunGrowthGb * 1GB` (2^30), WAL now and `max_wal_size`; `DiskBudget.cs:41-50` adds them; limit stays 80 GB (2^30). Units match; used already holds the WAL now, so only cap minus now is added (no double count). Clone counts count+1 (`:305`), seed counts existing clones (`:333`). `DiskBudgetTests.cs:91-101` (exact sums, second clone refused) and `:104-105` would fail if the arithmetic broke.
- Important 2 closed: one `Loopback.IsHost` (`Loopback.cs:9`) used by `DatabaseGuard.cs:84` and `LoadHost.cs:85`; keys in `SettingKeys.cs`, built from engine constants/`nameof`; `SettingKeysTests.cs:19-41` binds them to the real options.
- Minor 1 closed: regex on the exact `$SharedServerPort` line (`DatabaseGuardTests.cs:75`). Minor 2 closed: `Assert-Settings` (`load.ps1:62-71`) now checks the port range and the compose mapping. Minor 5 closed: drop in catch, then throw (`:269-277`, not swallowed). Minor 6 closed: verb constants (`Program.cs:16-20,64-68`).
- New (Minor, no fix needed): `$RunGrowthGb = 17` is a named setting, but the allowance counts the full growth for runs that already ran, so the gate is conservative. Also `dropdb` exit code is not checked in the catch; the throw still reports the failure.
