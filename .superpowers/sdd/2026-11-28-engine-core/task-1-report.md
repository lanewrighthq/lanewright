# Task 1 report — solution scaffold

Commit: 39b5ead `chore: scaffold solution with build rules`

## Built
- `global.json` (9.0.203, latestFeature) and `net9.0` per R19. Step 2 `git init` skipped (R1); `.gitignore` from `dotnet new gitignore`.
- `Directory.Build.props`: the build rules from the brief. `Directory.Packages.props`: central versions, latest stable on nuget.org at build time: xunit.v3 4.0.3, xunit.runner.visualstudio 4.0.1, Microsoft.NET.Test.Sdk 18.12.0, Microsoft.Extensions.TimeProvider.Testing 11.0.1.
- `BpmnEngine.slnx` with Engine.Core (InternalsVisibleTo Engine.Core.Tests, no packages), Engine.Expressions (refs Core only), Engine.Core.Tests (OutputType Exe for xUnit v3, refs both, copies `Fixtures/**`, global `Using Xunit`).
- `tests/.editorconfig`; smoke test per R2 (theory over both assemblies, asserts the loaded name).

## Test evidence
RED (test project without ProjectReferences), `dotnet test BpmnEngine.slnx`:
```
System.IO.FileNotFoundException : Could not load file or assembly 'Engine.Core, ...'
(same for 'Engine.Expressions')
Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2
```
GREEN, `dotnet build BpmnEngine.slnx -warnaserror && dotnet test BpmnEngine.slnx`:
```
Build succeeded.
    0 Warning(s)
    0 Error(s)
Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2 - Engine.Core.Tests.dll (net9.0)
```
The brief says "1 passed"; R2's two assembly checks are two theory cases, hence 2.

Analyzer check: a temporary `public class Probe_Name` in src/Engine.Core failed the build with `error CA1707` (probe then deleted), so the tests/.editorconfig suppression does not reach src/.

## Files changed
.gitignore, BpmnEngine.slnx, Directory.Build.props, Directory.Packages.props, global.json, src/Engine.Core/Engine.Core.csproj, src/Engine.Expressions/Engine.Expressions.csproj, tests/.editorconfig, tests/Engine.Core.Tests/Engine.Core.Tests.csproj, tests/Engine.Core.Tests/SmokeTests.cs

## Analyzer rules turned off (R4)
Only the two the brief mandates, in tests/.editorconfig: CA1707 (underscored test names), CA1515 (xUnit classes must be public). None in src/; no root .editorconfig.

## Self-review
No findings. No extra source files; TimeProvider.Testing is both versioned centrally and referenced by the test project (used by later tasks).

## Concerns
- net9.0 is temporary (R19); the controller retargets to net10.0.
- TimeProvider.Testing 11.0.1 restores and builds on net9.0 without warnings; no test uses it yet.
