### Task 8: Timer start event'leri

**Files:**
- Create: `src/Engine.Persistence/Jobs/TimerStartJobs.cs`, `src/Engine.Runtime/Jobs/TimerStartRunner.cs`
- Modify: `src/Engine.Persistence/Definitions/{DefinitionStore,DeployedDefinition}.cs`, `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`, `src/Engine.Runtime/Jobs/JobExecutor.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `tests/…/Infrastructure/InterceptingInstanceStore.cs`
- Test: `tests/Engine.Integration.Tests/Runtime/TimerStartTests.cs`

**Interfaces:**
- Consumes: `ProcessDefinition.TimerStartEvents : IReadOnlyList<StartEvent>`; `StartEvent.Timer : TimerSpec?`; `TimerSpec.ResolveFirst(EvaluationContext ctx) : TimerOccurrence?` (`ExpressionEvaluationException` fırlatabilir); `TimerOccurrence.DueAt`, `TimerOccurrence.Cycle : TimerCycle?`; `TimerCycle(DateTimeOffset Start, IsoDuration Interval, int? Repetitions)`; `TimerCycle.TryFirstAfter(DateTimeOffset after, out TimerOccurrence? occurrence) : bool`; `IsoDuration(int Years, int Months, int Days, TimeSpan Time)`; `ParseErrorCodes.InvalidTimer`; `CommandProcessor.PrepareStart`; Task 7.
- Produces:
  ```csharp
  namespace Engine.Persistence.Definitions;
  public sealed record ScheduledTimerStart(string StartEventId, DateTimeOffset DueAt);
  // DeploymentResult'a eklenir:
  public IReadOnlyList<ScheduledTimerStart> TimerStarts { get; init; } = [];

  namespace Engine.Persistence.Jobs;
  public sealed record TimerStartPayload(DateTimeOffset Start, int Years, int Months, int Days, long TimeTicks, int? Repetitions) {
      public static TimerStartPayload From(TimerCycle cycle);  public TimerCycle ToCycle();
      public string ToJson();  public static TimerStartPayload Parse(string json);     // STJ source-gen, camelCase
  }
  public sealed record NextTimerStart(Guid JobId, DateTimeOffset DueAt, string? PayloadJson);

  namespace Engine.Persistence.Instances;
  public sealed record TimerStartFire(InstanceCommit Start, string DefinitionKey, Guid JobId, string StartEventId, NextTimerStart? Next);
  // IInstanceStore'a eklenir:
  Task<CommitOutcome> CommitTimerStartAsync(TimerStartFire fire, CancellationToken ct = default);   // Committed ya da JobGone

  namespace Engine.Runtime.Jobs;
  public sealed class TimerStartRunner(DefinitionStore definitions, CommandProcessor commands, IInstanceStore instances,
                                       IIdGenerator ids, TimeProvider time, ILogger<TimerStartRunner> logger) {
      public Task<CommitOutcome> FireAsync(AcquiredJob job, CancellationToken ct = default);
  }
  ```

**Kurallar:**
- **Deploy'da planlama** (`DeployAsync`, yalnızca yeni sürüm açılırken): transaction'dan önce her `TimerStartEvents` elemanı için `Timer.ResolveFirst(new EvaluationContext([], now))`:
  - `ExpressionEvaluationException` → deploy reddedilir: `ParseError(startEvent.Id, ParseErrorCodes.InvalidTimer, mesaj)`, hiçbir şey yazılmaz.
  - `null` (tüm tekrarları geçmiş bir cycle) ya da cycle'sız ve `DueAt <= now` (geçmiş `timeDate`) → planlanmaz. R47 ile aynı ilke: kaçırılan tetikleme sonradan çalıştırılmaz.
  - aksi halde planlanır: `due_at = DueAt`, `payload` = `Cycle` varsa `TimerStartPayload.From(Cycle).ToJson()`, yoksa `NULL`.
  
  Aynı transaction'da (`DefinitionLock.Exclusive` altında), yeni tanım eklendikten sonra: `DELETE FROM job WHERE tenant_id = $1 AND kind = 'TimerStart' AND definition_id IN (SELECT id FROM process_definition WHERE tenant_id = $1 AND key = $2)`, ardından planlananların `INSERT`'i (`kind 'TimerStart'`, `definition_id` = yeni tanım, `element_id` = start event id, `retries 0`). `DeploymentResult.TimerStarts` planlananları taşır. Aynı XML yeniden deploy edilirse (yeni sürüm yok) job'lara dokunulmaz.
- **Ateşleme** (`JobExecutor` kurucusuna `TimerStartRunner timerStarts` eklenir; `TimerStart` job'ını `FireAsync`'e verir):
  1. Tanımı `GetAsync(job.TenantId, job.DefinitionId)` ile al; `commit = commands.PrepareStart(def, new StartInstance(ids.NewId(), null, null, job.ElementId))`.
  2. Sonraki tetikleme: `payload` yoksa yok. Varsa `cycle.TryFirstAfter(max(now, job.DueAt), out next)`: `false` → uyarı loglanır, cycle durur; `next == null` → tekrarlar bitti; aksi halde `new NextTimerStart(ids.NewId(), next.DueAt, job.Payload)` (ızgara `Start`'tan sayılır, payload aynen taşınır).
  3. `CommitTimerStartAsync`: tek transaction'da sırayla `DefinitionLock.Shared`; `DELETE FROM job WHERE tenant_id = $1 AND id = $2` (**1 satır silmeli; değilse `ROLLBACK` + `JobGone`** — job'ı başka bir worker ateşledi ya da yeni sürüm iptal etti); instance commit'inin komutları (Task 4–5); `Next` varsa yeni job `INSERT`'i (aynı `definition_id`, `element_id`).
- Paylaşımlı/özel advisory lock çifti şu yarışı kapatır: eski sürümün ateşlemesi sıradaki job'ı eklerken yeni sürümün deploy'u silme yapıyorsa, deploy ya önce biter (ateşleme `JobGone` alır) ya da ateşlemenin commit'ini bekler ve yeni eklenen job'ı da siler.
- Motor/altyapı hataları Task 7'deki backoff kuralına girer.

- [ ] **Step 1: Failing testler** (T0 = `RuntimeHarness.StartTime`; `Cycle(text)` = `Processes.TimerStart($"<timeCycle>{text}</timeCycle>")`)

```csharp
[Fact] public async Task Deploy_schedules_a_job_per_timer_start_event() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    var result = await h.Engine.DeployAsync(RuntimeHarness.Tenant, BpmnXml.Wrap(Cycle("R/PT1H")), Ct);
    Assert.Equal([new ScheduledTimerStart("ts", T0.AddHours(1))], result.TimerStarts);
    var job = Assert.Single(await h.JobsAsync());
    Assert.Equal(("TimerStart", result.Definition!.Id, "ts", T0.AddHours(1)), (job.Kind, job.DefinitionId, job.ElementId, job.DueAt));
    Assert.Null(job.InstanceId);
}
[Fact] public async Task Timer_start_fires_and_reschedules_on_the_grid() {
    /* R/PT1H: AdvanceAsync(1h10m) → process_instance 1 satır, business_key NULL, görevi "t";
       tek job: TimerStart, due_at T0+2h (ateşleme anından değil ızgaradan) */
}
[Fact] public async Task Missed_occurrences_coalesce_into_one_start() {
    /* R5/PT1H: AdvanceAsync(3h30m) → 1 instance; sıradaki job due T0+4h.
       AdvanceAsync(30m) → 2 instance, job due T0+5h. AdvanceAsync(1h) → 3 instance, job yok */
}
[Fact] public async Task One_off_duration_timer_start_fires_once() { /* <timeDuration>PT10M</timeDuration>: job due T0+10m; AdvanceAsync(10m) → 1 instance, job yok */ }
[Fact] public async Task Past_date_timer_start_is_not_scheduled() { /* <timeDate>2020-01-01T00:00:00Z</timeDate> → Success, TimerStarts boş, job yok */ }
[Fact] public async Task Timer_start_that_cannot_be_computed_rejects_the_deploy() {
    /* R/9999-12-31T23:59:59Z/P1Y → Success false; Errors'ta (ElementId "ts", Code InvalidTimer); process_definition 0 satır */
}
[Fact] public async Task New_version_cancels_the_old_versions_timer_starts() {
    /* v1 R/PT1H; Time.Advance(30m); v2 R/PT2H → tek job: definition_id v2, due_at T0+2h30m */
}
[Fact] public async Task New_version_without_a_timer_start_removes_the_job() { /* v2 = Processes.UserTask (aynı process id) → job yok */ }
[Fact] public async Task Redeploying_the_same_xml_keeps_the_schedule() { /* Time.Advance(30m); aynı XML → aynı job id, due_at T0+1h */ }
[Fact] public async Task Two_workers_firing_the_same_timer_start_start_one_instance() {
    /* job'ı JobStore.AcquireAsync ile al; aynı AcquiredJob ile iki FireAsync paralel →
       sonuçlar {Committed, JobGone}; process_instance 1 satır; sıradaki TimerStart job'ı 1 tane */
}
[Fact] public async Task Deploy_racing_with_a_firing_never_leaves_the_old_timer_running() {
    /* 20 tur, her turda yeni bir harness (yeni veritabanı): v1 R/PT1H, Time.Advance(1h), job JobStore.AcquireAsync ile alınır;
       FireAsync(job) ile DeployAsync(v2 = R/PT2H) paralel → sonunda definition_id v1 olan job yok; TimerStart job'ı tam 1 tane ve v2'nin */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~TimerStartTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre ve `*DefinitionStoreTests` → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): timer start events scheduled at deploy and fired on the cycle grid`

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
