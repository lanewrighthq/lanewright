# Task 4 review (r0): process model, `ext` moddle contract, BPMN parser

Base `23493bd` → Head `fd577a9`. Diff read once in two passes (lines 1–900 and 900–1744). No changed file was read separately.

### Spec Compliance

- ❌ Issues found (one):
  - **Misunderstood / lost information: `default` on anything other than an exclusive gateway is dropped silently.** `src/Engine.Core/Parsing/ProcessReader.cs:673-674` reads `default` only in `ReadExclusiveGateway`. bpmn-js lets you set `default="…"` on a task, a sub-process or a parallel gateway. The parser drops the attribute and returns `Success`. That breaks the Global Constraint "Desteklenmeyen eleman deploy'da hata listesiyle reddedilir; sessiz kabul yok". It also changes behavior: under R9 the default flow out of a user task would then be taken unconditionally, alongside any conditional flows. The implementer's report (Concern 1) defers this to Task 5's `InvalidDefaultFlow`. Task 5 can't catch it, though: the validator works on the `ProcessDefinition`, and the attribute is no longer in it, so only the parser can report it. See Important #2.
- ⚠️ Cannot verify from diff:
  - The report adds two new error codes, `MissingId` and `InvalidAttribute` (`src/Engine.Core/Parsing/ParseResult.cs:398,404`), that Task 5's code table does not list. The controller should add them to the Task 5 table, or rule on them.
  - `modeler/ext-moddle.json` matches Step 1 in shape: uri, prefix, `tagAlias`, the two `extends` types, every property `isAttr`, and `Integer` for `retries`. Nobody has loaded it into bpmn-moddle (report Concern 4). Check it when the modeler arrives.
  - The fixture is copied to the test output by an existing `tests/Engine.Core.Tests/Engine.Core.Tests.csproj:25` glob (`Fixtures/**`, `PreserveNewest`), which this diff does not touch. Checked: OK.
- Everything else in the brief is present and matches the signatures:
  - Model shapes and R5 `init` properties (`src/Engine.Core/Model/FlowNodes.cs:123-193`).
  - `NoneStartEventId` is `string?` (R6, `ProcessDefinition.cs:246`).
  - `TimerStartEvents`, `BoundariesOf`, `NodesInScope(null)` (`ProcessDefinition.cs:249-258`).
  - `ParseResult`/`ParseError` (`ParseResult.cs:383-389`) and `BpmnParser(IExpressionCompiler).Parse` (`BpmnParser.cs:306-345`).
  - `BpmnXml.Wrap` (`tests/.../Harness/BpmnXml.cs:1083`) and `Fixtures.Read` (R8, `Harness/Fixtures.cs:1108`).
  - The bpmn-js-shaped fixture: `bpmn:` prefix, `bpmndi` shapes and edges, `laneSet`, `isExecutable="false"`, `xmlns:ext`, and a collaboration.
  - The brief's six tests, by name.
  - Mapping rules:
    - `ext:*` attributes are read and trimmed (`ValueReader.cs:807-811`), as are conditions (`:866`) and timer text (`:893`), satisfying R24.
    - `${…}` around a condition is unwrapped through `ValueTemplate` (`:869`); `xsi:type` is ignored.
    - `cancelActivity` defaults to true (`ProcessReader.cs:683`).
    - Process selection follows the rules (`BpmnParser.cs:333-342`).
    - Only `process` is read at `definitions` level (R7, `BpmnParser.cs:356-359`).
    - The ignore list matches; other BPMN-namespace elements give `UnsupportedElement`, and foreign namespaces are ignored (`ProcessReader.cs:472,484-527`).
    - R6 start-event rules are applied per scope (`ProcessReader.cs:594-632`).

### Named risk checks

1. **XML security (XXE / entity expansion).** Checked: `BpmnParser.cs:350` uses `DtdProcessing.Prohibit` with `XmlResolver = null` and loads through `XmlReader`, never `XDocument.Parse`. Probes: an external-entity DOCTYPE, a bare DOCTYPE (both in the existing tests) and a billion-laughs internal-entity DOCTYPE (my probe) all give a single `InvalidXml`. **Pass.** The same probing found a different untrusted-input DoS: cost grows quadratically with nesting depth (Important #1).
2. **Namespace matching by URI.** Checked:
   - Every element test goes through `BpmnNamespaces.Model + name` or `IsModelElement` (`ProcessReader.cs:457`, `BpmnParser.cs:357-358`, `ValueReader.cs:908`).
   - `ext:` attributes are read through `BpmnNamespaces.Extension + name` (`ValueReader.cs:809`).
   - BPMN's own attributes (`id`, `sourceRef`, `cancelActivity`, `isExecutable`) are read as unqualified attributes, which is correct XML.
   - Probes:
     - `foo:` as the BPMN prefix with `q:` as the ext prefix parses, and `q:type` is used.
     - `ext:` bound to a different URI gives `MissingHandlerType`.
     - `bpmn:` bound to a non-BPMN URI gives `NoProcess`.
   - The tests use the default namespace (`BpmnXml.Definitions`) and the fixture uses `bpmn:`.

   **Pass.**
3. **Shared-use safety.** Checked:
   - `Nodes` and `Flows` are `FrozenDictionary` (`ProcessDefinition.cs:225-226`).
   - Scope and boundary groups are `FrozenDictionary` with collection-expression values (`:260-262`).
   - `Incoming`/`Outgoing` are built with collection expressions (`ProcessReader.cs:776`).
   - Probe runtime types: `LengthBucketsFrozenDictionary`, and `<>z__ReadOnlyList` for `NodesInScope`, `BoundariesOf`, `Outgoing`, `Incoming` and `TimerStartEvents`. None of them is a `List<T>`/`T[]`/`Dictionary`. Casting to `IList`/`IDictionary` and mutating throws `NotSupportedException` in all three cases tried.
   - No lazy state: every lookup is built in the constructor. `grep 'Lazy<|??='` over `src/` is empty, so the `ValueTemplate`/`TimerSpec`/compiled expressions held by the model also have no lazy caches.

   **Pass.**
4. **Robustness, no crashes on malformed but well-formed XML.** Checked by probe:
   - An empty `process id`, plus `startEvent`, `sequenceFlow`, `boundaryEvent` and `subProcess` with no ids → six `MissingId`, no throw.
   - An empty `<timeCycle/>` gives `InvalidTimer` (and `<timeDuration/>` in the existing tests).
   - Unknown attributes, and `isExecutable="maybe"`, are ignored.
   - A sub-process whose start has no id → `MissingId`.
   - A 400-digit number in a condition, and 100,000 nested parentheses on a 256 KB stack → `InvalidExpression`.
   - A duplicate id on an unsupported element → `UnsupportedElement`.
   - `encoding="UTF-16"` or a bogus encoding in the declaration of string input → accepted.
   - No `NullReferenceException` or other exception escaped. `ToFrozenDictionary` duplicate-key crashes are prevented by `ClaimId`'s shared id set (`ProcessReader.cs:760`).

   **Pass for crash-freedom.** The CPU cost of deep nesting is Important #1.

### Strengths

- The error-collecting design is clean: one `_errors` list, a `ProcessReader` per call, and no throwing for bad content. Task 5 can plug into `ProcessReader.Read` as the report describes, and the parser has no per-call state (`BpmnParser.cs:344`).
- Rejecting unsupported *children* (`CheckChildren`, `ProcessReader.cs:573-592`) is the right call. It stops a message/signal start, a multi-instance task or an error end from passing as its plain counterpart, which is exactly the "no silent acceptance" rule. The tests check it is reported once per element (`BpmnParserErrorTests.cs:1219-1227`).
- Sub-processes are read through a queue, not recursion (`ProcessReader.cs:437,447-450`), and a 5,000-level test on a 256 KB stack proves it.
- `ValueTemplate.Expression` is reused for `${…}` conditions instead of duplicating the placeholder detection and the R26 position shift (`ValueTemplate.cs:79`, `ValueReader.cs:869`). The public API is unchanged.
- The tests are behavior-level against the real compiler, cover every mapping rule, R6, R7 and R24, and pin the `Incoming`/`Outgoing` XML order with an adversarial ordering (`BpmnParserTests.cs:1686-1705`).
- `ProcessDefinition` is genuinely immutable and precomputes every lookup, which is right for a cached, concurrently read object at ~4000 commands/s.

### Issues

#### Critical (Must Fix)

None.

#### Important (Should Fix)

1. **Parse time grows quadratically with element nesting depth, even inside ignored content.**
   - **Where:** `src/Engine.Core/Parsing/BpmnParser.cs:348-354`.
   - **Evidence:** I measured `XDocument.Load` (same reader settings) and `Parse` on nesting placed inside `<extensionElements>`, where the parser never looks:

     | Depth | Input size | `XDocument.Load` | `Parse` |
     |---|---|---|---|
     | 5,000 | 53 KB | 91 ms | 102 ms |
     | 10,000 | 107 KB | 375 ms | 364 ms |
     | 20,000 | 215 KB | 1.47 s | 1.51 s |
     | 40,000 | 429 KB | 6.3 s | 6.1 s |

     At 200,000 levels (~2.2 MB) the probe was still running after 20 s. The same happened with the nesting inside `<timeDuration>`.
   - **Why it matters:** deployed XML is untrusted user input. A sub-megabyte upload ties up a core for seconds to minutes. A typical API body limit (1–4 MB) does not prevent it. The report's "the upload limit belongs to the API" (Concern 5) covers document size, not this super-linear cost. The cost comes from building the XML tree, so it sits in this task's loading code.
   - **How to fix:** before or while building the tree, reject documents deeper than a fixed limit with `InvalidXml` (or a dedicated code).
     - One way is a first pass that reads with `XmlReader` and checks `reader.Depth > MaxDepth` (for example 1,000). Another is to load with a wrapping reader that checks `Depth` on each `Read()`.
     - Legitimate bpmn-js output nests about 2 levels per sub-process plus a few for DI, so a limit in the hundreds is generous.
     - `Deeply_nested_subprocesses_do_not_overflow_the_stack` (`BpmnParserErrorTests.cs:1330-1350`) then becomes "too-deep document is rejected with an error". Keep the queue-based reader anyway, and add a test that a document deeper than the limit fails quickly.
2. **`default` outside an exclusive gateway is dropped without a report.**
   - **Where:** `src/Engine.Core/Parsing/ProcessReader.cs:673-674`, and `ReadNode` for the other node kinds.
   - **Why it matters:** see the Spec Compliance item above. It is a silent acceptance, and execution under R9 then means something different from what the modeler drew. Task 5 cannot detect it from the model.
   - **How to fix:** in this task, report a non-blank `default` on anything other than `exclusiveGateway` as `UnsupportedElement`, or as `InvalidDefaultFlow` if the controller prefers Task 5's code. Add a test such as `<userTask id="x" default="f"/>` → error on `x`.

#### Minor (Nice to Have)

1. **Child elements inside text values are merged silently.** `ValueReader.cs:866,893` use `XElement.Value`, which joins the text of every descendant. `<conditionExpression>a<x/> == 1</conditionExpression>` parses as `a == 1` with no error (probe: `OK`). Treat element children of `conditionExpression`/`time*` as `InvalidExpression`/`InvalidTimer`, or read only direct text nodes.
2. **Ids are not trimmed, but `ext:` values are.** `NonBlank` (`ProcessReader.cs:464-468`) keeps surrounding whitespace in `id`/`sourceRef`/`targetRef`/`attachedToRef`/`default`. So `id=" s"` and `sourceRef="s"` will later look dangling with a confusing message. Either trim them consistently or reject whitespace in ids as `MissingId`/`InvalidAttribute`. xsd:ID allows none.
3. **Error positions are relative to the trimmed value, not the raw attribute or text.** R26 lets deploy errors show the position next to the *raw* attribute. With R24 trimming, `ext:assignee="  ${a $ b}"` reports position 4 (`ValueReader.cs:809,822`, `:918-923`), which is 2 too low for the raw value. Either add the trimmed leading-whitespace length back, or say in the message that the position is in the trimmed text. `A_condition_error_gives_the_position_in_the_trimmed_text` pins the current behavior, so this is a ruling question.
4. **`MissingId` errors carry `ElementId = null` with no location** (`ProcessReader.cs:756`). Six of them (probe) are indistinguishable. Putting the enclosing container's id into `ElementId` would make them actionable, as is already done for `UnsupportedElement`.

### Assessment

**Task quality:** Needs fixes

**Reasoning:** The model, the moddle contract and the mapping rules are correct, and all four named risks (XXE, URI-based namespaces, immutable shared definition, crash-free bad input) check out. However, any small upload can make parsing take time quadratic in its nesting depth, and a `default` attribute outside an exclusive gateway is accepted silently in a way Task 5 cannot detect. Both need a fix in this task.

## Re-review 1 (fd577a9..abdbfc2)

The fix diff `review-t4-r1.diff` was read once in two passes (lines 1–600 and 600–894). Probes ran against the head build: `Engine.Core.dll` was built at 01:01, after the `abdbfc2` commit at 00:51, from a scratch console project outside the repo. Nothing in the checkout was modified.

### Finding Verdicts

- **Important #1: quadratic parse time in nesting depth** — ADDRESSED.
  - `BpmnParser.MaxElementDepth = 256` (`src/Engine.Core/Parsing/BpmnParser.cs:29`).
  - A separate streaming pass, `IsTooDeep` (`BpmnParser.cs:85-98`), returns `InvalidXml` (`:43-50`) before `XDocument.Load`. It uses the same reader settings: DTD prohibited, no resolver (`:73-82`).
  - The off-by-one is right: the reader gives the root depth 0, so `Depth >= 256` rejects depth 257 and accepts 256.
  - Tests: at the limit (`BpmnParserErrorTests.cs:777-784`), one deeper (`:786-793`), and 200,000 levels on a 256 KB stack within 1 s (`:795-807`). Sub-processes to the limit are covered at `:809-835`.
  - My probes:
    - 200,000 prefixed levels (2.1 MB) are rejected in 11 ms. Before the fix they had not finished after 20 s.
    - 200,000 levels that each redeclare `xmlns:o` (5.3 MB) are rejected in under 1 ms.
    - 200,000 flat siblings parse in 106 ms, so wide documents stay linear.
- **Important #2 / spec ❌: `default` dropped outside an exclusive gateway** — ADDRESSED.
  - `CheckDefaultFlow` runs for every BPMN-namespace element of a process or sub-process scope (`ProcessReader.cs:196, 339-356`). A non-blank `default` on anything but `exclusiveGateway` is `InvalidDefaultFlow` (new code, `ParseResult.cs:131`).
  - Tests cover userTask, parallelGateway, subProcess, serviceTask, a task nested in a sub-process, and an unsupported inclusiveGateway (`BpmnParserErrorTests.cs:684-692`). An empty `default` counts as absent (`BpmnParserTests.cs:877-883`).
  - Probe: `default` on a `startEvent` → `InvalidDefaultFlow`. A foreign-namespace element carrying `default` is still ignored, as R7 requires.
- **Minor 1: child elements merged into condition and timer text** — ADDRESSED.
  - `condition.HasElements` → `InvalidExpression` (`ValueReader.cs:493-497`); `value.HasElements` → `InvalidTimer` (`:525-529`).
  - Comments and CDATA still work (`BpmnParserTests.cs:864-875`). Tests are at `BpmnParserErrorTests.cs:694-720`.
- **Minor 2: ids and references not trimmed or validated** — ADDRESSED.
  - `RejectWhitespace` (`ProcessReader.cs:395-401`) is applied to `id` (`:371`), `sourceRef`/`targetRef` (`:324-325`), `attachedToRef` (`:301`) and `default` (`:347`). Values are used untrimmed (`ValueOf`, `:177-182`).
  - One error per bad value is asserted with `Assert.Single` (`BpmnParserErrorTests.cs:722-743`). The process id is covered at `:745-753`.
- **Minor 3: error positions relative to the trimmed text** — ADDRESSED.
  - `ReportSyntaxError` adds back the trimmed leading-whitespace length (`ValueReader.cs:566-576`). It is called with the raw attribute (`:469-470`), the condition text (`:507`) and the timer text (`:542`).
  - The tests were renamed and extended (`BpmnParserErrorTests.cs:617-663`).
  - Probe: the condition `"\r\n  a $ b"` reports position 5, which is right after XML line-end normalization (`\r\n` → `\n`). The report documents that normalization.
- **Minor 4: `MissingId` without location** — ADDRESSED.
  - `ReportMissingId` (`ProcessReader.cs:404-417`) sets `ElementId` to the enclosing `process`/`subProcess` id and names the element kind, for example `sequenceFlow without id in subProcess 'sp'`.
  - Tests are at `BpmnParserErrorTests.cs:755-774`, and the three updated rows at `:599-601`.

The fix report names the covering tests and shows RED (37 failing of 133) and GREEN (133/133) for the parsing tests, a 533/533 full run, a clean `-warnaserror` build and a clean format check.

### New Breakage in the Fix Diff

No Critical or Important breakage.

- Minor: the test name `An_element_below_the_depth_limit_is_rejected` (`BpmnParserErrorTests.cs:787`) says "below" when it means one level deeper than the limit. A name like `An_element_past_the_depth_limit_is_rejected` would read correctly.
- Minor: `A_very_deep_document_is_rejected_quickly_and_without_a_stack_overflow` (`:805`) asserts a 1 s wall-clock bound. The report says it takes 44 ms, so there is about 20x headroom, but it could still flake on a loaded CI agent. A bound of 5 s would still catch the quadratic regression, which took more than 20 s.
- Note: well-formed documents are now read twice (`BpmnParser.cs:43,52`). The cost is linear and only on the deploy path, which is acceptable.

### Out-of-Scope Observations

None.

### Verdict

**Spec compliance:** ✅ Spec compliant. The earlier ❌ (`default` dropped) is fixed.

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Task quality:** Approved.
