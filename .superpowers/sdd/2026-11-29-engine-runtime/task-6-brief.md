### Task 6: Komut işleyici

**Files:**
- Create: `src/Engine.Runtime/Engine.Runtime.csproj`, `src/Engine.Runtime/{EngineException,IProcessEngine,ProcessEngine}.cs`
- Create: `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest,CommandProcessorOptions,StorableText}.cs`
- Create: `src/Engine.Runtime/Hosting/{EngineOptions,EngineServiceCollectionExtensions}.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/{RuntimeHarness,InterceptingInstanceStore}.cs`
- Modify: `Directory.Packages.props`, `BpmnEngine.slnx`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (Runtime referansı)
- Test: `tests/Engine.Integration.Tests/Runtime/{CommandProcessorTests,IdempotencyTests,StateLimitTests}.cs`

**Interfaces:**
- Consumes: `ProcessExecutor.Execute(ProcessDefinition definition, InstanceState? state, EngineCommand command) : ExecutionResult`; `ExecutionResult.Changed`; `ExecutionException.Code`; `ExecutionErrorCode.{InstanceNotActive, TaskNotFound, IncidentNotFound, InvalidVariables}`; komut kayıtları (`StartInstance(Guid InstanceId, string? BusinessKey, JsonObject? Variables, string? StartEventId = null)`, `CompleteUserTask(Guid TaskId, JsonObject? Variables, string CompletedBy)`, `CompleteJob`, `FailJob`, `FireTimer`, `RetryIncident`, `SetVariables`, `CancelInstance`); `InstanceStateSerializer`; Task 3–5.
- Produces:
  ```csharp
  namespace Engine.Runtime;
  public enum EngineErrorCode { DefinitionNotFound, InstanceNotFound, StateTooLarge, TooManyConflicts, InvalidInput }
  public sealed class EngineException(EngineErrorCode code, string message, Exception? innerException = null) : Exception(message, innerException) {
      public EngineErrorCode Code { get; } = code;
  }
  public enum CommandStatus { Applied, Unchanged, Duplicate }
  public sealed record CommandResult(Guid InstanceId, CommandStatus Status);
  public interface IProcessEngine {
      Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default);
      Task<CommandResult> StartAsync(string tenantId, string definitionKey, JsonObject? variables = null, string? businessKey = null,
                                     string? idempotencyKey = null, CancellationToken ct = default);
      Task<CommandResult> CompleteUserTaskAsync(string tenantId, Guid taskId, JsonObject? variables, string completedBy,
                                                string? idempotencyKey = null, CancellationToken ct = default);
  }
  public sealed class ProcessEngine(DefinitionStore definitions, CommandProcessor commands, IIdGenerator ids) : IProcessEngine;

  namespace Engine.Runtime.Commands;
  public sealed record CommandRequest(string TenantId, InstanceTarget Target, EngineCommand Command) {
      public string? IdempotencyKey { get; init; }
      public Guid? ConsumedJobId { get; init; }       // CompleteJob / FailJob / FireTimer'ın job'ı
  }
  public sealed class CommandProcessorOptions {
      public const int MaxIdempotencyKeyLength = 128;
      public int MaxStateBytes { get; set; } = 262_144;
      public int MaxConflictRetries { get; set; } = 10;
      public TimeSpan ConflictBackoffBase { get; set; } = TimeSpan.FromMilliseconds(5);
      public TimeSpan ConflictBackoffMax { get; set; } = TimeSpan.FromMilliseconds(200);
  }
  public sealed class CommandProcessor(IInstanceStore instances, DefinitionStore definitions, ProcessExecutor executor,
                                       TimeProvider time, IOptions<CommandProcessorOptions> options) {
      public Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken ct = default);
      public InstanceCommit PrepareStart(DeployedDefinition definition, StartInstance command, string? idempotencyKey = null);   // IO yok: Execute + denetimler
      public Task<CommandResult> StartAsync(DeployedDefinition definition, StartInstance command, string? idempotencyKey = null, CancellationToken ct = default);
  }
  internal static class StorableText {
      public static bool IsStorable(string text);                 // U+0000 yok ve UTF-16 iyi biçimli (eşsiz surrogate yok)
      public static string Sanitize(string text);                 // saklanamayan her karakter U+FFFD olur
      public static void EnsureVariables(JsonObject? variables);  // ad ya da metin değeri saklanamıyorsa ExecutionException(InvalidVariables), mesajda JSON yolu
  }

  namespace Engine.Runtime.Hosting;
  public sealed class EngineOptions { public string ConnectionString { get; set; } = ""; public bool MigrateOnStartup { get; set; } = true; }
  public static class EngineServiceCollectionExtensions {
      public static IServiceCollection AddEngineRuntime(this IServiceCollection services, Action<EngineOptions>? configure = null);
  }
  ```
- Produces (test):
  ```csharp
  public sealed class RuntimeHarness : IAsyncDisposable {
      public const string Tenant = "t1";
      public static readonly DateTimeOffset StartTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
      public static Task<RuntimeHarness> CreateAsync(PostgresFixture fixture, Action<IServiceCollection>? configure = null,
                                                     bool realTime = false, TestDatabase? database = null);
      public TestDatabase Database { get; }  public NpgsqlDataSource Db { get; }  public IServiceProvider Services { get; }
      public FakeTimeProvider Time { get; }                        // realTime ise InvalidOperationException
      public IProcessEngine Engine { get; }  public CommandProcessor Commands { get; }  public InterceptingInstanceStore Store { get; }
      public Task<DeployedDefinition> DeployAsync(string processBody, string processId = "p");   // başarısızsa hataları listeleyip fırlatır
      public Task<DeployedDefinition> DeployFixtureAsync(string file);
      public Task<Guid> StartAsync(string key = "p", JsonObject? vars = null, string? businessKey = null);
      public Task<CommandResult> CompleteTaskAsync(Guid instanceId, string elementId, JsonObject? vars = null, string by = "user");
      public Task<IReadOnlyList<TaskRow>> TasksAsync(Guid? instanceId = null);            // element_id sıralı
      public Task<IReadOnlyList<JobRow>> JobsAsync(Guid? instanceId = null);              // due_at sıralı
      public Task<IReadOnlyList<IncidentRow>> IncidentsAsync(Guid? instanceId = null);
      public Task<long?> VersionAsync(Guid instanceId);   public Task<InstanceState?> StateAsync(Guid instanceId);   public Task<InstanceView?> FindAsync(Guid instanceId);
      public Task<T> ScalarAsync<T>(string sql, object? args = null);
  }
  public sealed record TaskRow(Guid Id, Guid InstanceId, string ElementId, string? Assignee, string[] CandidateGroups, string? FormKey, DateTimeOffset CreatedAt);
  public sealed record JobRow(Guid Id, string Kind, Guid? InstanceId, Guid? DefinitionId, string ElementId, string? HandlerType,
                              DateTimeOffset DueAt, int Retries, int Attempts, string? LockedBy, DateTimeOffset? LockedUntil);
  public sealed record IncidentRow(Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message);
  public sealed class InterceptingInstanceStore(IInstanceStore inner) : IInstanceStore {
      public Func<InstanceCommit, Task<CommitOutcome?>>? BeforeCommit { get; set; }   // null dönerse inner çağrılır; değer dönerse o sonuçtur
      public int CommitCalls { get; }
  }
  ```
  Harness servisleri `AddEngineRuntime` ile kurar; önce test veritabanının `NpgsqlDataSource`'unu, `FakeTimeProvider`'ı (`realTime` değilse) ve `InterceptingInstanceStore`'u kaydeder; `realTime` değilse `ConflictBackoffBase = TimeSpan.Zero` yapar (sahte saatte `Task.Delay` bitmez). Hosted service'leri kendiliğinden başlatmaz. Yardımcı metotları iptal belirteci olarak `TestContext.Current.CancellationToken` geçirir.

**Kurallar:**
- `Engine.Runtime.csproj`: Core, Expressions, Persistence referansları; `Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Options`. `AddEngineRuntime` her şeyi `TryAdd*` ile singleton kaydeder (testler ve host önceden kendi kaydını koyabilsin): `NpgsqlDataSource` (`EngineOptions.ConnectionString`'ten), `TimeProvider.System`, `IIdGenerator` → `GuidV7IdGenerator`, `IExpressionCompiler` → `ExpressionCompiler`, `BpmnParser`, `ProcessExecutor`, `DefinitionStore`, `IInstanceStore` → `PostgresInstanceStore`, `CommandProcessor`, `IProcessEngine` → `ProcessEngine`.
- **`ExecuteAsync` algoritması** (deneme = 1'den başlar):
  1. Girdi denetimi: `TenantId` boş, anahtar `MaxIdempotencyKeyLength`'ten uzun ya da saklanamaz → `EngineException(InvalidInput)`.
  2. `LoadAsync`. Satır yoksa "eksik satır" kuralı (aşağıda).
  3. Tanımı `definitions.GetAsync(tenant, stored.DefinitionId)` ile al (CONTRACT 1), durumu `Deserialize` et, `Execute` et. `ExecutionException` fırlarsa: anahtar verilmiş ve `FindAppliedKeyAsync` bir instance buluyorsa `Duplicate` dön; yoksa istisna yukarı çıkar.
  4. `!result.Changed`: `ConsumedJobId` varsa `ConsumeJobAsync` (CONTRACT 5); `Unchanged` dön.
  5. `StorableText.EnsureVariables(komutun değişkenleri)` (Execute'tan sonra: çekirdek yinelenen anahtarları zaten elemiştir).
  6. Durum hâlâ `Active` ise `Serialize` et ve boyut kuralını uygula.
  7. `CommitAsync(ExpectedVersion = stored.Version, …)`: `Committed` → `Applied`; `DuplicateKey` → `Duplicate`; `Conflict` → deneme `MaxConflictRetries`'i aştıysa `EngineException(TooManyConflicts)`, değilse `Random.Shared.NextDouble() × min(ConflictBackoffMax, ConflictBackoffBase × 2^(deneme−1))` kadar `Task.Delay(…, time, ct)` (süre sıfırsa bekleme yok) ve 2. adımdan **baştan** (CONTRACT 3: önceki koşunun sonucu atılır).
- **Eksik satır kuralı** (Review Focus 3): anahtar verilmiş ve uygulanmışsa `Duplicate`. Değilse hedefe göre — `UserTask` → `ExecutionException(TaskNotFound)`; `Incident` → `ExecutionException(IncidentNotFound)`; `Instance` ve `ConsumedJobId` var → `ConsumeJobAsync` + `Unchanged`; `Instance`, kullanıcı komutu → `FindAsync` bir özet buluyorsa `ExecutionException(InstanceNotActive)`, bulmuyorsa `EngineException(InstanceNotFound)`.
- **Boyut kuralı:** Değişken getiren komutlar (`StartInstance`, `CompleteUserTask`, `CompleteJob`, `SetVariables`): yeni durum `MaxStateBytes`'ı aşıyor **ve** eski durumun `Serialize` boyutundan büyükse (`StartInstance`'ta eski boyut 0) `EngineException(StateTooLarge)`; hiçbir şey yazılmaz. Değişken getirmeyen komutlar (`FailJob`, `FireTimer`, `RetryIncident`, `CancelInstance`) boyut yüzünden asla reddedilmez — yoksa timer ve başarısız job zehirlenir. Aşılmış bir durumu küçülten komut kabul edilir.
- `PrepareStart`: `Execute(definition.Definition, null, command)`, `EnsureVariables`, `BusinessKey` saklanamazsa `InvalidInput`, boyut kuralı; `ExpectedVersion = 0`. `StartAsync` = `PrepareStart` + `CommitAsync`; `DuplicateKey` → `FindAppliedKeyAsync`'in döndürdüğü instance ile `Duplicate`.
- `ProcessEngine.StartAsync`: `GetLatestAsync` yoksa `EngineException(DefinitionNotFound)`; `new StartInstance(ids.NewId(), businessKey, variables)`. `CompleteUserTaskAsync`: `completedBy` saklanamazsa `InvalidInput`; hedef `InstanceTarget.UserTask(taskId)`.
- `ExecutionResult.State` hiçbir yerde değiştirilmez (CONTRACT 4). `JsonException` (bilinmeyen şema sürümü / üye) yakalanmaz, hiçbir şey yazılmaz (CONTRACT 8).

- [ ] **Step 1: Failing testler**

```csharp
// CommandProcessorTests(PostgresFixture fixture); Ct = TestContext.Current.CancellationToken
[Fact] public async Task Start_and_complete_run_a_process_to_its_end() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.UserTask);
    var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
    var task = Assert.Single(await h.TasksAsync(id));
    Assert.Equal("ali", task.Assignee);
    Assert.Equal(1, await h.VersionAsync(id));
    var result = await h.Engine.CompleteUserTaskAsync(RuntimeHarness.Tenant, task.Id, new() { ["approved"] = true }, "ali", ct: Ct);
    Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
    Assert.Null(await h.VersionAsync(id));
    Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
    Assert.Empty(await h.TasksAsync(id));
}
[Fact] public async Task Start_of_unknown_key_reports_DefinitionNotFound() { /* EngineException, Code DefinitionNotFound */ }
[Fact] public async Task Completing_a_task_twice_reports_TaskNotFound() { /* TwoTasks: t1'i iki kez → ikincide ExecutionException TaskNotFound; version 2 kalır; tasks == [t2] */ }
[Fact] public async Task Command_for_an_instance_whose_row_is_gone() {                    // Review Focus 3
    /* UserTask instance'ı tamamlanır (satır özet tabloya taşındı). Sonra:
       a) aynı TaskId ile CompleteUserTaskAsync → ExecutionException TaskNotFound
       b) Commands.ExecuteAsync(new(Tenant, InstanceTarget.Instance(id), new SetVariables(new() { ["a"] = 1 }))) → ExecutionException InstanceNotActive
       c) aynı istek rastgele bir Guid ile → EngineException InstanceNotFound
       d) SQL ile o instance için başıboş bir 'Timer' job satırı eklenir; ExecuteAsync(… new FireTimer(jobId)) { ConsumedJobId = jobId }
          → new CommandResult(id, CommandStatus.Unchanged); job satırı silinmiş */
}
[Fact] public async Task Stale_job_command_deletes_the_job_row() { /* aktif TwoTasks instance'ı + durumun bilmediği başıboş job satırı: FireTimer → Unchanged, satır silinir, version 1 kalır */ }
[Fact] public async Task Instance_keeps_running_on_the_version_it_started_on() {
    /* v1 = UserTask; start. v2 = aynı gövdede userTask id'si "t" → "t2" (akışlar da). v1 instance'ının görevi tamamlanır → Applied, Completed.
       Yeni start'ın görevi element "t2" */
}
[Fact] public async Task Conflict_reexecutes_on_fresh_state_and_discards_the_first_run() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.TwoBranches);
    var id = await h.StartAsync();
    Guid? firstRunTask = null;
    h.Store.BeforeCommit = async commit => {
        h.Store.BeforeCommit = null;
        firstRunTask = commit.Effects.OfType<UserTaskCreated>().Single().TaskId;
        await h.CompleteTaskAsync(id, "b");                       // araya giren komut: v1 → v2
        return null;
    };
    var result = await h.CompleteTaskAsync(id, "a");
    Assert.Equal(CommandStatus.Applied, result.Status);
    Assert.Equal(3, await h.VersionAsync(id));
    var tasks = await h.TasksAsync(id);
    Assert.Equal(["a2", "b2"], tasks.Select(t => t.ElementId));
    Assert.DoesNotContain(tasks, t => t.Id == firstRunTask);      // ilk koşunun id'si hiç yazılmadı
    Assert.Equal(3, h.Store.CommitCalls);
}
[Fact] public async Task Gives_up_after_MaxConflictRetries() { /* BeforeCommit hep Conflict döner → EngineException TooManyConflicts; CommitCalls == 11 */ }
[Fact] public async Task State_of_another_schema_version_is_refused_and_left_untouched() {
    /* UPDATE process_instance SET state = jsonb_set(state, '{schemaVersion}', '2') → CompleteTaskAsync JsonException fırlatır;
       version 1 kalır, state->>'schemaVersion' == "2", görev satırı duruyor */
}
[Fact] public async Task Variable_with_nul_character_is_InvalidVariables_and_stores_nothing() {   // Review Focus 4
    /* CompleteUserTaskAsync(…, JsonNode.Parse("""{"a":"x\u0000y"}""")!.AsObject(), …) → ExecutionException InvalidVariables; version 1, görev açık.
       Aynısı StartAsync ile → process_instance'ta yeni satır yok */
}
[Fact] public async Task Variable_with_unpaired_surrogate_is_InvalidVariables() { /* """{"a":"\ud800"}""" → InvalidVariables */ }
[Fact] public async Task Business_key_or_completed_by_with_nul_is_InvalidInput() { /* StartAsync(businessKey: "a\0b") ve CompleteUserTaskAsync(completedBy: "a\0b") → EngineException InvalidInput */ }

// IdempotencyTests
[Fact] public async Task Start_with_the_same_key_twice_starts_one_instance() {
    /* StartAsync(T, "p", idempotencyKey: "k") iki kez → ilki Applied, ikincisi new CommandResult(ilkId, Duplicate); process_instance 1 satır */
}
[Fact] public async Task Concurrent_starts_with_the_same_key_start_one_instance() { /* 8 paralel → tam 1 Applied, 7 Duplicate, hepsinde aynı InstanceId; 1 satır */ }
[Fact] public async Task Completing_twice_with_the_same_key_is_Duplicate_not_TaskNotFound() { /* UserTask (instance biter): ikinci çağrı new CommandResult(id, Duplicate) */ }
[Fact] public async Task Repeating_a_keyed_command_on_an_active_instance_is_Duplicate() { /* TwoTasks: t1'i anahtarla iki kez → ikinci Duplicate; version 2 */ }
[Fact] public async Task Failed_command_does_not_burn_its_key() { /* anahtarla bilinmeyen görev → TaskNotFound; aynı anahtarla gerçek görev → Applied */ }
[Fact] public async Task Key_is_tenant_scoped() { /* "t2"ye de deploy; iki tenant'ta aynı anahtarla start → ikisi de Applied */ }
[Fact] public async Task Key_longer_than_128_characters_is_InvalidInput() { /* new string('k', 129) → EngineException InvalidInput; 128 kabul edilir */ }

// StateLimitTests — sınır 4096'ya indirilir: configure: s => s.Configure<CommandProcessorOptions>(o => o.MaxStateBytes = 4096)
[Fact] public void Default_state_cap_is_256_KB() => Assert.Equal(262_144, new CommandProcessorOptions().MaxStateBytes);
[Fact] public async Task Command_that_grows_the_state_over_the_cap_is_rejected_and_stores_nothing() {
    /* TwoTasks: t1'i {"big": new string('x', 5000)} ile tamamla → EngineException StateTooLarge; version 1, tasks == [t1], outbox'ta yeni satır yok */
}
[Fact] public async Task Start_over_the_cap_stores_nothing() { /* 5000 karakterlik değişkenle start → StateTooLarge; process_instance ve idempotency_key boş */ }
[Fact] public async Task Shrinking_an_oversized_state_is_allowed_and_other_commands_are_never_size_checked() {
    /* Harness A (varsayılan sınır): BoundaryTask start, SetVariables {"big": 6000 karakter} (Commands.ExecuteAsync ile).
       Harness B aynı veritabanında (database: A.Database), sınır 4096:
       a) SetVariables {"x": 1} → StateTooLarge
       b) FireTimer(boundary job) { ConsumedJobId } → Applied (boyut denetimi yok), tasks == [escalate]
       c) SetVariables {"big": null} → Applied */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Runtime."` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): command processor with conflict retry, idempotency keys and state cap`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
- **P3** The integration-test fixture negotiates the Docker API version itself (sets `DOCKER_API_VERSION` to the daemon's `ApiVersion` when it is below 1.44 and the variable is unset). Plain `dotnet test` must pass.
- **P4** `.gitattributes`: `*.sql text eol=lf`.
- **P5** `SchemaMigrator` accepts databases holding newer unknown migrations (rolling deploys); documented.
- **P7** If the version-guarded state write affects 0 rows, the commit reports `Conflict` even when a later command in the same batch would fail (e.g. a duplicate idempotency key); test "stale version + duplicate key" (Task 5).
- **P8** The runtime reads `Now` before `Execute` (so `started_at <= ended_at`), and a duplicate `ExpectedVersion = 0` start never reaches Runtime callers as an Npgsql exception type (Task 6).
- **P9** The idempotency-key insert uses `ON CONFLICT DO NOTHING`; `DuplicateKey` comes from its `RecordsAffected == 0` (only after the state write affected 1 row); the transaction is rolled back on a duplicate (Task 5).
- **P10** After an ambiguous commit failure (e.g. an error during `COMMIT`) the runtime never resubmits the same `InstanceCommit`: it reloads and re-executes. The unchanged-command path calls `ConsumeJobAsync` (CONTRACT 5 / R15). The input check rejects an empty idempotency key (Task 6).
