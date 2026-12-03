# The modeler

`modeler/` is a static page: Vite + TypeScript around one bpmn-js `Modeler`. It draws only the elements the engine runs,
edits the engine's `ext:` attributes, opens and saves BPMN XML, deploys to the engine and marks the elements the engine
refused. Everything it knows about the engine is in two committed files, `modeler/ext-moddle.json` and
`modeler/engine-contract.json`; .NET tests compare both with the engine, so a change on either side without the other is
a red `dotnet test`.

Commands run from `modeler/` (Node 24 LTS, npm 11).

## Run it for development

1. `npm ci` (once; the lock file is committed).
2. Start the engine host; its launch profile listens on `http://localhost:5080`.
3. `npm run dev`. The page calls the API under `/engine-api`, and Vite's dev server forwards that path to the host
   (`/engine-api/deployments` becomes `/deployments`). Only the exact prefix `/engine-api/` is forwarded.

Copy `.env.example` to `.env.local` to change the two settings: `VITE_ENGINE_API_BASE` (the path the page uses) and
`ENGINE_API_URL` (where the dev server forwards it). Neither is a secret, and there is no token variable.

## The token

Deploying needs a bearer token of a caller with the role `engine-deployer` or `engine-admin` (the engine's OIDC
authority issues it). Paste it into the **Token** field:

- It is kept in one variable of the page, never in `localStorage`, `sessionStorage`, a cookie, the URL or a log, and it is
  gone when the page is reloaded. Use **Forget token** to drop it earlier.
- The field is emptied when the token is taken. **Check token** calls `GET /me` and shows the user, the tenant and the
  roles; whether the token may deploy is a hint, the engine decides.
- The field is a bare password input outside any form, without a name, with `autocomplete="off"`. If the browser still
  offers to save a password, **decline**: a saved token would be stored by the browser, against the design.

## What the page shows

- **Open** (or a file dropped on the canvas) takes UTF-8, or UTF-16 with a byte-order mark. A file that is not text, or
  not a BPMN diagram, leaves the open diagram as it was. Unsaved changes are asked about before they are replaced, and
  the browser warns before the page is left.
- **Save** downloads `<process id>.bpmn`. A page cannot see what the browser did with the download, so the diagram counts
  as saved as soon as the file is handed to the browser: if you cancel the browser's save dialog, the page will not warn
  about the unsaved changes the next time you replace or leave the diagram.
- **Deploy** sends the diagram to `POST /deployments`. A refusal lists every error the engine reports (at most 100 and a
  "too many errors" entry) in the engine's order; each error that names an element marks it on the canvas with a count
  badge, and a click on the list entry goes to it, also inside a collapsed sub-process. Anything else that can go wrong (an
  expired token, a missing role, a file over the limit, the database down, no network) shows one fixed message, with the
  trace id when the engine gave one. A 502 or 504 from the proxy in front of the engine (what a stopped engine looks like)
  says the engine cannot be reached; a token with a character an HTTP header cannot carry is refused before any request.
- **When the page itself fails** (a bug, a browser limit) the user sees the standard text, "The operation failed. Contact
  your system administrator.", and the browser console gets one line: a fixed text for the action that failed and the
  name of the error, nothing else. The error's message is never logged, because a parser's message can quote the diagram.

## Production

`npm run build` writes `modeler/dist/`: static files. Serve them from the reverse proxy that fronts the engine (IIS,
ingress, nginx), and:

- serve the page and the proxy over **HTTPS only**: the bearer token travels on that connection;
- serve the page at the **root of its origin**: the built page loads `/assets/...` by absolute path (to serve it under a
  folder, set Vite's `base` and build again);
- forward `/engine-api/` to the engine's root (strip the prefix), keeping `Authorization` and the response headers
  `Location`, `Idempotent-Replayed` and `Retry-After`;
- do **not log the `Authorization` header** (or the body) of that path in the proxy's access log;
- allow request bodies of at least `Api:MaxDeploymentBytes` (4 MiB by default) on that path;
- send the page's Content-Security-Policy as a response header too (`index.html` carries it in a `<meta>` element:
  `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:;
  connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none'`), and add `frame-ancestors 'none'` to the
  header: a `<meta>` policy cannot carry that directive, and the page holds a token and a Deploy button, so it must not
  be framed.

The engine host sets no CORS policy and the page needs none: it calls the API on its own origin. `npm run preview` serves
the built files with no proxy, so Deploy does not work there; use `npm run dev` or a real reverse proxy.

## Tests

- `npm run typecheck` checks `src/`, the tests and the two Vite configs; `npm test` runs the Node project (`test/unit`)
  and the browser project (`test/browser`, a real browser, headless).
- Locally the browser tests drive the **installed Microsoft Edge** (`channel: msedge`); nothing is downloaded. On a Linux
  agent run `npx playwright install chromium` once and set `PLAYWRIGHT_CHANNEL=chromium-default` to use Playwright's own
  Chromium. Git Bash: `PLAYWRIGHT_CHANNEL=chromium-default npm test`; PowerShell: `$env:PLAYWRIGHT_CHANNEL='chromium-default'; npm test`.
- The engine-side checks are xUnit tests: `tests/Engine.Core.Tests/Modeler/ModelerContractTests.cs` (the contract and
  the moddle against the parser) and `tests/Engine.Integration.Tests/Api/ModelerContractTests.cs` (the API paths, the
  file part, the deploy roles, the problem codes and the names of the response members the page reads, each written with
  the API's own JSON options; the assembly's PostgreSQL fixture starts for it, so run it as the other integration tests are
  run).

## The round trip: golden files

`modeler/test/roundtrip/` holds the XML the modeler saves, drawn with the real modeler by `test/browser/roundtrip.test.ts`,
and the engine's parser reads every file in a .NET test (`tests/Engine.Core.Tests/Modeler/ModelerRoundTripTests.cs`):

- `valid/<kind>.bpmn`: one sample of each `flowElements` entry of `engine-contract.json`,
  `valid/connections-and-artifacts.bpmn` (a pool with two lanes, conditional and default flows, an annotation with an
  association, a group) and `valid/collapsed-sub-process.bpmn` (the replace menu's collapsed sub-process, whose children
  sit on a second plane). The parser must accept all of them, and every contract entry must appear in one.
- `resaved/<fixture>.bpmn`: each engine fixture `tests/Engine.Core.Tests/Fixtures/bpmnjs-*.bpmn` opened and saved by the
  modeler. The parser must read it as the same process (nodes, flows, `ext:` values).
- `invalid/<name>.bpmn` with `invalid/<name>.errors.json` (`[{ "elementId", "code" }]`, in the engine's order): the parser
  must report exactly those errors, and the page must mark exactly those elements.

The files are the contract between the two suites, and they are reviewed as diffs:

- `npm test` compares what the modeler saves with the files, byte for byte. A bpmn-js upgrade, or a change to the page, that
  alters the saved XML fails until `npm run test:update` rewrites the files and the diff has been read. Under `CI=true`
  a missing file fails instead of being written.
- The files are LF (`.gitattributes`), and the drawings use fixed ids and positions, so a second run changes nothing.
- A golden that no drawing or fixture produces any more fails a test of its own: the three folders are compared with what
  the tests write.
- The .NET project links the folder and writes the list of files the build saw into the test assembly, so a golden that is
  renamed or deleted is not read from an old copy in `bin/` (the copy never deletes).
- `Unsupported_kinds_are_refused` (in `ModelerContractTests`) tries every flow node and event definition of the BPMN
  standard that the contract does not list: when the engine learns one, that test fails until `engine-contract.json` lists
  it and a sample is drawn for it.

## Checks before a merge

The repository has no pipeline; these are the commands one would run, in order, from the repository root (Git Bash;
a Linux agent runs `npx playwright install chromium` once and sets `PLAYWRIGHT_CHANNEL=chromium-default` for `npm test`):

```
npm --prefix modeler ci
npm --prefix modeler run typecheck
npm --prefix modeler test
npm --prefix modeler run build
dotnet build BpmnEngine.slnx -warnaserror
dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj
dotnet test --project tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj
```

The integration project needs a PostgreSQL server: its connection string is read from the environment variable `ENGINE_TEST_POSTGRES`.
