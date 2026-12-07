# Review guide

Read this guide before you review a change in this repository, as a local reviewer, a verifier, or Copilot. [AGENTS.md](../../AGENTS.md) holds the rules. This guide says what to look for, what evidence to give, and what to skip.

## What failure looks like

Rank findings by these consequences, the worst first:

1. **A false clean result.** `trulic compile` or the editor accepts a module that breaks its rules. Examples: a proof that does not hold, a check that cannot fail, a `verify` row that passes for the wrong reason, or a soundness floor that a user can override.
2. **Generated output that disagrees with the source.** Emitted C# or generated documentation behaves or says something other than the Trulic module.
3. **A diagnostic that lies.** The code, severity, location, counterexample, or message names the wrong cause.
4. **A test this change adds that cannot go red.** Apply [Ask whether the test you add can go red](../../AGENTS.md#testing-guidelines).
5. **Documentation that lies.** The code contradicts a claim in `docs/`, `CONTEXT.md`, an ADR, or a skill.
6. **A toolchain surface that falls behind.** The VS Code extension, the doc emitters, or the JSON artifact schema miss a user-visible construct.

## Evidence

- Give `file:line` and a trigger that a caller can reach. A guess from a name is not a finding.
- When a finding is one instance of a pattern, name the pattern and list every instance in the diff.
- Run the trigger on the base too. Mark a defect as pre-existing when the base shows it on the same input and the change does not set out to fix it, whether or not the diff changes that code. Give both outputs.
- When examples change, check corpus expectations in every consuming test project, including the LSP and extension.
- When a diagnostic rejects a formerly clean fixture, preserve its legal compilation or execution path with an exhaustive fixture.
- Trace documented states through discharge, dispatch and badge policy. Check whether the sampler actually runs.
- For verification-state changes, compare ADR-0002's table, language-reference §6.9.3, and `CONTEXT.md`. Check rendered markers and the assertions of each cited test.
- Check changed source text as strict UTF-8 when generated punctuation differs across platforms.
- When authored labels enter a table or link, try CR, LF and CRLF and check the complete row and link target.
- When a red run needs a test seam, run the negative control for the removed mechanism again against the seam as it ships. A red run with other wiring does not show that the final test can fail.
- A change that hides a value in generated output must hide it in every producer of text that can carry it, not only the one it edits. Search for each place that formats the same source, such as a row projection, a caller quote, or a mutation edit, and try a fixture through each.
- A disclosure check that reads names misses values that reach a page under another name. Try a name a pattern binds at a tagged field, in a guard and in a nested `match`, and a literal passed to a tagged parameter of another function.
- A change that rewrites or synthesizes a name, such as a pattern head or a qualified case, can lose the declaring module. Try it with a selective import that hides the declaration, a local declaration of the same name, and the name nested one level deeper.

## Skip

- Regenerated output: `docs/generated/`, golden files, and `mutation-baseline.json`. Review the generator change and the property the output pins, not each line. Flag a golden change that the PR does not explain.
- `artifacts/`: local evidence that does not ship.
- Style and format that the analyzers enforce.
- Missing tests for CI workflows, documentation prose, citations, or repository structure. Do not ask for a gate over a test, an audit, or a document; [Test Trulic, not the repository](../../AGENTS.md#testing-guidelines).

## Nits

Report at most three nits. Report no nits when the review has a blocker.

## Summary

Start the summary with the count, for example "3 findings: 1 blocker, 2 nits". When nothing needs a fix, write "No findings".

For outcome-analysis changes, follow owner identity and claim kind into concrete-row filters, mutation baselines, suggestions and incremental reports. Inference tests must inspect the binder expression type independently of destination widening; include an arithmetic control that fits the destination with a different type.
