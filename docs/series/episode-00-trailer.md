# Episode 0: Why I'm building a BPMN engine for .NET, with AI

- **Length:** 2 to 3 minutes (about 330 spoken words)
- **Needs:** nothing from the repository; screen recordings of the modeler are optional
- **Title options:**
  - I'm building a BPMN engine for .NET with AI. Here's the plan.
  - Why I'm writing my own BPMN engine (and letting AI write most of it)
- **Thumbnail text:** BPMN engine. From scratch. With AI.

## Script

Read it aloud twice before recording. A slash marks a short pause.

### Hook (0:00)

> **On screen:** the Lanewright logo, then a simple BPMN diagram.

Many .NET teams that need a workflow engine / end up running a Java one.

I wanted a BPMN engine that feels at home in .NET. / So I'm building one. / From scratch. / And AI is writing most of the code.

This channel shows how.

### What it is (0:20)

> **On screen:** the four boxes from the site: Engine, HTTP API, Worker, Modeler.

The project is called Lanewright. / It is open source, under the Apache licence.

You draw a process in the browser. / The engine checks it, stores it and runs it. / The state lives in PostgreSQL.

There is an HTTP API to start processes and complete tasks, / and a worker that runs service tasks and timers.

### The rules I set (0:50)

> **On screen:** three short lines of text, one at a time.

I set three rules before the first line of code.

One. / The core has no database and no network. / It is plain logic, so it is easy to test.

Two. / If the engine cannot run an element, / it refuses the process when you deploy it. / Not later, at three in the morning.

Three. / It must be fast. / The target is four thousand commands per second at peak, / on a single PostgreSQL server.

### The AI part (1:30)

> **On screen:** a plan file, then a review file, scrolling slowly.

I don't just ask an AI to "write an engine".

I write a design. / Then a plan, task by task. / One AI agent writes the code and the tests. / Another one reviews it. / I decide when they disagree.

Sometimes the AI is impressive. / Sometimes it is confidently wrong. / I will show you both.

### What comes next (2:05)

> **On screen:** the list of episodes.

Each video covers one piece: / a short demo first, / then the code behind it, / then what the AI got right and wrong.

The next video is the demo: / draw a process, deploy it, and watch it run.

If you build software on .NET, / or you want to see what AI can really do on a serious project, / subscribe.

## Description

Lanewright is an open-source BPMN engine for .NET, built in the open with AI.

In this video: what the project is, the three rules behind its design, and how AI agents are used to write and review the code.

Site: https://lanewrighthq.github.io/
Articles: https://medium.com/lanewrighthq
Source: https://github.com/lanewrighthq

## Notes for recording

- "BPMN" is said as four letters: B, P, M, N.
- "Lanewright" is LAYN-ryt.
- "Apache" is uh-PATCH-ee.
- Say "four thousand", not "four K".
- The speed figure is a target. Do not say it has been reached until episode 8 shows the numbers.
