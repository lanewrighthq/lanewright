# The Lanewright series: YouTube and Medium

This is the plan for the video series and the articles that go with it. Scripts are in this folder, one file per episode.

- YouTube: https://www.youtube.com/@lanewrighthq
- Medium: https://medium.com/lanewrighthq
- Site: https://lanewrighthq.github.io/

## Two seasons

**Season 0, "How we got here".** The code that already exists, one episode per finished piece of work. The code does
not change while we record, so these episodes can be recorded in a batch.

**Season 1, "Feature by feature".** Every new feature is one pull request, one tag, one video and one article. The
video description links the tag, so a viewer can check out exactly the code they saw.

## Season 0

| # | Video | Based on | Medium article |
|---|---|---|---|
| 0 | Trailer: why a BPMN engine for .NET, and why with AI (2 to 3 min) | The design document | "Why I'm building another BPMN engine" |
| 1 | Demo: draw a process, deploy it, run it | Modeler and engine | None; the video is enough |
| 2 | Running BPMN without a database | `Engine.Core` | The token model and the state machine |
| 3 | Writing our own expression language | `Engine.Expressions` | Why not an existing script engine |
| 4 | Storage and concurrency | `Engine.Persistence`, `Engine.Runtime` | What happens when two commands arrive together |
| 5 | Jobs, timers and the outbox | `Engine.Runtime` | "What if a step runs twice?" |
| 6 | The API and its security | `Engine.Api` | An error response must never leak a secret, and the test for it |
| 7 | The contract between the modeler and the engine | `modeler/`, `engine-contract.json` | Golden files |
| 8 | The load test: what broke | `tests/Engine.LoadTests` | The numbers and the fixes |
| 9 | How it was built with AI | The roadmap, the plans, the reviews | Which model did which job, and what it cost |

## The shape of an episode (8 to 12 minutes)

1. **Hook (30 s).** Show the working result first.
2. **Demo (2 min).** A real process on the screen.
3. **Code tour (5 to 6 min).** Three files at most. Explain one decision, not everything.
4. **The AI part (2 min).** What the AI got right, what it got wrong, where a human stepped in.
5. **Next (20 s).**

Every description has the tag link, the Medium article and the site.

## How Medium differs

An article is not the transcript of the video. The video says how it works; the article says why it was decided that
way. The article comes out two or three days after the video and embeds it.

## Pace

- One video every two weeks, and one article in the same week.
- Three episodes are ready before the first one is published.
- Season 0 takes about five months at this pace. Episodes 3 and 5 can be merged into their neighbours to shorten it.

## Language

Scripts are written first and read aloud, in plain English with short sentences. Subtitles are made from the script.

## Before the first code episode

1. **The repository is public and holds the code.** Every description links a tag.
2. **A five-minute way to try it.** The host does not start without an identity provider today. Episode 1 needs a
   development setup: PostgreSQL and a ready identity provider behind one `docker compose up`.

Episode 0 depends on neither.

## Status

| Episode | Script | Recorded | Published |
|---|---|---|---|
| 0 | Draft: [episode-00-trailer.md](episode-00-trailer.md) | No | No |
| 1 | Shot list: [episode-01-demo.md](episode-01-demo.md); waits for the development setup | No | No |
