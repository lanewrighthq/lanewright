# Task 3 review (Opus / high) — 8b248c2..66b24e0

**Task quality: Needs fixes.** Critical: none. Important: 2.

## Spec compliance: ❌ (two issues), the rest met
Met: one mapping table (`ProblemCatalog`), one writer (`ApiProblem`, used by challenge, forbid and exception handler; status pages through `IProblemDetailsService`), one counter (`ProblemShaping.Customize`); 5xx strips detail, instance, extensions and errors on every path; tenant rule from `EdgeLimits.MaxTenantLength` (G14), user/groups length + `IsStorable`; default tenant only when the claim is absent; no test-only branch in `JwtBearerOptions`; K64/K65 rows incl. `IdempotencyKeyReused` → 422 and G20's 503 title; G10; challenge detail fixed, plain `WWW-Authenticate: Bearer`; fallback policy authenticated, health anonymous; `/me` takes `Caller` first; G5 per segment; G12; the host's meter literal replaced; `Auth` row in `HostConfiguration` and the HostTests theory.
Extras judged acceptable: two-valued tenant/user claims refused; blank group refused; `/me` on `EnginePolicies.Tasks`; a char check instead of the K60 regex (`$` matches before a trailing `\n`; the `t1\n` row pins it).

⚠️ Not verifiable from the diff: `AddValidation()`, the 413/415 mapping and `BodyLimit` end to end (Tasks 4–5); `EngineExceptionHandler.cs:31` returns `BadHttpRequestException.Message` as the 4xx detail (framework binding messages name C# parameters and can echo raw input); `ProblemCatalog.cs:118` maps only a top-level `DbException` (a wrapped transient failure would be a 500); `/health/ready` 503 is text/plain (Task 2's writer; whole-branch review).

## Strengths
Clean split (catalog / one writer / shaping+count / handler); sound security choices (no validator echo, claim names only, 5xx stripped); tests over Kestrel incl. a secret-bearing exception from authorization asserting the exact body members and one log line, tokens never in logs; RED at compile and behavior level; no `[SuppressMessage]`.

## Important
1. `ApiProblem.cs:68`: with `TryWriteAsync`, a request whose `Accept` lists no JSON type gets no problem body from the API writer; on challenge/forbid/404/405 `UseStatusCodePages()` then writes `text/plain` "Status Code: 401; Unauthorized". Both global constraints break ("every non-2xx body is RFC 7807", M8 "the API counts its own refusals"). Fix: one API `IProblemDetailsWriter` with `CanWrite` always true; test with `Accept: text/xml` → 401 problem, counted once.
2. `docs/operations/engine-host.md:29-39`: no `Auth` row (controller's commit scope); `Auth:Authority`/`Auth:Audience` are required for the api role, so the doc leads to a host that fails at start. Add the row with defaults and the "absent tenant claim → `default`" rule.

## Minor
1. `ApiProblem.cs:58-65`: an `extensions` entry named `code` (or `title`/`status`) overwrites the catalog's members.
2. `ProblemAuthorizationResultHandler.cs:22`, `EnginePolicies.cs:29-35`: no test of the `forbidden` path or the five policies' role mapping; the forbid detail is an inline literal while the challenge detail is a named constant.
3. `Log.cs:11`: "the response is a bare 5xx" is inaccurate (it is a problem with `code` and `traceId`).
4. Test duplication: `FakeDatabaseException` / `FakeTransientException` are one double; the `UnusableClaims` rows repeat in `AuthTests` and `CallerResolverTests`; `TestTokens` hard-codes claim names that `AuthOptions` defaults declare.

## Controller decision
- New ruling **Q8** (rulings.md): the API's own always-writing problem+json writer; `BadHttpRequestException` details are fixed texts per status, never the framework's message.
- Fix round (one commit, docs/operations allowed): Important 1 per Q8 (+ the fixed details), Important 2, Minors 1–4, and one focused check of the DbException ⚠️ (if the runtime or persistence wraps a `DbException`, `ForException` must find a transient one in the inner exceptions; pinned by a test either way).
- Then a narrow re-review (Sonnet / low, per the roadmap's re-review rule) on the fix diff.
