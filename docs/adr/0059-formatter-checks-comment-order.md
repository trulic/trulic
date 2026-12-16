---
status: accepted
date: 2026-12-16
---

# ADR-0059: The formatter checks the comments of its output

Related: #1810. Supersedes one consequence of [ADR-0051](0051-lossless-concrete-syntax-tree.md): "the formatter needs no second lex of its output".

## Context

Under [ADR-0051](0051-lossless-concrete-syntax-tree.md), the formatter marks each comment that it writes. A comment that it does not write stops the format with TRULIC9002. This check proves that each comment is in the output. It does not prove that the comments keep their order, or that a line comment does not hold a comment that the formatter writes after it on the same line.

#1810 lets the formatter keep the comments of a braced item list written over lines, where it refused such a list before. Seven review rounds of #1810 found inputs where a placement rule moved one comment past another. Each fix of a rule let a new input through. The placement rules are local: one member takes comments while another member waits for comments at its end. No rule sees the order of the whole output.

## Decision

After it prints a module, the formatter parses the output and compares its comments with the comments of the source, in order and by text. The order is the source order, except where the formatter moves a clause on purpose. It writes the clauses of a function in a fixed order: `because`, `rejects`, `using`, `fulfills`, `check`, the `verify` blocks with rows, and then the `verify … forall` blocks. The comments of a clause move with the clause. The spaces at the end of a line do not count, because the printer drops them. Then the formatter formats its output again, and the output must come back unchanged. When a comment differs, or the second format changes the output, the format stops with TRULIC9002, and the message says that the formatter would move the comment. The author moves the comment and runs `trulic compile fix` again, as for a comment that the formatter would drop.

The placement rules stay. They decide where a comment goes. The check makes sure that no rule changes the order, and that the next format does not move a comment again.

## Constraints

- The printer writes each comment with the text it has in the source, except the spaces at the end of a line. A comment that the printer changed in another way would fail the check.
- The output of the formatter is a module that the parser reads. The next compile parses it in any case.
- The check parses the output twice and formats it once more. This is cheap next to the analysis of the module.

## Alternatives considered

- **More placement rules.** Each review round found a new input. The rules see one member at a time, and the order is a property of the whole output.
- **A new diagnostic code for a moved comment.** The author does the same thing for a moved comment and for a dropped comment, and the CLI skips the file in both cases. One code keeps one skip path.

## Consequences

- No format changes the order of the comments or puts a comment into a line comment, except that the comments of a moved clause move with it. A second format of the output changes nothing.
- Some inputs that the formatter wrote with comments out of order now stop with TRULIC9002. An example is a comment on its own line inside a statement that wraps, before a comment at the end of the statement. `trulic compile` reports such a file with the error TRULIC9002 and fails, where it gave the warning TRULIC9001 before. A comment that the formatter would drop fails the build in the same way.
- The CLI reports such a file as "formatting would drop or move a comment".
