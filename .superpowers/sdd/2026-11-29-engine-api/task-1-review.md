# Task 1 review (Opus / medium) — 1788b01..0066445

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Files list plus the G3 additions: every listed file has a hunk (incl. `RuntimeHarness`, `StateLimitTests`, `InstanceContentionTests`).
- Make-internal line: all classes internal (3 Jobs, 2 History, 2 Maintenance, `DatabasePreparationService`, 4 health checks, `EngineMetrics`; `CommandTelemetry` already was). Per G3 also `ProcessEngine`, `CommandRequest`, `CommandProcessor`.
- Export list in `SurfaceTests.cs:16-25` matches the brief exactly (18 entries, same order).
- `ToClientResult` is the only mapping: `new CommandResult(` only in `CommandOutcome.cs:33-34`; `ToClientResult()` called only at `ProcessEngine.cs:38` and `:81`.
- Telemetry strings `applied`/`duplicate`/`unchanged` unchanged; JobGone still counts as `unchanged`.
- Behavior changes: only `IdempotencyKeyReused` (message unchanged), the tenant `IsStorable` check in `EnsureInput`, the definition-key check before SQL (`ProcessEngine.cs:27-34`), plus G17.
- G17: `MaxAutoPrepare` is `int?`; null keeps the string's value, else 64. G13 counts used.
- ⚠️ Not verifiable from the diff: the suite counts; `ShouldSerialize` for every keyword spelling (the two tested spellings are covered).

## Strengths
- `ProcessedCommand.ToClientResult()` is the single client mapping and throws on Unchanged/JobGone.
- The behavior tests discriminate old from new code (exact `EngineException` type; the keep-the-string test expects 0), so compile-only RED does not lower trust.
- Implementer's open points 2–4 judged correct (char codes instead of a lone surrogate in `[InlineData]`; `ShouldSerialize`; the extra `StorableText_shows_only_its_check` guards K52).

## Minor
1. `CommandProcessor.cs:39-42`: the `ExecuteAsync` exception doc misses `IdempotencyKeyReused`.
2. `ProcessEngine.cs:12`: `DeployAsync` skips `EnsureInput`, so an unstorable tenant on deploy still reaches PostgreSQL (outside K51's letter).
3. `CommandProcessorTests` `Unstorable_definition_key_is_DefinitionNotFound`: only U+0000; make it a Theory over 0x0000 and 0xD800.
4. `HostingTests` `Engine_options_out_of_range_stop_the_host`: branches on its parameter; style only.

## Controller decision
Minors 1–3 go into one fix commit by the implementer; minor 4 is left (style). The fix is small, so the controller checks its diff itself (as P19), no separate re-review.
