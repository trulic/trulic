Trulic (Truth + Logic) is a domain-specific specification language for the business-rule core of an application. It expresses validity, allowed transitions, and decisions as executable, verifiable logic. Verification blocks prevent business-logic drift, and source generates documentation. Trulic is not a general-purpose programming language.

- The repository includes a VS Code syntax-highlighting extension in `vscode-extension/`; keep it up to date with language and grammar changes
- When you add or extend a language construct that's user-visible (a new AST field, declaration kind, or modifier — e.g. `module.IsExtern`), add it to `DocSystem` (`src/Trulic.Compiler/Docs/`): a record field, filled by `DocSystemBuilder`, and rendered by the Markdown emitter. `docs.json` is the model serialized, so it carries the field with no further change. Then bump `DocSystem.ArtifactVersion`, regenerate `docs/spec/doc-artifact.schema.json` with `UPDATE_GOLDENS=1` (`DocSchemaTests` fails while it differs), and add an entry to `docs/spec/doc-artifact.CHANGELOG.md`. No emitter reads the AST. Otherwise the construct ships invisible to anyone reading the generated docs.
- Keep descriptions concise. **Writing for people** sets the rules for text a person reads.
- Use comments only for facts the code cannot express, such as a non-obvious constraint or the reason for a decline. Keep them to one or two sentences; remove comments that restate the code.
- Keep revision history, rejected alternatives, and review narratives out of code comments and routine documentation.
- Cite the test that re-takes a measurement instead of restating its result. See `CitationIntegrityTests.Citation_LimitIsRecordedNotHidden` and `docs/testing/unfalsifiable-surface-taxonomy.md`.
- State a design rule in one place and cite it elsewhere with a `<see cref="..."/>`, probe id, or named test. Prefer `cref` when a project reference permits it; plain-text references cannot provide the same build check.
- Know what citation gates cover: `GenerateDocumentationFile` checks `cref`; `CitationIntegrityTests` checks test-type references outside links to another repository and probe references in tracked files, but discovers targets from the filesystem. `ProseSeverityClaimTests` checks a restricted set of diagnostic-severity claims and inventories code mentions and excluded corpora. Read those tests before relying on their coverage; they do not validate arbitrary prose or paraphrases.
- Do not create examples for everything, prefer fewer examples with better descriptions
- In PRs and ADRs, briefly explain trade-offs or rejected alternatives when they clarify the chosen design or a constraint.
- When correcting a design statement, update every surface that restates the claim in the same commit, including ADRs, `CONTEXT.md`, and `docs/language-reference.md`. Inspect summaries as well as mechanism descriptions: phrase searches miss paraphrases. Prefer citations to duplicated claims.
- Complete examples must compile and behave as described. Clearly mark partial or intentionally failing examples. Allow simplified domain assumptions; do not require real-world completeness.
- Complete the requested behavior, including necessary adjacent work, in the same PR. Apply the defect-handling rule under **Testing guidelines** to other findings.
- Use Trulic for pure toolchain decisions, with thin C# adapters; keep scanning loops in C#. Before adding or changing a dogfooded module, read [Dogfooding](docs/agents/compiler.md#dogfooding).

## Trulic is early

Trulic is in early development. **Breaking changes are allowed and expected.** Prefer a better model over compatibility.

- **Argue from the design, not from compatibility.** "That would be a breaking change" is not a reason to prefer a worse shape. Say what the right shape is, then state the cost of moving to it as a separate number.
- **An ADR is a record, not a lock.** `docs/adr/` says what was chosen and why at the time it was chosen. When a better solution is viable, reopen the decision: name the ADR you contradict, say what changed, and supersede it in the same PR that changes the behaviour (see `docs/agents/domain.md`). The same holds for anything else already written down in `CONTEXT.md`, the spec, or a prior PR.

## Writing for people

Trulic is technical, and a reviewer reads many changes in a day. Write each text for a person so that the reader can act after one screen. This applies to a PR title and body, a commit message, an issue, a review comment, and a report.

- **Start with what a Trulic author sees.** Give the behaviour first: the module that now compiles, the diagnostic that changed, the CLI output. Then give only as much of the mechanism as the reviewer needs. A title names the effect in plain words, not the internal mechanism.
- **Use the words of `CONTEXT.md`.** Do not make up a term in a PR or an issue. At its first use, link a `CONTEXT.md` term that a reader outside the compiler may not know. Words from a skill or a run (census, sub-cube, drift check) stay in the records of that run. The `Reviewed locally` line that ship-plan writes is the exception.
- **The diff tells how.** Tell what changed and why. Add what the diff cannot show: a decision and the alternative you rejected, a behaviour that changes on purpose, a thing you left out. Delete a sentence that restates a hunk, for example a list of the sites that the change touches.
- **Proof stays where it is checked.** Suite counts, run logs and lists of passed cases stay in the validation record. CI runs them again. For a regression fix, the PR names the test that proves the fix and says that the test failed before the fix. For another edit, the PR names the check that fits it (see **Testing guidelines**). Each PR names each check that CI does not run.
- **Budgets.** Problem: one paragraph and its example. Solution: one paragraph or a maximum of eight bullets, and its example. Each later section: a maximum of five lines. An issue: one screen and its reproduction. A review finding: one sentence for the claim, one for the evidence, and one for the fix. The [review guide](docs/agents/review.md) says what the evidence holds.
- **Test each sentence.** If a reader who has the diff and the linked issue learns nothing from the sentence, delete it.
- Leave out a section that has nothing to say. Do not write "none" or "N/A". The one exception is the "Nothing known" line under **Pull requests**.
- Use the STE100 rules under **Pull requests** for all of these texts.

## Pull requests

Request GitHub Copilot review at least once for every PR, on a validated head before merge. This is standing authorization for that review request. Wait for the review and resolve its findings; a local agent review does not replace it. If Copilot is unavailable, report the blocker instead of silently skipping it.

Write the body of a pull request in ASD-STE100 Simplified Technical English. Give the **Problem** first and the **Solution** second. `.github/PULL_REQUEST_TEMPLATE.md` has the two sections in that order. Keep each section within the budgets in **Writing for people**. When the change moves structure, start the Solution with a sketch before the prose: a call tree, a file tree, or a diff of one. Use the smallest view that shows the change.

These STE100 rules change the most text:

- Use the active voice. Write "the binder rejects the alias", not "the alias is rejected".
- Write one instruction in one sentence. Keep an instruction to 20 words or fewer, and a description to 25 words or fewer.
- Use the present tense for behaviour. Use the past tense only for the history of the change.
- Use one word for one meaning. Do not move to a synonym for a word you already used.
- Do not use an `-ing` word as a verb. Write "the rule fails", not "the rule is failing".
- Do not build a noun cluster of more than three words. Write "the gate for the crash dump", not "the crash dump judgement gate".
- Keep the articles. Do not delete "a" or "the" to make a sentence short.

When a Trulic module demonstrates the behavior change, show it before and after in **Problem** and **Solution**. Include the relevant `verify` block or diagnostic. Otherwise, use a relevant command, output, configuration, or concise explanation.

STE100 applies to the whole body. It applies to the narration a code comment must not hold, to the alternatives you rejected, and to the statement of which claims CI re-checks and which you verified once by hand.

In **Test plan**, name what the checks would miss: the behavior or failure that no test, gate, or review covers. Write "Nothing known" only after you looked.

## Code review

Before you review a change, read the [review guide](docs/agents/review.md). It ranks failures, sets the evidence for a finding, and lists what to skip.

## Agent skills

### Issue tracker

GitHub Issues on `trulic/trulic`, via the `gh` CLI. Every issue also carries a GitHub issue type (`Bug`, `Feature`, `Task`, `Decision`, `Umbrella`). See `docs/agents/issue-tracker.md`.

### Triage labels

The five canonical triage roles, with `needs-info` mapped to this repo's `needs-detail`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: `CONTEXT.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.

## Compiler

Read the [compiler implementation guide](docs/agents/compiler.md) before changing language constructs, compiler architecture, or dogfooded modules. It lists project responsibilities and target-framework constraints.

## Expression binder (single owner of scope/typing/traversal)

Use the shared binder for expression scope, typing, resolution, and traversal; downstream consumers must not re-derive them. Before changing these semantics or their consumers, read the [binder rules](docs/agents/compiler.md#expression-binder-single-owner-of-scopetypingtraversal).

## Parser

Before changing parsing or parser diagnostics, read the [parser guide](docs/agents/compiler.md#parser).

## Testing guidelines

Before adding tests or changing a test harness, read the relevant sections of the [testing guide](docs/agents/testing.md).

- **Ask whether the surface can go red.** For each test, harness, gate, audit, or verification claim, identify the defect that would make it fail. Record new instances of ineffective verification in an existing home in `docs/testing/unfalsifiable-surface-taxonomy.md`.
- Behavior changes need happy-path and error-path test coverage. For other edits, run checks appropriate to the affected surface.
- **A regression test must be demonstrated red.** Run the new test against unfixed code before the fix lands. If it passes, find a deterministic observable that exposes the defect.
- A CI failure reported for a **superseded head** is checked against the current head's run before any diagnosis — pull logs only if it reproduces there
- When code maps an N-state model to an M-state vocabulary (state → outcome, severity → exit code, AST kind → emit form, etc.), assert the full mapping — every input state to its expected output **and** exact counts. Existence assertions like `Assert.Contains("Failed", outcomes)` pass even when an extra state is mis-mapped into the same bucket; prefer `Assert.Equal(N, count_of_X)` or `byOutcome[X] == N`. Also assert cross-element consistency where the format has redundancy (e.g. TRX's per-test `outcome=` must agree with `ResultSummary/Counters`). See `Trx_Summary_Counters_Match_Per_Test_Outcomes` for the pattern.
- Pin the **whole output**, not only a substring or non-emptiness. Read [Output validation](docs/agents/testing.md#output-validation) before changing an output surface.
- **State the property. Keep a golden only where the property cannot be stated.** Follow the [golden-size and regeneration rules](docs/agents/testing.md#output-validation).
- When a component's contract is concurrency or lifecycle (schedulers, pools, cancel/dispose semantics), design a test seam up front: depend on an interface so a gated fake can hold operations mid-flight, then assert cancel-on-edit, dispose-drains, and no-stall deterministically. See `IIncrementalDriver` + `VerificationSchedulerConcurrencyTests`. Without the seam these contracts are untestable and the bugs surface only in review.
- Every shipped surface needs a CI job that builds and runs its tests — including the VS Code extension (`extension.yml`: type-check, unit tests, bundle) and benchmarks (the `--smoke` gate in `dotnet-tests.yml`). A surface CI never exercises is invisible to both tests and reviews.
- **Delete the printer, keep the assertion.** When a measurement harness or review table establishes behavior worth protecting, convert it into committed probes, matrix cells, or E2E assertions. Derive multi-axis grids from their axes, default to clean, and link each non-clean cell to an issue; see `AliasVisibilityGridTests` and the [rule-baseline exception](docs/agents/testing.md#test-matrices). Apply the investigation-evidence rule below to one-off checks.
- Read [Test matrices](docs/agents/testing.md#test-matrices) before changing a derived grid or its baseline.
- **A discriminator a fix turns on becomes a grid dimension in the same round.** Cross each new node-kind, resolution-route, or scope distinction with existing axes. Prefer eliminating the distinction through shared semantic ownership where possible. If the full cross is too large or inexpressible, name the covered sub-cube and log omitted cells beside the axis; never truncate silently.
- **Derive one side of a comparison, not both.** Expected and actual values must have independent sources. Reflection filtered by a hand-written expected list does not establish completeness. Demonstrate that the comparison detects drift; see `docs/testing/unfalsifiable-surface-taxonomy.md`.
- **Bound the population the axis is derived over, and do not let the gate define it.** Scan the population independently and allow-list supported forms so unfamiliar members fail instead of disappearing. Derive the denominator independently of the gate's selected inputs; a file list cannot certify its own completeness.
- **A fixture that cannot express the state is an axis that cannot fail.** Ensure fixtures and assertions distinguish the relevant states, independent changes, and exact failure reasons. Widen the observable before adding cases that share its blind spot.
- **Fix what the change breaks; file what `main` already has.** Fix each defect that the change introduces, and each defect that the requested behavior needs, in the PR. Run the trigger on the base too. A defect that the base shows on the same input, and that the request does not cover, is pre-existing. Do not fix it in the PR unless the user brings it into scope. File it as an issue, and state its link to the change. A filed defect needs reproducible evidence: a committed `probes/` entry, or a reproducing test posted on the issue with the source tree SHA. Assign a GitHub issue type as specified in `docs/agents/issue-tracker.md`; labels describe orthogonal properties, not the issue kind.
- **Fix the mechanism, not the instance.** Find the decision that caused the defect and fix it at its owner. Audit other consumers of that decision. A consumer that the change does not reach, with the same defect on the base, holds a pre-existing defect.
- **Derive a defect sweep from the cause, not from the code around it.** Start with the wrong assumption and inspect every consumer that relies on it.
- **Enforce a rule on the whole thing it governs, not on a smaller window.** Check complete files and individual members where the rule applies; diff-only checks and aggregate existence assertions can hide drift.
- **Preserve investigation evidence.** Turn findings that establish behavior or regressions worth protecting into tests or probes that CI runs. One-off investigations may end with recorded evidence and limitations; distinguish those checks from CI assertions in the PR, ADR, or investigation report. Follow the [artifact-routing rules](docs/agents/testing.md#probes-and-diagnostics) for permanent coverage.
- Preserve review probes under the [probe-capture rules](docs/agents/testing.md#probes-and-diagnostics).
- Flag complete module snippets with **`emit`** to compile generated code and run their rows; unflagged snippets stop at analysis. Use **`no-verify`** only under the opt-out policy in [ADR-0017](docs/adr/0017-spec-honesty-cuts-and-rejections.md).

## Running tests and benchmarks

- Requires .NET 10 SDK (`dotnet --version` should show 10.x); if `dotnet` is not on PATH, use the full path (e.g., `/root/.dotnet/dotnet`)
- Prefer per-project test runs. `dotnet test src/Trulic.sln` runs sibling hosts concurrently and can exhaust container memory. See `CONTRIBUTING.md` § "Running Tests".
- **Check the test process exit code and confirm that the expected tests executed.** A `Passed!` summary can accompany an aborted run, and a filter matching no tests can exit successfully. Capture the test process status before another command or pipeline overwrites it.
- Read [Running tests and benchmarks](docs/agents/testing.md#running-tests-and-benchmarks) for project commands, verification-suite memory settings, and benchmark setup.

## Build configuration & analyzers

Before changing package references, analyzer settings, diagnostic codes, or ADR numbering, read [Build configuration & analyzers](docs/agents/compiler.md#build-configuration--analyzers).
