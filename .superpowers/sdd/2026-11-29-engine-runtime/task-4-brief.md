### Task 4: Instance deposu — optimistic locking ve özet tablo

**Files:**
- Create: `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/{Processes,CoreRun}.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/InstanceStoreTests.cs`

**Interfaces:**
- Consumes: `InstanceState`, `InstanceStatus`, `EngineEffect`, `InstanceEnded(InstanceStatus FinalStatus, DateTimeOffset At)`, `InstanceStateSerializer`.
- Produces:
  ```csharp
  namespace Engine.Persistence.Instances;
  public sealed record StoredInstance(Guid InstanceId, Guid DefinitionId, long Version, byte[] StateJson);
  public enum InstanceTargetKind { Instance, UserTask, Incident }
  public readonly record struct InstanceTarget(InstanceTargetKind Kind, Guid Id) {
      public static InstanceTarget Instance(Guid instanceId);  public static InstanceTarget UserTask(Guid taskId);  public static InstanceTarget Incident(Guid incidentId);
  }
  public sealed record InstanceView(Guid Id, Guid DefinitionId, string? BusinessKey, InstanceStatus Status, DateTimeOffset StartedAt, DateTimeOffset? EndedAt);
  public sealed record InstanceCommit {
      public required string TenantId { get; init; }
      public required Guid InstanceId { get; init; }
      public required Guid DefinitionId { get; init; }
      public required long ExpectedVersion { get; init; }          // 0: instance henüz yok
      public required InstanceState State { get; init; }            // komutun sonucu; salt okunur
      public required ReadOnlyMemory<byte> StateJson { get; init; } // Serialize(State); State.Status != Active ise kullanılmaz
      public required IReadOnlyList<EngineEffect> Effects { get; init; }
      public required DateTimeOffset Now { get; init; }
      public Guid? ConsumedJobId { get; init; }                     // Task 5
      public string? IdempotencyKey { get; init; }                  // Task 5
  }
  public enum CommitOutcome { Committed, Conflict, DuplicateKey, JobGone }   // DuplicateKey: Task 5, JobGone: Task 8
  public interface IInstanceStore {
      Task<StoredInstance?> LoadAsync(string tenantId, InstanceTarget target, CancellationToken ct = default);
      Task<InstanceView?> FindAsync(string tenantId, Guid instanceId, CancellationToken ct = default);   // aktifse process_instance, bittiyse instance_summary
      Task<CommitOutcome> CommitAsync(InstanceCommit commit, CancellationToken ct = default);
  }
  public sealed class PostgresInstanceStore(NpgsqlDataSource dataSource) : IInstanceStore;
  ```
- Produces (test):
  ```csharp
  public static class Processes {     // BpmnXml.Wrap'e verilecek gövdeler
      public const string StraightThrough = """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""";
      public const string UserTask = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
          <userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="hr,it" ext:formKey="leave-form"/>
          <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>""";
      public const string TwoTasks = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t1"/><userTask id="t1"/>
          <sequenceFlow id="f2" sourceRef="t1" targetRef="t2"/><userTask id="t2"/>
          <sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>""";
      public const string Timer = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="wait"/>
          <intermediateCatchEvent id="wait"><timerEventDefinition><timeDuration>PT5M</timeDuration></timerEventDefinition></intermediateCatchEvent>
          <sequenceFlow id="f2" sourceRef="wait" targetRef="e"/><endEvent id="e"/>""";
      public const string TwoBranches = """
          <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/><parallelGateway id="fork"/>
          <sequenceFlow id="fa" sourceRef="fork" targetRef="a"/><userTask id="a"/><sequenceFlow id="fa2" sourceRef="a" targetRef="a2"/><userTask id="a2"/>
          <sequenceFlow id="fa3" sourceRef="a2" targetRef="ea"/><endEvent id="ea"/>
          <sequenceFlow id="fb" sourceRef="fork" targetRef="b"/><userTask id="b"/><sequenceFlow id="fb2" sourceRef="b" targetRef="b2"/><userTask id="b2"/>
          <sequenceFlow id="fb3" sourceRef="b2" targetRef="eb"/><endEvent id="eb"/>""";
      public const string NoMatch = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/><exclusiveGateway id="x"/>
          <sequenceFlow id="f2" sourceRef="x" targetRef="high"><conditionExpression>${amount > 1000}</conditionExpression></sequenceFlow>
          <userTask id="high"/><sequenceFlow id="f3" sourceRef="high" targetRef="e"/><endEvent id="e"/>""";
      public const string BoundaryTask = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/><userTask id="t"/>
          <boundaryEvent id="b" attachedToRef="t"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>
          <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
          <sequenceFlow id="f3" sourceRef="b" targetRef="escalate"/><userTask id="escalate"/>
          <sequenceFlow id="f4" sourceRef="escalate" targetRef="e2"/><endEvent id="e2"/>""";
      public static string ServiceThenTask(int retries = 3, string type = "send-email");   // s → svc (serviceTask, ext:type, ext:retries) → after (userTask) → e
      public static string Parallel(int branches);                                         // s → fork → a1…aN (userTask) → join → after (userTask) → e
      public static string TimerStart(string timerXml);   // <startEvent id="ts"><timerEventDefinition>{timerXml}</timerEventDefinition></startEvent> → t (userTask) → e
  }
  public sealed class CoreRun {      // veritabanı olmadan çekirdek koşusu; depo testlerine ExecutionResult ve InstanceCommit üretir
      public static CoreRun Parse(string processBody, string processId = "p");
      public ProcessDefinition Definition { get; }  public FakeTimeProvider Time { get; }   // 2026-01-01T00:00:00Z'de başlar
      public ExecutionResult Start(Guid instanceId, JsonObject? vars = null, string? businessKey = null);
      public ExecutionResult Execute(InstanceState state, EngineCommand command);
      public InstanceCommit Commit(string tenantId, Guid definitionId, long expectedVersion, ExecutionResult result);   // StateJson = Serialize(result.State), Now = Time.GetUtcNow()
  }
  ```

**Kurallar:**
- `LoadAsync` kilit almaz. `Instance`: PK ile okur; `UserTask` / `Incident`: ilgili tablodan `instance_id` üzerinden `process_instance`'a join'ler (tek sorgu). `state` UTF-8 `byte[]` olarak okunur (`GetFieldValue<byte[]>`; Npgsql sürümü jsonb'yi bayt olarak vermiyorsa `state::text` okunup UTF-8'e çevrilir).
- `CommitAsync` açık bir transaction'da tek `NpgsqlBatch` çalıştırır. Batch'in **ilk komutu durum komutudur** ve tam 1 satır etkilemelidir; değilse `ROLLBACK` + `Conflict`:

  | `ExpectedVersion` | `State.Status` | Durum komutu |
  |---|---|---|
  | 0 | Active | `INSERT INTO process_instance (tenant_id, id, definition_id, business_key, state, version, started_at) VALUES (…, 1, Now)` |
  | 0 | bitti | `INSERT INTO instance_summary (…, status, started_at, ended_at) VALUES (…, Now, ended)` |
  | v > 0 | Active | `UPDATE process_instance SET state = $s, version = version + 1 WHERE tenant_id = $t AND id = $id AND version = $v` |
  | v > 0 | bitti | `WITH gone AS (DELETE FROM process_instance WHERE tenant_id = $t AND id = $id AND version = $v RETURNING definition_id, business_key, started_at) INSERT INTO instance_summary (…) SELECT … FROM gone` |

  `ended` = efektlerdeki `InstanceEnded.At`; `status` = `State.Status.ToString()`. Yeni sürüm = `ExpectedVersion + 1`. Bu görevde diğer efektler yazılmaz (Task 5).
- `state` jsonb parametresi UTF-8 baytlardan yazılır (`NpgsqlDbType.Jsonb`).

- [ ] **Step 1: Failing testler** (`const string T = "t1"`, `DefId` = sabit bir Guid)

```csharp
[Fact] public async Task New_active_instance_is_inserted_with_version_1() {
    var run = CoreRun.Parse(Processes.UserTask); var id = Guid.NewGuid();
    var result = run.Start(id, new() { ["initiator"] = "ali" }, businessKey: "bk-1");
    Assert.Equal(CommitOutcome.Committed, await Store.CommitAsync(run.Commit(T, DefId, 0, result), Ct));
    var stored = await Store.LoadAsync(T, InstanceTarget.Instance(id), Ct);
    Assert.Equal((id, DefId, 1L), (stored!.InstanceId, stored.DefinitionId, stored.Version));
    Assert.True(JsonNode.DeepEquals(
        JsonNode.Parse(InstanceStateSerializer.Serialize(result.State)),
        JsonNode.Parse(InstanceStateSerializer.Serialize(InstanceStateSerializer.Deserialize(stored.StateJson)))));
}
[Fact] public async Task Update_with_matching_version_increments_it() { /* TwoTasks: start (v1), CompleteUserTask(t1) sonucu ExpectedVersion 1 ile → Committed; Load → Version 2 */ }
[Fact] public async Task Update_with_stale_version_is_a_conflict_and_changes_nothing() {
    /* aynı v1 durumundan iki farklı sonuç (SetVariables {a:1} ve {a:2}), ikisi de ExpectedVersion 1:
       ilki Committed, ikincisi Conflict; Load → Version 2, variables.a == 1 */
}
[Fact] public async Task Ending_moves_the_row_to_the_summary() {
    /* UserTask: start (Now = T0) → Time.Advance(1h) → complete sonucu (Completed), ExpectedVersion 1 → Committed;
       process_instance satır sayısı 0; FindAsync → Status Completed, BusinessKey "bk-1", StartedAt T0, EndedAt T0+1h */
}
[Fact] public async Task Ending_with_stale_version_is_a_conflict_and_writes_no_summary() { /* ExpectedVersion 7 → Conflict; process_instance 1 satır, instance_summary 0 satır */ }
[Fact] public async Task Instance_that_ends_in_its_first_command_goes_straight_to_the_summary() { /* StraightThrough, ExpectedVersion 0 → process_instance 0 satır; FindAsync → Completed, StartedAt == EndedAt == T0 */ }
[Fact] public async Task FindAsync_returns_an_active_instance_without_EndedAt() { /* Status Active, EndedAt null; bilinmeyen id → null */ }
[Fact] public async Task Stores_are_tenant_scoped() { /* T'de saklanan instance: LoadAsync("t2", …) ve FindAsync("t2", …) → null */ }
[Fact] public async Task Second_insert_of_the_same_instance_fails() { /* aynı id ile ikinci ExpectedVersion 0 commit'i → PostgresException, SqlState "23505" */ }
[Fact] public async Task Variables_survive_jsonb() {
    /* start vars: JsonNode.Parse("""{"amount":1.10,"big":20000.50,"s":"ü\"\\","n":null,"nested":{"z":1,"a":[1,2]}}""")
       Load + Deserialize → Variables["amount"]!.ToJsonString() == "1.10", ["big"] == "20000.50", ["s"].GetValue<string>() == "ü\"\\",
       ["n"] null ve anahtar mevcut, nested.a == [1,2] */
}
[Fact] public async Task Ending_in_a_month_without_partition_still_commits() {      // Review Focus 5
    /* run.Time 2031-05-10'a alınır; StraightThrough commit'i → Committed;
       SELECT tableoid::regclass::text FROM instance_summary → "instance_summary_default" */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~InstanceStoreTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): instance store with optimistic locking and summary`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
- **P3** The integration-test fixture negotiates the Docker API version itself (sets `DOCKER_API_VERSION` to the daemon's `ApiVersion` when it is below 1.44 and the variable is unset). Plain `dotnet test` must pass.
- **P4** `.gitattributes`: `*.sql text eol=lf`.
- **P5** `SchemaMigrator` accepts databases holding newer unknown migrations (rolling deploys); documented.
