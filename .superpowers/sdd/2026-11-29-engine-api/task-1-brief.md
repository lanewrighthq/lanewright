### Task 1: Plan 2 hand-over — the runtime's client surface

**Files:**
- Modify: `src/Engine.Runtime/IProcessEngine.cs`, `ProcessEngine.cs`, `EngineException.cs`, `OptionChecks.cs`
- Modify: `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest,StorableText}.cs`; Create: `src/Engine.Runtime/Commands/CommandOutcome.cs`
- Modify (make `internal`): `Jobs/{JobExecutor,JobExecutorService,TimerStartRunner}.cs`, `History/{OutboxDispatcher,OutboxDispatcherService}.cs`, `Maintenance/{EngineMaintenance,MaintenanceService}.cs`, `Hosting/DatabasePreparationService.cs`, `Health/{Database,JobLag,Outbox,Partition}HealthCheck.cs`, `Telemetry/{EngineMetrics,CommandTelemetry}.cs`
- Modify: `src/Engine.Runtime/Hosting/{EngineOptions,EngineServiceCollectionExtensions}.cs`
- Test: `tests/Engine.Integration.Tests/Runtime/SurfaceTests.cs` (new), `IdempotencyTests.cs`, `CommandProcessorTests.cs`, `HostingTests.cs`, and every test that names `CommandStatus.Unchanged` / `JobGone` (12 places)

**Interfaces:**
- Consumes: Plan 2 as built.
- Produces:
  ```csharp
  namespace Engine.Runtime;
  public enum CommandStatus { Applied, Duplicate }                       // the only two a client ever gets (M13)
  public sealed record CommandResult(Guid InstanceId, CommandStatus Status);   // unchanged shape
  public enum EngineErrorCode { DefinitionNotFound, InstanceNotFound, StateTooLarge, TooManyConflicts, InvalidInput,
                                IdempotencyKeyReused }                  // new last member (K50)
  public static class OptionChecks {                                    // was internal (K52)
      public static bool IsDelay(TimeSpan value);
      public static IServiceCollection AddValidatedOptions<T>(this IServiceCollection services, Action<T> validate) where T : class;
      public static void Require(bool valid, string owner, string problem);
  }
  namespace Engine.Runtime.Commands;
  public static class StorableText { public static bool IsStorable(string text); /* Sanitize, EnsureVariables stay internal */ }
  internal enum CommandOutcome { Applied, Unchanged, Duplicate, JobGone }
  internal sealed record ProcessedCommand(Guid InstanceId, CommandOutcome Outcome) {
      /// <exception cref="InvalidOperationException">Unchanged or JobGone: a client command never gets them.</exception>
      public CommandResult ToClientResult();
  }
  // CommandProcessor (now internal): ExecuteAsync and StartAsync return Task<ProcessedCommand>.
  // CommandTelemetry.Succeeded(CommandOutcome); EngineMetrics.TrackAsync<T>(…, Func<T, CommandOutcome> outcomeOf).
  namespace Engine.Runtime.Hosting;
  public sealed class EngineOptions {
      public string ConnectionString { get; set; } = "";
      public bool MigrateOnStartup { get; set; } = true;
      /// <summary>Npgsql's Maximum Pool Size for the engine's data source; null keeps the connection string's value.</summary>
      public int? MaxPoolSize { get; set; }
      /// <summary>Npgsql's Max Auto Prepare; every engine SQL text is constant, so preparing them saves a parse per statement.</summary>
      public int MaxAutoPrepare { get; set; } = 64;
      internal EngineOptions Validated();   // MaxPoolSize null or ≥ 1; MaxAutoPrepare ≥ 0
  }
  ```

**Rules:**
- **M13, internal orchestration:** every class in the Files list above becomes `internal` (tests keep access through the existing `InternalsVisibleTo`). The exported types of `Engine.Runtime` are exactly the list in `Runtime_exports_only_the_client_surface`.
- **Status split (K48):** the processor, `JobExecutor` and `TimerStartRunner` use `CommandOutcome`; `ProcessEngine` is the one place that calls `ToClientResult()`. Telemetry outcome strings (`applied`, `duplicate`, `unchanged`) do not change.
- **`IdempotencyKeyReused` (K50):** `AppliedKeyAsync` throws it instead of `InvalidInput` when the stored fingerprint differs; message unchanged.
- **M9 in the runtime (K51):** `EnsureInput` refuses a tenant that `IsStorable` rejects with `InvalidInput` ("The tenant holds a character that cannot be stored …", via the existing `Unstorable`). `ProcessEngine.StartAsync` answers an unstorable `definitionKey` with `DefinitionNotFound` before any SQL (no such process can have been deployed: process ids are `xsd:ID`).
- **Data source:** `CreateDataSource` builds the connection string with `NpgsqlConnectionStringBuilder`, sets `MaxPoolSize` when the option has one and `MaxAutoPrepare` always. `AddEngineRuntime` registers `AddValidatedOptions<EngineOptions>(o => o.Validated())`. A connection string stays optional here (a host or test may register its own data source); the host requires it (Task 2).

- [ ] **Step 1: Failing tests**

```csharp
// SurfaceTests (new, no database)
[Fact] public void Runtime_exports_only_the_client_surface() {
    var exported = typeof(IProcessEngine).Assembly.GetExportedTypes().Select(t => t.FullName!).Order(StringComparer.Ordinal);
    Assert.Equal([
        "Engine.Runtime.CommandResult", "Engine.Runtime.CommandStatus", "Engine.Runtime.Commands.CommandProcessorOptions",
        "Engine.Runtime.Commands.StorableText", "Engine.Runtime.EngineErrorCode", "Engine.Runtime.EngineException",
        "Engine.Runtime.Health.EngineHealthChecksBuilderExtensions", "Engine.Runtime.Health.HealthOptions",
        "Engine.Runtime.History.OutboxOptions", "Engine.Runtime.Hosting.EngineOptions",
        "Engine.Runtime.Hosting.EngineServiceCollectionExtensions", "Engine.Runtime.IProcessEngine",
        "Engine.Runtime.Jobs.IServiceTaskHandler", "Engine.Runtime.Jobs.JobExecutorOptions",
        "Engine.Runtime.Jobs.ServiceTaskContext", "Engine.Runtime.Maintenance.MaintenanceOptions",
        "Engine.Runtime.OptionChecks", "Engine.Runtime.Telemetry.EngineTelemetry"], exported);
}
[Fact] public void A_client_gets_only_applied_or_duplicate() =>
    Assert.Equal([CommandStatus.Applied, CommandStatus.Duplicate], Enum.GetValues<CommandStatus>());
[Fact] public void Unchanged_and_JobGone_never_become_client_results() {
    /* new ProcessedCommand(id, Unchanged).ToClientResult() and (…, JobGone) → InvalidOperationException;
       Applied/Duplicate map to the same InstanceId and status */
}

// IdempotencyTests: rename A_key_reused_for_another_request_is_InvalidInput → A_key_reused_for_another_request_is_IdempotencyKeyReused;
// its Assert.All now expects EngineErrorCode.IdempotencyKeyReused.

// CommandProcessorTests
[Theory] [InlineData("t\u0000")] [InlineData("t\ud800")]
public async Task Unstorable_tenant_is_InvalidInput(string tenant) {
    /* Engine.StartAsync(tenant, "p") and Engine.CancelAsync(tenant, Guid.NewGuid(), "x") → EngineException InvalidInput;
       no PostgresException */
}
[Fact] public async Task Unstorable_definition_key_is_DefinitionNotFound() { /* StartAsync(Tenant, "p\u0000") → DefinitionNotFound */ }

// HostingTests
[Fact] public async Task Pool_size_and_auto_prepare_come_from_the_options() {
    /* AddEngineRuntime(o => { ConnectionString = db; MaxPoolSize = 7; MaxAutoPrepare = 16 }); resolve NpgsqlDataSource;
       new NpgsqlConnectionStringBuilder(ds.ConnectionString): MaxPoolSize == 7, MaxAutoPrepare == 16 */
}
[Fact] public async Task Engine_options_out_of_range_stop_the_host() { /* MaxPoolSize = 0 → host.StartAsync throws OptionsValidationException naming MaxPoolSize */ }
```

- [ ] **Step 2:** `dotnet build -warnaserror` → FAIL (`CommandOutcome`, `ProcessedCommand`, `IdempotencyKeyReused`, `EngineOptions.MaxPoolSize` do not exist).
- [ ] **Step 3:** Make the changes in **Rules**; update the 12 test usages of `CommandStatus.Unchanged`/`JobGone` to `CommandOutcome` (processor-level asserts read `.Outcome`; engine-level asserts keep `CommandStatus`).
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 warnings; Core 915 + all integration tests PASS (393 + the new ones).
- [ ] **Step 5:** Commit: `refactor(runtime): narrow the client surface (Plan 2 hand-over M9, M13)`

**Review focus:** no behavior change besides the three named (key reuse code, tenant check, key check); `ToClientResult` is the only mapping; nothing public that only the worker needs; telemetry outcome strings unchanged.


---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7). The ones that change this task's text, in full:

**G3 — Task 1: the Files list misses test files that stop compiling, and two classes that must become internal.**
- **RuntimeHarness:** `RuntimeHarness` is public and exposes `public CommandProcessor Commands` (RuntimeHarness.cs:99), `public JobExecutor Jobs` (:104) and `public JobExecutor NewExecutor(string)` (:180). Once both types are internal, this is CS0053.
- **Processor results:** `StateLimitTests.cs` (helper at :23 returns `Task<CommandResult>` from `h.Commands.ExecuteAsync`; `.Status` at :69, :90, :94) and `InstanceContentionTests.cs` (`TryAsync(Func<Task<CommandResult>>)` fed with `h.Commands.ExecuteAsync` at :70, :111–112) read processor results, which become `ProcessedCommand`.
- **Export list:** `Runtime_exports_only_the_client_surface` (plan:194–205) excludes `ProcessEngine` and `CommandRequest`, which are public today. Neither is on the "make internal" line (plan:144).
*Ruling:* "Task 1 also modifies `tests/…/Infrastructure/RuntimeHarness.cs` (members exposing `CommandProcessor` and `JobExecutor` become `internal`; the class stays public), `Runtime/StateLimitTests.cs` and `Concurrency/InstanceContentionTests.cs`. Processor-level assertions read `ProcessedCommand.Outcome`; engine-level ones keep `CommandResult`. `ProcessEngine` and `CommandRequest` become internal. The export-list test is the authority on what stays public."
*If wrong:* none.


**G13 — Task 1: stale counts.**
- "Core 915" (plan:234) is 916 since `315d737`.
- "12 test usages of `CommandStatus.Unchanged`/`JobGone`" (plan:146, 233; K48 "12 test lines") are 12 usages in all: 7 in `src`, 5 in tests (CommandProcessorTests 3, InstanceContentionTests 2).
*Ruling:* "Expected counts: Core 916; integration 393 plus the new tests. K48's cost is the 5 test usages plus the processor-result call sites of G3."
*If wrong:* none.


**G17 — Task 1: `MaxAutoPrepare` always overrides the connection string.**
The rule "sets `MaxPoolSize` when the option has one and `MaxAutoPrepare` always" (plan:188) silently replaces a `Max Auto Prepare` that an operator put in the connection string, unlike `MaxPoolSize` (null keeps the string's value).
*Ruling:* "`EngineOptions.MaxAutoPrepare` is `int?`, default null. Null leaves the connection string's value if it has one, else 64."
*If wrong:* none.


**G8 — All tasks, against the move to Windows (`3d4bf9f`): the plan's test commands assume Docker and an unlimited connection budget.**
- K45 and the Tests constraint (plan:55) speak of "one container". Every step runs plain `dotnet test …`.
- On this machine there is no Docker. `PostgresFixture` then needs `ENGINE_TEST_POSTGRES`, and the server allows 100 connections.
- Plan 3 adds about 20 test classes, each with a `TestDatabase` pool (up to 30, TestDatabase.cs:12) and a factory pool (`Engine:MaxPoolSize` 8). At xunit's default parallelism this can exhaust the server ("too many clients"); the hand-over runs with `-maxThreads 3`.
*Ruling:*
- "Where Docker is absent, every test step runs with `ENGINE_TEST_POSTGRES=Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'`.
- Use the test executable `tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -maxThreads 3`, with `-class`/`-namespace` filters in place of `--filter`.
- `EngineApiFactory` keeps `Engine:MaxPoolSize` 8. No API test holds more than 20 connections at once.
- The task reports state which mode ran."
*If wrong:* slower test runs; no code change.


