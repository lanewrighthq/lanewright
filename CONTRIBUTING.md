# Contributing to Lanewright

Thank you for your interest. This page says how to set up the project, what a pull request must pass and how changes
are reviewed.

## Before you start

- **Bugs:** open an issue with the bug report form. Include the BPMN file, or the smallest part of it that shows the problem.
- **Features:** open an issue first and wait for a reply before you write code. The engine supports a fixed set of BPMN
  elements, and a new one touches the parser, the executor, the modeler and their shared contract.
- **Questions:** use Discussions, not issues.
- **Security problems:** follow [SECURITY.md](SECURITY.md). Do not open a public issue.

## Set up

| Tool | Version |
|---|---|
| .NET SDK | 10.0.4xx (see `global.json`) |
| Node.js and npm | Node 24, npm 11 |
| Docker, or PostgreSQL 17 | For the integration tests |

The integration tests start a PostgreSQL container. To use a running server instead, set `ENGINE_TEST_POSTGRES` to its
connection string; the role needs `CREATEDB`.

## Checks before a pull request

Run these from the repository root. CI runs the same commands.

```
npm --prefix modeler ci
npm --prefix modeler run typecheck
npm --prefix modeler test
npm --prefix modeler run build
dotnet build BpmnEngine.slnx -warnaserror
dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj
dotnet test --project tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj
```

On Linux, the modeler's browser tests need Playwright's Chromium: run `npx --prefix modeler playwright install chromium`
once and set `PLAYWRIGHT_CHANNEL=chromium-default`. On Windows they use the installed Microsoft Edge.

## Rules for a change

- **One problem per pull request.** Do not mix a fix with unrelated cleanup.
- **Tests come with the change.** A bug fix has a test that fails without it.
- **Warnings are errors.** The build runs with `TreatWarningsAsErrors` and the recommended analyzers.
- **Code and comments are in English.** Follow the naming and the patterns of the code around your change.
- **The engine and the modeler change together.** If you add or change a BPMN element, update
  `modeler/engine-contract.json`, `modeler/ext-moddle.json` and the golden files in `modeler/test/roundtrip/`. See
  [docs/operations/modeler.md](docs/operations/modeler.md).
- **No new dependency without an issue.** Package versions are pinned in `Directory.Packages.props` and
  `modeler/package.json`.

## Commit messages

Use the form `type(scope): summary`, for example `fix(load): refused calls are visible`. The types in use are `feat`,
`fix`, `test`, `docs` and `chore`.

## Review

A maintainer reviews every pull request. CI must pass before a merge. Expect questions about edge cases, concurrency and
what happens when a step runs twice.

## License of contributions

Lanewright is licensed under the [Apache License 2.0](LICENSE). By submitting a contribution you agree that it is
licensed under the same terms, as section 5 of the license says.
