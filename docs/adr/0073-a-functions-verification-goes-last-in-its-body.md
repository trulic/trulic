---
status: accepted
date: 2026-12-18
---

# ADR-0073: A function's verification goes last inside its body

Related: #1671, #1877, #1685, #1688. Amends the accepted residual of [ADR-0012](0012-verify-subject-keyword-and-expectation-binder.md).

## Context

A function wrote its `verify` and `verify … forall` blocks between the signature and the body (#1671). The reader met the examples before the rule they check, and a long block pushed the body off the screen. Nothing but the position after a signature tied a block to its function. A block written between two functions belonged to the function below it. A comment or a deleted function between the two could move the block to a neighbour that has the same signature, and its rows then checked that neighbour with no error.

The formatter also wrote each block over several lines, even a block of one short row (#1877). Most blocks in the corpus have one or two rows, so the verification took more lines than the rule.

## Decision

- A function's verification goes last inside its body: first the statements, then one blank line, then each `verify` and `verify … forall` block. The braces of the body own the blocks.
- The blocks are declarations, not statements. They never run, and a row never reads a local of the body. A row reads the names that it read before: the module scope and the bindings of its `forall`.
- A `verify` block in a nested block, such as a branch, a statement after the verification, and a `verify` block outside a declaration are parse errors (`TRULIC1015`).
- A block before the body is an error (`TRULIC2212`). The error carries a fix, and `trulic compile fix` applies it. The fix moves each block and the comments above it to the end of the body. A block that shares a line with code, as in a one-line function, also moves, with a comment written before it on its line. A comment that ends an earlier line stays with the code on that line.
- A function with no clauses after its return type opens its body on the signature line (`pure F(n: Integer): Integer {`). A clause (`rejects`, `check`, `using`, `fulfills`) keeps the brace on a line of its own, so the clauses stay apart from the statements.
- A block of one row with no comment prints on one line when the whole block fits the width with its indentation: `verify "doubles" { (2) == 4 }`. The formatter reads the printed row, not the source lines, so the result does not change on a second run. This rule applies to every owner of a `verify` block. A `verify … forall` law keeps its claims on lines of their own. A block of several rows, a block that does not fit, or a row with a comment keeps one row on each line.
- A `///` comment may describe a `verify … forall` block, a tag declaration and a `transitions` block. The docs show each note next to its claim, its tag or its transition graph. A note on a transition command stays with the command.
- An extern function has no body, so its blocks stay after the signature. An alias, a shape's `transitions` block and a projection keep the placement that they had.

## Constraints

- The parser can tell a block from a statement by the head `verify "label"` or `verify {`. If a statement can start with the same tokens, the body needs another marker.
- The verification of a function is not part of its logic. The hash that detects a change of logic, and each docs listing of the body, leave the blocks out.
- The formatter keeps the order of comments (ADR-0059). The one-line block form holds no comment, so a block with a comment keeps its lines.

## Alternatives considered

- **Keep the header form and only compact it.** The block stays far from the rule that it checks, and the ownership problem stays.
- **A `verify` block after the closing brace.** This is the detached form that the ownership problem comes from: the block and its function are two neighbours again.
- **Accept both forms for some releases.** Two layouts would stay in the corpus, the docs and the tools. The fix migrates a module in one step, so the old form is an error now.
- **Keep the brace on its own line for every function.** Without a clause, the separate line holds only the brace. The layout that #1671 proposes opens the body on the signature line.

## Consequences

- The residual risk of ADR-0012 is now smaller. A block that moves with its whole function keeps its subject. A block that an author moves by hand into a different function checks that function, and no diagnostic tells.
- A signature that fits the width only without ` {` now breaks its parameters over lines.
- The `docs.json` artifact has a `docs` field on a `forall` claim, a tag declaration and a transition graph (artifact 0.57).
