# Plan 4 Task 4 review (Sonnet / medium) — d06a51b..03351c6

**Task quality: Approved.** Critical: none. Important: none.

Spec ✅: proxy key `/engine-api/` with exact rewrite, `/engine-api-other/x` not caught, `loadEnv` (H12); in-memory token behind `TokenSource`, bare password input (H13); status-first mapping incl. 403 `invalid-identity`, proxy HTML 413, 503 + `Retry-After`; 422 `invalid` only with the contract code and an `errors` array (`{elementId, code, message}`); refused elements marked via `registry.get` (`ghost`, `__proto__`, `constructor` safe); open/save keep the XML, UTF-16 BOM decoded, failed import restores; `Engine.Api` constants only (`DeploymentEndpoints.Path`/`FileField`, `MeEndpoints.Path`) — S5; H8 C# tests compare paths, part name, `deployRoles` with the `Deploy` policy, problem codes with `ApiErrors`; commit 1 closes Task 3's decision.
Security ✅: token only in `Authorization` (`credentials: 'omit'`); `console.` only in `main.ts` (guarded); all DOM text via `el()` text nodes; `<img onerror>` payload test; non-422 failures show fixed text + `traceId`/`retryAfter`.
Points: 5 Integration classes acceptable (constants only; run the full suite before merge); no real-token smoke acceptable (note: real multipart binding and real 201/200/403 not exercised); RED by removal + six mutations acceptable.

## Minor
1. `task-4-report.md` note 5 misstates the append entry ids (`append.userTask`, not `append.user-task`).
2. `app.ts:317-321`: `save()` clears `dirty` even if the trigger fails.
3. `app.ts:251`: "Forget token" leaves text in the field.
4. `engineClient.ts:630-631`: a 422 with an empty `errors` array shows "0 problems".
5. Numeric status literals named by the map: fine.

## Controller decision
Task 4 accepted. Minors 2–4 go as the Task 5 implementer's first commit (`fix(modeler): Task 4 review follow-ups`); Minor 1 noted here; Minor 5 accepted. The full Integration suite runs once in the plan-end verification.
