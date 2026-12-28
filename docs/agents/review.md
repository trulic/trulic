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
- Mark a defect as pre-existing under [Fix what the change breaks; file what `main` already has](../../AGENTS.md#testing-guidelines), and give the outputs of both runs.

## Changes to generated JSON

A generic type reaches JSON through many positions, and a defect in one position often repeats in the next. Check them together, before you write the first finding.

- Follow each declared type argument through each container and declaration that the change reaches: a list, an option, a map value, a nested generic record and a union case. `IntegerJsonWriteTests` holds the expected set.
- For each converter that the generated code attaches to a property, check what the host can still control: a converter that the host registers for the type or as `JsonConverter<object>`, a naming policy on the enclosing record, an alias of the type, and the exact `JsonException.Path` of a rejected nested value. `UnionJsonRoundTripTests.PlainInlineUnionFields_PreserveJsonExceptionPathAndHostConverters` shows the pattern.
- Run semantic analysis on a probe module before you emit it. C# from a module with errors proves nothing.

## Skip

- Regenerated output: `docs/generated/`, golden files, and `mutation-baseline.json`. Review the generator change and the property the output pins, not each line. Flag a golden change that the PR does not explain.
- `artifacts/`: local evidence that does not ship.
- Style and format that the analyzers enforce.
- Missing tests for CI workflows, documentation prose, citations, or repository structure ([Test Trulic, not the repository](../../AGENTS.md#testing-guidelines)).

## Nits

Report up to three nits, and none when the review has a blocker.

## Summary

Start the summary with the count, for example "3 findings: 1 blocker, 2 nits". When nothing needs a fix, write "No findings".
