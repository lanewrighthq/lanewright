# Task 3: definition store (after the Task 2 follow-ups)

Commits:
- `948d9d3 fix(persistence): Task 2 review follow-ups`
- `feat(persistence): definition store with hash dedup, versioning and cache` (the commit after it)

All runs used plain `dotnet` commands; no `DOCKER_*` variable was set.

## Part 1: Task 2 review follow-ups
1. `NegotiateAsync`: the empty catch now writes "The Docker API version was not negotiated: {exception}" to
   `Console.Error`. It is still best effort.
2. The summary of `DockerApiVersion` says which daemon locations are read. Nothing is negotiated when
   `DOCKER_CONTEXT` is non-empty or `~/.testcontainers.properties` gives `docker.host` a value (pure helper
   `SetsDockerHost`, tested). As ruled, the current context of `docker context use` is not looked at (this machine's
   is `desktop-linux`); the summary says so.
3. `SchemaMigrator`: the unlock after a failure sits in its own try/catch; its error goes into
   `failure.Data["Engine.UnlockFailure"]` and the original is rethrown with `throw;`. After success an unlock error
   propagates.
4. `LoadScripts(IEnumerable<(string Name, byte[] Content)>)` is the new internal overload (`Script` is now
   internal). `MigrationScriptTests` covers ordering, a duplicate number and six bad names. Scripts with equal numbers
   are also ordered by name, so the duplicate message does not depend on resource order.
5. `PostgresFixture` passes `TestContext.Current.CancellationToken` to the negotiation (and its HTTP call),
   `StartAsync`, `MigrateAsync`, `OpenAsync` and `ExecuteNonQueryAsync`. A cancellation is not swallowed.

TDD: RED was a compile failure (`error CS0122: 'SchemaMigrator.Script' is inaccessible due to its protection level`).
GREEN: `dotnet build BpmnEngine.slnx -warnaserror` 0/0; `dotnet test BpmnEngine.slnx` 914 + 37 passed.

No automated test for 1 and 3, or for the `DOCKER_CONTEXT` branch of 2: they need a failing daemon query, a failing
unlock on an open connection, or a changed process environment.

## Part 2: Task 3
Built `Definitions/{DefinitionStore, DeployedDefinition, DefinitionLock}.cs` as the brief says. The `DefinitionStore`
XML remarks record F21 (compare only with the latest version, as the reading of spec 5.4).

- The lock is run with raw Npgsql (the brief's SQL uses positional parameters); the rest uses Dapper.
- Cache: `ConcurrentDictionary<(TenantId, Id), Lazy<Task<DeployedDefinition?>>>`. The shared load takes no
  caller's token; each caller waits with `WaitAsync(ct)`. The load removes its own entry (that entry only) when it
  finds nothing or throws, so this also holds when every caller has stopped waiting.

TDD: RED, `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~DefinitionStoreTests"`:
compile errors `CS0234 ... 'Definitions' does not exist` and `CS0246 ... 'DefinitionStore' could not be found`.
GREEN, same filter: 13/13 passed.

Mutation check (reverted, verified with `cmp`): with the deploy lock not taken and the eviction disabled, 4 tests
failed: both `Concurrent_deploys_*`, `A_definition_that_was_not_found_is_looked_for_again` and
`Stored_xml_that_no_longer_parses_throws_and_is_not_cached`.

Final, before the commit: build 0 warnings, 0 errors; `dotnet test BpmnEngine.slnx`: Core 914/914,
Integration 50/50.

Beyond the brief: 2 tests (the two "not cached" rules). Some brief tests assert more (stored name and `deployed_at`,
tenant isolation after the owner's entry is cached, concurrent first `GetAsync`).

## Self-review and concerns
- `LoadAsync` has no cancellation token by design; only Npgsql's command timeout bounds it.
- The cache has no size limit (the brief: kept for good). Memory grows with the number of definition versions in use.
- The dedup hash is over the XML text, so a change of whitespace or line endings alone makes a new version. This
  follows the brief.
- Analyzer rules turned off: none.
