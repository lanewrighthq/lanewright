### Task 10: Incident ve yönetim işlemleri, host bağlantıları

**Files:**
- Modify: `src/Engine.Runtime/{IProcessEngine,ProcessEngine}.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`
- Create: `src/Engine.Runtime/Hosting/DatabasePreparationService.cs`
- Modify: `Directory.Packages.props`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (`Microsoft.Extensions.Hosting`)
- Test: `tests/Engine.Integration.Tests/Runtime/{ManagementTests,ScenarioTests,HostingTests}.cs`

**Interfaces:**
- Consumes: `RetryIncident(Guid IncidentId)`, `SetVariables(JsonObject Variables)`, `CancelInstance(string Reason)`; `CommandProcessor.ExecuteAsync`; `SchemaMigrator`, `PartitionMaintenance`, Task 7 ve 9'un servisleri.
- Produces:
  ```csharp
  // IProcessEngine'e eklenir:
  Task<CommandResult> SetVariablesAsync(string tenantId, Guid instanceId, JsonObject variables, string? idempotencyKey = null, CancellationToken ct = default);
  Task<CommandResult> CancelAsync(string tenantId, Guid instanceId, string reason, string? idempotencyKey = null, CancellationToken ct = default);
  Task<CommandResult> RetryIncidentAsync(string tenantId, Guid incidentId, string? idempotencyKey = null, CancellationToken ct = default);

  namespace Engine.Runtime.Hosting;
  public sealed class DatabasePreparationService(SchemaMigrator migrator, PartitionMaintenance partitions, TimeProvider time,
                                                 IOptions<EngineOptions> engine, IOptions<MaintenanceOptions> maintenance) : IHostedService;
  // EngineServiceCollectionExtensions'a eklenir:
  public static IServiceCollection AddEngineWorkers(this IServiceCollection services);   // JobExecutorService, OutboxDispatcherService, MaintenanceService
  ```

**Kurallar:**
- Üç metot ince sarmalayıcıdır: hedefler sırayla `InstanceTarget.Instance(instanceId)`, `Instance(instanceId)`, `Incident(incidentId)`. `reason` saklanamazsa `EngineException(InvalidInput)`. Hata eşlemesi Task 6'nın kurallarından gelir (bitmiş instance → `InstanceNotActive`, hiç olmamış → `InstanceNotFound`, bilinmeyen incident → `IncidentNotFound`).
- `DatabasePreparationService.StartAsync`: `MigrateOnStartup` ise `MigrateAsync`; her durumda `EnsureAsync(now, MonthsAhead)`. `AddEngineRuntime` bunu **ilk** hosted service olarak kaydeder: host, servisleri kayıt sırasıyla ve `StartAsync` bitmeden sonrakine geçmeden başlatır; böylece hiçbir komut partition'lar oluşmadan çalışmaz (default partition'a düşen satır o ayın partition'ının oluşturulmasını engeller).
- `AddEngineRuntime` (api rolü) döngü servislerini kaydetmez; `AddEngineWorkers` (worker rolü) üç `BackgroundService`'i ekler. Rol bayrakları Plan 3'ün işidir.

- [ ] **Step 1: Failing testler**

```csharp
// ManagementTests(PostgresFixture fixture)
[Fact] public async Task Failed_job_incident_can_be_retried() {
    /* ServiceThenTask(retries: 1), handler fırlatır: RunJobsAsync → incident (JobFailed). Handler düzeltilir.
       Engine.RetryIncidentAsync(Tenant, incident.Id) → Applied; incident 0 satır; yeni job satırı (id eski job'dan farklı, retries 1).
       RunJobsAsync → tasks == [after] */
}
[Fact] public async Task Retrying_an_incident_twice_reports_IncidentNotFound() { /* ikinci çağrı ve rastgele Guid → ExecutionException IncidentNotFound */ }
[Fact] public async Task Gateway_incident_is_resolved_after_fixing_the_variables() {
    /* NoMatch: start(amount=5) → incident NoMatchingCondition. SetVariablesAsync({amount: 2000}) → Applied (version 2).
       RetryIncidentAsync → Applied; tasks == [high]; incident 0 satır */
}
[Fact] public async Task Cancel_removes_every_row_of_the_instance() {
    /* BoundaryTask start (1 görev + 1 timer job). CancelAsync(Tenant, id, "müşteri vazgeçti") → Applied;
       user_task, job, incident, process_instance'ta bu instance'a ait satır yok; FindAsync → Cancelled;
       history'nin son kaydı InstanceEnded, DataJson.reason "müşteri vazgeçti" */
}
[Fact] public async Task Cancel_twice_reports_InstanceNotActive_and_unknown_reports_InstanceNotFound() { /* ikinci CancelAsync → ExecutionException InstanceNotActive; rastgele Guid → EngineException InstanceNotFound */ }
[Fact] public async Task SetVariables_merges_shallow_and_bumps_the_version() { /* start {a:1,b:1}; SetVariablesAsync({b:2}) → state.Variables == {a:1,b:2}; version 2 */ }
[Fact] public async Task SetVariables_on_an_ended_instance_reports_InstanceNotActive() { }
[Fact] public async Task Cancel_reason_with_nul_is_InvalidInput() { }

// ScenarioTests — Plan 1'in bpmn-js fixture'ları gerçek veritabanında; handler'lar "send-email" ve "erp.create-po" için kayıtlı
[Fact] public async Task Leave_request_approved_path() {
    /* DeployFixtureAsync("bpmnjs-leave-request.bpmn"); StartAsync("leave-request", {manager: "ali"}) → görev managerApproval, assignee "ali", candidate_groups {hr}, form_key "leave-approval".
       CompleteTaskAsync(…, {approved: true}) → job handler_type "send-email". RunJobsAsync → Completed; hiçbir yan satır kalmaz */
}
[Fact] public async Task Leave_request_rejected_path() { /* approved: false → Completed; handler çağrılmaz */ }
[Fact] public async Task Purchase_big_amount_needs_both_approvals() {
    /* "bpmnjs-purchase-order.bpmn": start {amount: 20000}; request tamamlanır → görevler [financeApproval, managerApproval] + 2 timer job (due T0+2 gün).
       İkisi de tamamlanır → job "erp.create-po"; RunJobsAsync → Completed; job tablosu boş */
}
[Fact] public async Task Purchase_approval_expires_after_two_days() {
    /* amount 20000; request ve managerApproval tamamlanır; AdvanceAsync(2 gün) → FindAsync Terminated; user_task, job, incident boş */
}

// HostingTests(PostgresFixture fixture)
[Fact] public async Task Host_prepares_an_empty_database_and_runs_the_workers() {
    /* boş veritabanı (migrated: false); Host.CreateApplicationBuilder: AddEngineRuntime(o => o.ConnectionString = …), AddEngineWorkers(),
       AddServiceTaskHandler<RecordingHandler>("send-email"); gerçek zaman. host.StartAsync →
       process_instance tablosu var; içinde bulunulan ayın history_event partition'ı var.
       IProcessEngine ile ServiceThenTask deploy + start → Eventually(user_task'ta "after"); Eventually(history_event'te bu instance için ≥ 5 satır).
       host.StopAsync 10 sn içinde istisnasız biter */
}
[Fact] public void Api_role_registers_no_worker_loops() {
    /* yalnızca AddEngineRuntime: IHostedService kayıtları == [DatabasePreparationService].
       AddEngineWorkers eklenince sıra: [DatabasePreparationService, JobExecutorService, OutboxDispatcherService, MaintenanceService] */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~ManagementTests|FullyQualifiedName~ScenarioTests|FullyQualifiedName~HostingTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `dotnet test` tümü PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): incident retry, cancel, set-variables and host wiring`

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
- **P11** Job executor (Task 7): `EngineException(StateTooLarge)` on `CompleteJob` is a failed handler attempt (retries, then an incident), not a K30 infrastructure retry; handler error text passes `StorableText.Sanitize` before `FailJob`; after any `ExecuteAsync` exception the executor re-runs the whole job (P10). Timer starts (Task 8): `TimerStartRunner` builds a new `StartInstance` with a new id for every attempt.
- **P12** The job executor acquires continuously, with at most `MaxConcurrency` handlers in flight (no round waits for its slowest handler); `RunOnceAsync` remains the test entry (Task 7).
- **P13** Executor job commands fence the consumed-job DELETE by the lease (`locked_by`, `locked_until`); 0 rows → rollback with `JobGone`, which the executor treats as stale (Task 7; Task 8 reuses `JobGone`).
- **P14** A one-off timer start due exactly at deploy time is scheduled (`DueAt < now` is the only "past" case) (Task 8 follow-up, done in Task 9).

## Task 10 notes from the controller
- Pre-flight rulings naming Task 10: F3 (shared RecordingHandler instance under "send-email" / "erp.create-po"), F4/F5 (DatabasePreparationService: fail startup only when MigrateAsync fails; log EnsureAsync failures), F9 (a) and (b) (bodies of the two empty tests), F12 (Log.cs may be modified), F15 (TryAddSingleton<SchemaMigrator>()), F17 (XML docs on IProcessEngine variables: must come from JsonNode.Parse), F23 (AddEngineRuntime never calls AddHealthChecks).
- The P11/P10 job semantics and K22 missing-row rules already exist — Task 10's management operations (RetryIncidentAsync / CancelAsync / SetVariablesAsync) go through CommandProcessor, not around it.
- **First, in a separate commit (`fix(runtime): history and maintenance robustness`), the three Task 9 review Minors** (`task-9-review.md`, "Minor") as ruled by the controller (P15):
  1. `PollingLoop`: after consecutive failed rounds, wait with the shared `Backoff.Exponential` (capped at 60 s, reset on success) instead of the plain poll interval. When a dispatch batch fails, retry its rows one at a time and set aside only the failing row(s) (`kind = 'history_failed'`, logged with the exception), so one poison row cannot stall history for every tenant.
  2. `EngineMaintenance`: a `DROP` that hits `lock_timeout` (55P03) is logged and the round continues — the idempotency-key cleanup still runs.
  3. `PartitionMaintenance.EnsureAsync`: set `lock_timeout` (500 ms) for each `CREATE … PARTITION OF`; a timeout skips that partition (reported like a blocked one) and is retried on the next run.
