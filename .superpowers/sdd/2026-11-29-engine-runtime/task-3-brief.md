### Task 3: Tanım deposu

**Files:**
- Create: `src/Engine.Persistence/Definitions/{DefinitionStore,DeployedDefinition,DefinitionLock}.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/DefinitionStoreTests.cs`

**Interfaces:**
- Consumes: `BpmnParser.Parse(string xml) : ParseResult`, `ParseError`, `ProcessDefinition`, `IIdGenerator`, Task 2.
- Produces:
  ```csharp
  namespace Engine.Persistence.Definitions;
  public sealed record DeployedDefinition(Guid Id, string TenantId, string Key, int Version, ProcessDefinition Definition);
  public sealed record DeploymentResult(DeployedDefinition? Definition, bool IsNewVersion, IReadOnlyList<ParseError> Errors) {
      public bool Success => Definition is not null;
  }
  public sealed class DefinitionStore(NpgsqlDataSource dataSource, BpmnParser parser, IIdGenerator ids, TimeProvider time) {
      public Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default);
      public ValueTask<DeployedDefinition?> GetAsync(string tenantId, Guid definitionId, CancellationToken ct = default);   // önbellekli
      public Task<DeployedDefinition?> GetLatestAsync(string tenantId, string key, CancellationToken ct = default);          // her çağrıda DB'ye sorar
  }
  internal static class DefinitionLock {
      // Parametreler: $1 = tenant, $2 = key. Deploy özel, timer-start ateşlemesi (Task 8) paylaşımlı alır.
      public const string Exclusive = "SELECT pg_advisory_xact_lock(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
      public const string Shared    = "SELECT pg_advisory_xact_lock_shared(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
  }
  ```

**Kurallar:**
- `DeployAsync`: parse et; hata varsa `Definition = null` ve hata listesiyle dön, hiçbir şey yazma. `hash` = XML metninin UTF-8 baytlarının SHA-256'sı (32 bayt). Tek transaction: `DefinitionLock.Exclusive` → o key'in son sürümünü oku → hash aynıysa onu dön (`IsNewVersion = false`) → değilse `version = son + 1` (ilk: 1), yeni `id` ile ekle. Hash yalnızca **son** sürümle karşılaştırılır (eski bir XML'e dönmek yeni sürüm açar).
- `GetAsync`: `(tenantId, definitionId)` anahtarlı `ConcurrentDictionary<…, Lazy<Task<DeployedDefinition?>>>`; tanımlar değişmez olduğu için süresiz tutulur. Aynı tanım eşzamanlı isteklerde bir kez parse edilir; bulunamayan ya da hata veren sonuç önbelleğe alınmaz. Saklanan XML artık parse edilemiyorsa hataları listeleyen `InvalidOperationException`.
- `GetLatestAsync`: `SELECT id FROM process_definition WHERE tenant_id = @t AND key = @k ORDER BY version DESC LIMIT 1`, sonra `GetAsync`. "Son sürüm" önbelleğe alınmaz (başka düğümün deploy'u hemen görünür).

- [ ] **Step 1: Failing testler** (`const string T = "t1"`; `Store` = `NewStore()` = `new DefinitionStore(Db, new BpmnParser(new ExpressionCompiler()), new GuidV7IdGenerator(time), time)`; `Xml(string name = "A")` = `BpmnXml.Wrap(startEvent s → endEvent e)` üzerinde `<process id="p" name="{name}">`; ad değişince hash değişir)

```csharp
[Fact] public async Task First_deploy_creates_version_1() {
    var r = await Store.DeployAsync(T, Xml(), Ct);
    Assert.True(r.Success); Assert.True(r.IsNewVersion);
    Assert.Equal(("p", 1), (r.Definition!.Key, r.Definition.Version));
    Assert.Equal(32, await ScalarAsync<int>("SELECT length(hash) FROM process_definition"));
}
[Fact] public async Task Same_xml_again_returns_the_same_version() { /* ikinci sonuç: IsNewVersion false, aynı Id; satır sayısı 1 */ }
[Fact] public async Task Changed_xml_creates_version_2() { /* Xml("A"), Xml("B") → Version 2, satır sayısı 2 */ }
[Fact] public async Task Reverting_to_older_xml_creates_version_3() { /* A, B, A → Version 3 */ }
[Fact] public async Task Invalid_xml_is_rejected_and_nothing_is_stored() { /* scriptTask içeren gövde → Success false, Errors'ta UnsupportedElement; satır sayısı 0 */ }
[Fact] public async Task Tenants_version_independently() { /* t1: A, B → v2; t2: A → v1; GetAsync("t2", t1'in id'si) → null */ }
[Fact] public async Task Concurrent_deploys_of_the_same_xml_create_one_version() { /* 8 paralel DeployAsync(Xml()) → satır sayısı 1; tam bir sonuçta IsNewVersion true */ }
[Fact] public async Task Concurrent_deploys_of_different_xml_get_consecutive_versions() { /* Xml("n0")…Xml("n7") paralel → sürümler {1..8} */ }
[Fact] public async Task GetAsync_parses_once_and_caches() { /* Assert.Same(a.Definition, b.Definition); ikinci bir DefinitionStore aynı id için eşit Key/Version döner */ }
[Fact] public async Task GetLatestAsync_sees_a_version_deployed_by_another_store() { /* storeA.GetLatest → 1; storeB.Deploy(Xml("B")); storeA.GetLatest → 2 */ }
[Fact] public async Task Unknown_key_or_id_returns_null() { /* GetLatestAsync(T, "yok") ve GetAsync(T, Guid.NewGuid()) → null */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~DefinitionStoreTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): definition store with hash dedup, versioning and cache`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
- **P3** The integration-test fixture negotiates the Docker API version itself (sets `DOCKER_API_VERSION` to the daemon's `ApiVersion` when it is below 1.44 and the variable is unset). Plain `dotnet test` must pass.
- **P4** `.gitattributes`: `*.sql text eol=lf`.
- **P5** `SchemaMigrator` accepts databases holding newer unknown migrations (rolling deploys); documented.

## Task 3 notes from the controller
- Pre-flight ruling **F21** applies: deploy dedup compares only with the latest version (as Task 3 is written) — record it in the `DefinitionStore` XML doc as the reading of spec 5.4.
- **First, in a separate commit (`fix(persistence): Task 2 review follow-ups`), the five Task 2 review Minors** (`.superpowers/sdd/2026-11-29-engine-runtime/task-2-review.md`, "#### Minor"):
  1. `DockerApiVersion.NegotiateAsync`: no empty catch (F11) — keep best effort but write the exception to `Console.Error` before falling through.
  2. Document in `DockerApiVersion`'s summary that it only reads `DOCKER_HOST` and the two default socket paths, and skip negotiation when `~/.testcontainers.properties` sets `docker.host` or `DOCKER_CONTEXT` is set (it could otherwise query a different daemon).
  3. `SchemaMigrator`: the unlock in `finally` must not replace an in-flight exception — catch the unlock error and rethrow only when no exception is already propagating (otherwise attach/log it).
  4. Test `LoadScripts`' two name checks (duplicate number, bad name) through an internal overload that takes named script contents.
  5. `PostgresFixture`: pass `TestContext.Current.CancellationToken` to every async call that accepts a token.
- Then Task 3 itself, committed with the brief's message.
