# Security policy

## Supported versions

Lanewright has no release yet. Security fixes go to the `main` branch only.

## Reporting a vulnerability

Do not open a public issue, discussion or pull request for a security problem.

Report it privately on GitHub: open the repository's **Security** tab and choose **Report a vulnerability**. Only the
maintainers can read the report.

Please include:

- what an attacker can do, and what they need for it (a token, a role, network access);
- the steps to reproduce it, with the BPMN file or the request if one is involved;
- the commit you tested.

## What to expect

- A first reply within 7 days.
- A fix or a plan once the report is confirmed. You are told when the fix is merged.
- Credit in the release notes, unless you ask not to be named.

## Scope

In scope: the engine, the HTTP API, the expression language and the modeler in this repository.

Out of scope: TLS, CORS, rate limits and request timeouts. The host does not configure them; they belong to the
deployment in front of it. See [docs/operations/engine-host.md](docs/operations/engine-host.md).
