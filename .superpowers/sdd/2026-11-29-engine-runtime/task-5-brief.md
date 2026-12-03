### Task 5: Efekt uygulayıcı

**Files:**
- Create: `src/Engine.Persistence/Instances/EffectBatchWriter.cs`, `src/Engine.Persistence/Outbox/HistoryPayload.cs`
- Modify: `src/Engine.Persistence/Instances/IInstanceStore.cs` (iki yeni metot), `src/Engine.Persistence/Instances/PostgresInstanceStore.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/{EffectApplierTests,HistoryPayloadTests}.cs`

**Interfaces:**
- Consumes: Task 4; `UserTaskCreated`, `UserTaskCompleted`, `UserTaskCancelled`, `JobScheduled`, `JobCancelled`, `IncidentRaised`, `IncidentResolved`, `HistoryRecorded(HistoryKind Kind, string? ElementId, Guid? TokenId, DateTimeOffset At, JsonObject? Data)`, `InstanceEnded`.
- Produces:
  ```csharp
  // IInstanceStore'a eklenir:
  Task ConsumeJobAsync(string tenantId, Guid jobId, CancellationToken ct = default);                 // durum değişmeden job satırını siler (CONTRACT 5)
  Task<Guid?> FindAppliedKeyAsync(string tenantId, string idempotencyKey, CancellationToken ct = default);   // anahtarın uygulandığı instance

  namespace Engine.Persistence.Instances;
  internal static class EffectBatchWriter { public static void Append(NpgsqlBatch batch, InstanceCommit commit, long newVersion); }

  namespace Engine.Persistence.Outbox;
  public sealed record HistoryEntry(Guid InstanceId, long InstanceVersion, int Ordinal, string Kind, string? ElementId, Guid? TokenId, DateTimeOffset At, string? DataJson);
  public static class HistoryPayload {
      public const string OutboxKind = "history";
      public static byte[]? Write(Guid instanceId, long version, IReadOnlyList<EngineEffect> effects, DateTimeOffset now);   // null: yazılacak olay yok
      public static IReadOnlyList<HistoryEntry> Read(ReadOnlySpan<byte> utf8);   // bozuk içerik → JsonException ya da FormatException
  }
  ```

**Kurallar:**
- `CommitAsync` batch'i şu sırayla kurar: (1) durum komutu (Task 4), (2) efektler **listedeki sırayla**, (3) history varsa bir `outbox` satırı, (4) `ConsumedJobId` varsa job silme, (5) `IdempotencyKey` varsa anahtar ekleme. Batch'ten sonra ilk komutun etkilediği satır 1 değilse `ROLLBACK` + `Conflict`. `idempotency_key_pkey` üzerinde `23505` → `ROLLBACK` + `DuplicateKey`.
- Efekt → komut:

  | Efekt | Komut |
  |---|---|
  | `UserTaskCreated` | `INSERT INTO user_task (tenant_id, id, instance_id, element_id, assignee, candidate_groups, form_key, created_at)` |
  | `UserTaskCompleted`, `UserTaskCancelled` | `DELETE FROM user_task WHERE tenant_id = $1 AND id = $2` |
  | `JobScheduled` | `INSERT INTO job (tenant_id, id, kind, instance_id, element_id, handler_type, due_at, retries)` — `kind` = `Kind.ToString()` |
  | `JobCancelled` | `DELETE FROM job WHERE tenant_id = $1 AND id = $2` |
  | `IncidentRaised` | `INSERT INTO incident (tenant_id, id, instance_id, element_id, job_id, code, message, created_at)` — `created_at` = `commit.Now` |
  | `IncidentResolved` | `DELETE FROM incident WHERE tenant_id = $1 AND id = $2` |
  | `HistoryRecorded`, `InstanceEnded` | komut yok (history payload'a / durum komutuna girer) |
  | başka her tür | `NotSupportedException` (çekirdeğe eklenen yeni bir efekt sessizce düşmez) |

- History payload (tek outbox satırı, `kind = 'history'`, `created_at = commit.Now`); `null` alanlar yazılmaz, `ordinal` dizideki sıradır:
  ```json
  {"instanceId":"<guid>","version":2,"events":[{"kind":"ElementCompleted","elementId":"t","tokenId":"<guid>","at":"2026-01-01T00:00:00.0000000+00:00","data":{}}]}
  ```
  Olay üreten efektler, efekt sırasıyla: `HistoryRecorded` (kind = `Kind.ToString()`, alanları aynen) ve runtime'ın eklediği dört kayıt — yoksa görevi kimin tamamladığı ve incident'in metni hiçbir yerde kalmaz:

  | Efekt | `kind` | `elementId` / `tokenId` | `at` | `data` |
  |---|---|---|---|---|
  | `UserTaskCreated` | `UserTaskCreated` | `ElementId` / `TokenId` | `CreatedAt` | `{taskId, assignee, candidateGroups, formKey}` |
  | `UserTaskCompleted` | `UserTaskCompleted` | yok | `now` | `{taskId, completedBy}` |
  | `IncidentRaised` | `IncidentRaised` | `ElementId` / yok | `now` | `{incidentId, code, message, jobId}` |
  | `IncidentResolved` | `IncidentResolved` | yok | `now` | `{incidentId}` |

- Her `DateTimeOffset` parametresi `Pg.Utc(…)` ile gönderilir.

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public async Task User_task_effects_create_and_delete_the_row() {
    /* UserTask: start(initiator=ali) commit → user_task 1 satır: element_id "t", assignee "ali", candidate_groups {hr,it},
       form_key "leave-form", instance_id, created_at T0. Complete commit → 0 satır */
}
[Fact] public async Task Jobs_become_job_rows() {
    /* ServiceThenTask(): start → job: kind 'Service', handler_type 'send-email', retries 3, attempts 0, due_at T0, locked_by NULL, definition_id NULL.
       Timer: start → job: kind 'Timer', due_at T0+5m, retries 0, handler_type NULL */
}
[Fact] public async Task Effects_are_applied_in_list_order() {
    /* elle kurulmuş efekt listesi [JobScheduled(j), JobCancelled(j), JobScheduled(k)] (geçerli bir v1 durumuyla, ExpectedVersion 1)
       → job tablosunda yalnızca k */
}
[Fact] public async Task Timer_due_date_with_offset_is_stored_as_the_same_instant() {       // Review Focus 2
    /* Timer gövdesinde <timeDate>2026-12-01T09:00:00+03:00</timeDate>: start commit → Committed;
       job.due_at == 2026-12-01T06:00:00Z */
}
[Fact] public async Task Incident_effects_create_and_delete_the_row() {
    /* NoMatch: start(amount=5) → incident: code "NoMatchingCondition", element_id "x", job_id NULL, created_at T0.
       SetVariables(amount=2000) commit, RetryIncident commit → incident 0 satır, user_task'ta "high" */
}
[Fact] public async Task History_goes_to_one_outbox_row_per_command() {
    /* UserTask start → outbox 1 satır, kind 'history'; HistoryPayload.Read(payload):
       InstanceVersion hepsi 1, Ordinal 0..4, Kind == [InstanceStarted, ElementActivated, ElementCompleted, ElementActivated, UserTaskCreated] */
}
[Fact] public async Task Conflict_rolls_back_every_effect() { /* TwoTasks: complete(t1) sonucu ExpectedVersion 9 ile → Conflict; user_task hâlâ yalnızca t1; outbox satır sayısı değişmez */ }
[Fact] public async Task Consumed_job_is_deleted_with_the_commit_and_kept_on_conflict() {
    /* ServiceThenTask: CompleteJob sonucu + ConsumedJobId, ExpectedVersion 9 → Conflict, job satırı duruyor;
       ExpectedVersion 1 → Committed, job 0 satır, user_task "after" */
}
[Fact] public async Task ConsumeJobAsync_deletes_only_that_tenants_job() { /* aynı id ile t1 ve t2'de job satırı (SQL ile); ConsumeJobAsync("t1", id) → t2'ninki durur */ }
[Fact] public async Task Idempotency_key_is_stored_with_the_commit() {
    /* instance A commit'i IdempotencyKey "k1" → Committed; FindAppliedKeyAsync(T, "k1") == A.
       instance B (ExpectedVersion 0) aynı anahtarla → DuplicateKey; B için process_instance / user_task / outbox satırı yok.
       "t2"de aynı anahtar → Committed */
}
[Fact] public async Task Load_by_task_and_by_incident_find_the_instance() { /* UserTask(taskId) ve Incident(incidentId) hedefleri doğru InstanceId/Version döner; bilinmeyen id ve başka tenant → null */ }
[Fact] public async Task Cancel_leaves_no_rows_behind() { /* BoundaryTask: start (1 task + 1 timer job) → CancelInstance commit → user_task 0, job 0; FindAsync → Cancelled */ }
[Fact] public async Task Unknown_effect_type_is_refused() { /* sealed record Alien : EngineEffect içeren commit → NotSupportedException; hiçbir satır yazılmaz */ }

// HistoryPayloadTests
[Fact] public void Payload_round_trips() { /* Write → Read: aynı sıra, Ordinal 0..n-1, Kind/ElementId/TokenId/At eşit; UserTaskCompleted kaydının DataJson'ında taskId ve completedBy */ }
[Fact] public void Effects_without_history_give_no_payload() => Assert.Null(HistoryPayload.Write(Guid.NewGuid(), 2, [new JobCancelled(Guid.NewGuid())], default));
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~EffectApplierTests|FullyQualifiedName~HistoryPayloadTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre ve Task 4 testleri → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): apply effects, history outbox row and idempotency key in the state transaction`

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
