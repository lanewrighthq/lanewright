# Task 3 review (5188eed..5a0d983)

The range has two commits: `948d9d3` (the Task 2 follow-ups) and `5a0d983` (the definition store). I read the whole diff and did not re-run the suite. The report and the controller show 0 warnings, Core 914/914 and Integration 50/50 under plain `dotnet test`.

TDD evidence:
- **RED:** compile failures for both parts.
- **Mutation check:** with the deploy lock removed and eviction disabled, both `Concurrent_deploys_*` tests and both "not cached" tests failed.

Paths: `Store.cs` is `src/Engine.Persistence/Definitions/DefinitionStore.cs`. Line numbers are file lines.

### Spec Compliance

- ✅ Spec compliant.
  - **Interfaces:** `DeployedDefinition`, `DeploymentResult.Success`, `DeployAsync`, `GetAsync` (a `ValueTask`) and `GetLatestAsync` match the brief. `DefinitionLock` is internal, and both SQL strings match the brief exactly.
  - **Deploy rules:** the order is parse, then errors, then the SHA-256 of the UTF-8 bytes, then one transaction (exclusive lock, latest version, hash comparison, insert).
  - **Cache rules:** a `ConcurrentDictionary<(tenant, id), Lazy<Task<…>>>`. Null and failed loads are not kept. Unparseable stored XML throws `InvalidOperationException` that lists the errors.
  - **`GetLatestAsync`:** uses the brief's query, then `GetAsync`.
  - **F21:** recorded in the class `<remarks>` as the reading of spec 5.4 (`Store.cs`, class summary).
  - **Tests:** all 11 brief tests are present, plus the two "not cached" tests.
  - **Commits:** the follow-ups are in their own earlier commit, with the messages the brief asks for.

**Risk checks**

1. **Concurrent deploys** (`Store.cs:29-94`, `:134-142`).
   - The exclusive lock is the first statement of the transaction (`:45`), before the "latest" read. The tenant and key are positional parameters.
   - It is a transaction-scoped lock, so it is released on every path:
     - the commit (`:81`);
     - the same-hash early return, where `await using` disposes the uncommitted transaction;
     - exceptions and cancellation, where disposal rolls back.

     Parsing and hashing happen before the connection opens, so they do not lengthen the lock.
   - A waiter's "latest" read is a new statement after the previous commit, so it sees that row. This relies on READ COMMITTED, which as far as I know is what Npgsql's argument-less `BeginTransactionAsync` uses; I did not probe it. The concurrent tests pass under it and failed in the mutation run. So versions are distinct and gapless. The `(tenant_id, key, version)` unique constraint backs this up, and a failed insert consumes no number.
   - A collision in the lock key (a hash collision, or a `chr(31)` inside a tenant id) can only make unrelated deploys wait for each other.
   - **F21:** only the latest row's hash is compared (`ORDER BY version DESC LIMIT 1`). `Same_xml_again…` and `Reverting_to_older_xml_creates_version_3` pin both directions.
   - `Concurrent_deploys_of_different_xml_get_consecutive_versions` asserts exactly 1..8.
2. **Cache** (`Store.cs:95-111`, `:144-190`).
   - The key is `(TenantId, Id)`, so another tenant cannot hit a cached entry. `Tenants_version_independently` checks this after the owner's entry is cached.
   - `GetOrAdd` followed by `.Value` on the winning `Lazy` (default `ExecutionAndPublication`) gives one load per definition. A losing `Lazy` is never started. The entry is in the dictionary before the load starts, so a load that fails synchronously still removes it.
   - A null result or any exception, including a failed parse, removes the entry in `finally` (`:160`). This happens before the task completes, so no caller that sees the failure can find the stale entry. `TryRemove(KeyValuePair)` removes only its own entry.
   - The shared load takes no caller token, and each caller waits with `WaitAsync(ct)` (`:110`). One cancellation therefore cannot poison the entry.
   - The parser is shared across threads. `BpmnParser`'s summary says it is thread-safe, and `ExpressionCompiler` has no mutable fields at its declaration (I grepped the project).
   - **K25:** `GetLatestAsync` reads the id from the database on every call and caches only by id (`:117-132`). `GetLatestAsync_sees_a_version_deployed_by_another_store` covers it.
3. **Invalid uploads** (`Store.cs:34-38`). A result without a definition returns `(null, false, parsed.Errors)` before a connection is opened, so nothing can be written. `Invalid_xml_is_rejected_and_nothing_is_stored` asserts `UnsupportedElement` and 0 rows. According to `BpmnParser`'s summary, bad content is listed and does not throw.
4. **The five follow-ups.**
   1. **Negotiation errors:** the exception is written to `Console.Error`. A cancellation is not caught (`when (!ct.IsCancellationRequested)`).
   2. **Docker daemon lookup:** the summary names the limitation. Negotiation is skipped for a non-empty `DOCKER_CONTEXT`, or a `docker.host` value in `~/.testcontainers.properties`. `SetsDockerHost` has 6 cases.
   3. **Unlock:** after a failure, the unlock error is attached to `failure.Data` and the original is rethrown with `throw;`. After success, an unlock error propagates. The original failure here is often a `PostgresException`, and a throwing `Data` setter would replace it. I checked with a small probe in the scratchpad against Npgsql 10.0.4: setting an `Exception` value on `PostgresException.Data` works and is kept (the dictionary is a writable `ListDictionaryInternal`). The probe built the exception with its public constructor.
   4. **`LoadScripts`:** the internal overload takes named bytes. The tests cover ordering, a duplicate number and six bad names. The checksum is still computed over the raw bytes.
   5. **Tokens:** the negotiation and its HTTP call, `StartAsync`, `MigrateAsync`, `OpenAsync` and `ExecuteNonQueryAsync` all get the test token.

   **F11:** I grepped every `catch` in `src/Engine.Persistence` and the integration tests. There are four, and none is empty. One attaches the error, one logs it, one disposes and rethrows, and the outer one in the migrator rethrows.

### Strengths

- The cache handles the hard cases: eviction does not depend on any caller still waiting, it removes only its own entry, and one caller's cancellation does not affect the others.
- The mutation check shows that the concurrency tests and the "not cached" tests detect the defects they target.
- The tests assert more than the brief asks: the stored `name` and `deployed_at`, tenant isolation after caching, and concurrent first reads.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **No test covers a caller cancelling a shared load** (`Store.cs:107-110`, `DefinitionStoreTests.cs`). The design is right: the load takes no token and callers use `WaitAsync(ct)`. But passing a caller's `ct` into `LoadAsync` would leave every current test green, while one cancelled request would then fail the others waiting on the same definition. Fix: hold the load back (for example, with a table lock in another transaction), cancel one of two waiters, release the lock, and assert that the other waiter gets the definition.
2. **Two follow-up behaviors have no automated test** (`SchemaMigrator.cs:47-60`, `DockerApiVersion.cs:75-83`): keeping the original exception when the unlock also fails, and skipping negotiation for `DOCKER_CONTEXT`. The report says so. The `Console.Error` path is in the same position. Coverage only.

### Assessment

**Task quality:** Approved

**Reasoning:** Deploys of one (tenant, key) are serialized by a lock held for the transaction, with the unique constraint behind it. The cache is keyed by tenant and id, is safe under concurrency, and keeps no null or failed result, and invalid uploads never reach the database. All five follow-ups are done as decided and no catch is empty; only the two coverage gaps remain.
