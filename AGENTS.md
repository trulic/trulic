Trulic (Truth + Logic) is a domain-specific specification language for the business-rule core of an application. It expresses validity, allowed transitions, and decisions as executable, verifiable logic. Verification blocks prevent business-logic drift, and source generates documentation. Trulic is not a general-purpose programming language.

- The repository includes a VS Code syntax-highlighting extension in `vscode-extension/`; keep it up to date with language and grammar changes
- When you add or extend a language construct that's user-visible (a new field, declaration kind, or modifier — e.g. `module.IsExtern`), add it to `DocSystem` (`src/Trulic.Compiler/Docs/`): a record field, filled by `DocSystemBuilder`, and rendered by the Markdown emitter. `docs.json` is the model serialized, so it carries the field with no further change. Then bump `DocSystem.ArtifactVersion`, regenerate `docs/spec/doc-artifact.schema.json` with `UPDATE_GOLDENS=1` (`DocSchemaTests` fails while it differs), and add an entry to `docs/spec/doc-artifact.CHANGELOG.md`. The doc emitters read only the `DocSystem` model. Otherwise the construct ships invisible to anyone reading the generated docs.
- Keep descriptions concise. **Writing for people** sets the rules for text a person reads.
- Use comments only for facts the code cannot express, such as a non-obvious constraint or the reason for a decline. Keep them to one or two sentences; remove comments that restate the code.
- Keep revision history, rejected alternatives, and review narratives out of code comments and routine documentation.
- State a design rule in one place and cite it elsewhere with a `<see cref="..."/>` or a probe id. The build checks a `cref`; nothing checks a test name in prose, so keep those rare and do not add a gate to check them.
- Do not create examples for everything, prefer fewer examples with better descriptions
- In PRs, briefly explain trade-offs or rejected alternatives when they clarify the chosen design or a constraint. **Decision records** says what an ADR holds.
- When correcting a design statement, update every surface that restates the claim in the same commit, including ADRs, `CONTEXT.md`, and `docs/language-reference.md`. Inspect summaries as well as mechanism descriptions: phrase searches miss paraphrases. Prefer citations to duplicated claims.
- Complete examples must compile and behave as described. Clearly mark partial or intentionally failing examples. Allow simplified domain assumptions; do not require real-world completeness.
- Complete the requested behavior, including necessary adjacent work, in the same PR. Apply the defect-handling rule under **Testing guidelines** to other findings.
- Use Trulic for pure toolchain decisions, with thin C# adapters; keep scanning loops in C#. Before adding or changing a dogfooded module, read [Dogfooding](docs/agents/compiler.md#dogfooding).

## Trulic is early

Trulic is in early development. **Breaking changes are allowed and expected.** Prefer a better model over compatibility.

- **Argue from the design, not from compatibility.** "That would be a breaking change" is not a reason to prefer a worse shape. Say what the right shape is, then state the cost of moving to it as a separate number.
- **An ADR is a record, not a lock.** `docs/adr/` says what was chosen and why at the time it was chosen. It records the why, not the how: leave class names, test names, and file layout to the code. When a better solution is viable, reopen the decision: name the ADR you contradict, say which of its constraints changed or what it missed, and supersede it in the same PR that changes the behaviour. The same holds for anything else already written down in `CONTEXT.md`, the spec, or a prior PR.

## Decision records

The code shows what Trulic does, not why. A `verify` block or a diagnostic pins an invariant. An ADR keeps the reason for it, so that a later change does not undo a decision by accident.

- Keep one current decision in each accepted record. Link to the reference for syntax and supported behavior.
- Keep proposals and agreed decisions on the issue until implementation. Add the ADR in the PR that implements the decision.
- Fold amendments into the decision. Keep revision history in Git.
- Use `status: accepted` or `status: superseded` and the original decision date. Link a superseded record to its replacement.
- Keep the record number and path stable. Add the record to the [index](docs/adr/README.md).

- **Write an ADR when you choose between viable designs** for a language construct, a public contract, or a constraint that later changes must respect, whether the user or you made the choice. When you made it, name the assumption it rests on. Put a smaller trade-off in the PR body.
- **Give the reasoning that the code cannot hold.** Say what prompted the decision (an issue, a defect, a measurement), the constraints, the decision, the alternatives you rejected and why, and the consequences and risks.
- **Name the constraints that the decision depends on**, so that a later reader can check whether they still hold. When one no longer holds, reopen the decision as **An ADR is a record, not a lock** says.
- **Find the ADR before you remove a pattern that looks unnecessary**, such as an indirection, a refusal, or a restriction. Its reason may still hold.

## Writing for people

Use the [reader language guide](docs/agents/reader-language.md) for verification results and their limits.

Trulic is technical, and a reviewer reads many changes in a day. Write each text for a person so that the reader can act after one screen. This applies to a PR title and body, a commit message, an issue, a review comment, and a report.

- **Start with what a Trulic author sees.** Give the behaviour first: the module that now compiles, the diagnostic that changed, the CLI output. Then give only as much of the mechanism as the reviewer needs. A title names the effect in plain words, not the internal mechanism.
- **Use the words of `CONTEXT.md`.** Do not make up a term in a PR or an issue. At its first use, link a `CONTEXT.md` term that a reader outside the compiler may not know. Words from a skill or a run (census, sub-cube, drift check) stay in the records of that run. The `Reviewed locally` line that ship-plan writes is the exception.
- **The diff tells how.** Tell what changed and why. Add what the diff cannot show: a decision and the alternative you rejected, a behaviour that changes on purpose, a thing you left out. Delete a sentence that restates a hunk, for example a list of the sites that the change touches.
- **Proof stays where it is checked.** Suite counts, run logs and lists of passed cases stay in the validation record. CI runs them again. For a regression fix, the PR names the test that proves the fix and says that the test failed before the fix. For another edit, the PR names the check that fits it (see **Testing guidelines**). Each PR names each check that CI does not run.
- **Budgets.** Problem: one paragraph and its example. Solution: one paragraph or a short list, and its example. Each later section: only what the reader needs to act. An issue: one screen and its reproduction. A review finding: one sentence for the claim, one for the evidence, and one for the fix. The [review guide](docs/agents/review.md) says what the evidence holds.
- **Name behaviour, not code.** Documentation, ADRs, and specs describe what Trulic does in the words of `CONTEXT.md`. Class, test, and file names go stale with each refactor, so they belong in code comments next to the code, not in prose.
- **Test each sentence.** If a reader who has the diff and the linked issue learns nothing from the sentence, delete it.
- **Use the Trulic brand in each report.** A report that an agent or the toolchain generates as a page, a chart, or a document uses the palette and the hue jobs in the [brand guide](docs/brand/README.md). Show the Trulic logo where the format can hold an image: `logo.svg` on a light background, `docs/brand/logo-dark.svg` on a dark one.
- Leave out a section that has nothing to say. Do not write "none" or "N/A". The one exception is the "Nothing known" line under **Pull requests**.
- Use the STE100 rules under **Pull requests** for all of these texts.

## Pull requests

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

## Releases

Before you tag a release, check the [Neon High assessment and optimization pass](CONTRIBUTING.md#release-performance-review) for that version.
Use the rerun rule there to assess changes since the last pass.
Before you publish a draft, verify that the tag still points to the candidate that passed the release checks.

## Agent skills

### Issue tracker

GitHub Issues on `trulic/trulic`, via the `gh` CLI. Every issue also carries a GitHub issue type (`Bug`, `Feature`, `Task`, `Decision`, `Umbrella`). See `docs/agents/issue-tracker.md`.

### Triage labels

Triage labels carry workflow state, and the Priority field carries importance. See `docs/agents/triage-labels.md`.

### Domain docs

Start with the [README](README.md) for what Trulic does and [CONTEXT.md](CONTEXT.md) for its vocabulary.
Take the syntax of Trulic from the [language guide](docs/guide/language/README.md), as an author does, and [close the gaps that you find](docs/agents/compiler.md#dogfooding).
Use the [language reference](docs/language-reference.md) for supported syntax, behavior and limits.
Use the [usage guide](docs/guide/README.md) for examples.
Read the relevant [decision records](docs/adr/README.md) for the reasons and constraints behind a design.
Check any disagreement against the toolchain before you describe a feature as supported.

## Compiler

Read the [compiler implementation guide](docs/agents/compiler.md) before changing language constructs, compiler architecture, or dogfooded modules. It states the compiler's layering and target-framework constraints.

## Expression binder (single owner of scope/typing/traversal)

Use the shared binder for expression scope, typing, resolution, and traversal; downstream consumers must not re-derive them. Before changing these semantics or their consumers, read the [binder rules](docs/agents/compiler.md#expression-binder-single-owner-of-scopetypingtraversal).

## Parser

Before changing parsing or parser diagnostics, read the [parser guide](docs/agents/compiler.md#parser).

## Testing guidelines

Before adding tests or changing a test harness, read the relevant sections of the [testing guide](docs/agents/testing.md).

- **Test Trulic, not the repository.** A test feeds Trulic source, or a CLI or editor request, to the toolchain and asserts what a Trulic author sees. Do not add a test whose subject is CI workflows or scripts, Markdown prose or citations, this repository's own C# source read as text, or another test, gate, audit, or list of tests.
- **Tests can shrink.** Deleting or merging a test that adds no coverage of Trulic behaviour is a valid simplification.
- **Ask whether the test you add can go red.** Name the defect that makes it fail, and show it red once for a regression. Answer this in the PR, never with another gate.
- Behavior changes need happy-path and error-path test coverage. For other edits, run checks appropriate to the affected surface.
- **A regression test must be demonstrated red.** Run the new test against unfixed code before the fix lands. If it passes, find a deterministic observable that exposes the defect.
- A CI failure reported for a **superseded head** is checked against the current head's run before any diagnosis — pull logs only if it reproduces there
- When code maps an N-state model to an M-state vocabulary (state → outcome, severity → exit code, node kind → emit form, etc.), assert the full mapping — every input state to its expected output **and** exact counts. Existence assertions like `Assert.Contains("Failed", outcomes)` pass even when an extra state is mis-mapped into the same bucket; prefer `Assert.Equal(N, count_of_X)` or `byOutcome[X] == N`. Also assert cross-element consistency where the format has redundancy (e.g. TRX's per-test `outcome=` must agree with `ResultSummary/Counters`). See `Trx_Summary_Counters_Match_Per_Test_Outcomes` for the pattern.
- Pin the **whole output**, not only a substring or non-emptiness. Read [Output validation](docs/agents/testing.md#output-validation) before changing an output surface.
- **State the property. Keep a golden only where the property cannot be stated.** Follow the [golden-size and regeneration rules](docs/agents/testing.md#output-validation).
- When a component's contract is concurrency or lifecycle (schedulers, pools, cancel/dispose semantics), design a test seam up front: depend on an interface so a gated fake can hold operations mid-flight, then assert cancel-on-edit, dispose-drains, and no-stall deterministically. See `IIncrementalDriver` + `VerificationSchedulerConcurrencyTests`. Without the seam these contracts are untestable and the bugs surface only in review.
- Every shipped surface needs a CI job that builds and runs its tests — including the VS Code extension (`extension.yml`: type-check, unit tests, bundle) and benchmarks (the `--smoke` gate in `dotnet-tests.yml`). A surface CI never exercises is invisible to both tests and reviews.
- **Keep a finding as a test only when it pins Trulic behaviour a user can hit.** Turn such a finding into a regression test or an E2E assertion. Record other investigation results in the PR or the issue.
- **Add a grid axis only when the behaviour differs along it.** When a fix turns on a node-kind, resolution-route, or scope distinction that other constructs share, cross it with the existing axes. Otherwise one regression test is enough. Prefer removing the distinction through shared semantic ownership.
- **Derive one side of a comparison, not both.** Expected and actual values must have independent sources. When a test claims completeness, derive the population from Trulic's own sets, such as node kinds, diagnostic codes, or constructs, never from this repository's files or test classes.
- **A fixture that cannot express the state is an axis that cannot fail.** Ensure fixtures and assertions distinguish the relevant states, independent changes, and exact failure reasons. Widen the observable before adding cases that share its blind spot.
- **Fix what the change breaks; file what `main` already has.** Fix each defect that the change introduces, and each defect that the requested behavior needs, in the PR. Run the trigger on the base too. A defect that the base shows on the same input, and that the request does not cover, is pre-existing. Do not fix it in the PR unless the user brings it into scope. File it as an issue, and state its link to the change. A filed defect needs reproducible evidence: a reproducing test or input posted on the issue with the source tree SHA. Assign a GitHub issue type as specified in `docs/agents/issue-tracker.md`; labels describe orthogonal properties, not the issue kind.
- **Fix the mechanism, not the instance.** Find the decision that caused the defect and fix it at its owner. Audit other consumers of that decision. A consumer that the change does not reach, with the same defect on the base, holds a pre-existing defect.
- **Derive a defect sweep from the cause, not from the code around it.** Start with the wrong assumption and inspect every consumer that relies on it.
- Follow the [artifact-routing rules](docs/agents/testing.md#probes-and-diagnostics) for permanent coverage.
- Flag complete module snippets with **`emit`** to compile generated code and run their rows; unflagged snippets stop at analysis. Use **`no-verify`** only under the opt-out policy in [ADR-0017](docs/adr/0017-spec-honesty-cuts-and-rejections.md).

## Running tests and benchmarks

- Requires .NET 11 SDK (`dotnet --version` should show 11.x); if `dotnet` is not on PATH, use the full path (e.g., `/root/.dotnet/dotnet`)
- Prefer per-project test runs. `dotnet test src/Trulic.sln` runs sibling hosts concurrently and can exhaust container memory. See `CONTRIBUTING.md` § "Running Tests".
- **Check the test process exit code and confirm that the expected tests executed.** A `Passed!` summary can accompany an aborted run, and a filter matching no tests can exit successfully. Capture the test process status before another command or pipeline overwrites it.
- Read [Running tests and benchmarks](docs/agents/testing.md#running-tests-and-benchmarks) for project commands, verification-suite memory settings, and benchmark setup.

## Build configuration & analyzers

Before changing package references, analyzer settings, diagnostic codes, or ADR numbering, read [Build configuration & analyzers](docs/agents/compiler.md#build-configuration--analyzers).
