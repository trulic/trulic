---
status: accepted
date: 2026-12-15
---

# ADR-0056: Statement and Item-List Separators, Statement-Only `if`, and Required `return`

Related: #1667, #1684, [ADR-0055](0055-contextual-keywords-and-ternary-conditional.md).

## Context

Trulic had four separator rules and two `if` grammars (#1667):

- A function body required `;` after each statement, also after its last expression and after `return match … { … };`. A statement could not wrap onto a second line at a binary operator or a `.member` call (`x > 0\n && y > 0`, `xs\n .take(1)`).
- An `if` expression did not allow `let` or `;` in its branches. An `if` statement required `;` and allowed `let`.
- The last expression of a block was its value, so a reader had to find the last line to know whether a block returned a value.
- `example Draft { … }` accepted fields without commas across lines. `Order { … }`, `with { … }`, and `init { … }` rejected a missing comma.

Trulic targets authors who write C# and TypeScript. [ADR-0055](0055-contextual-keywords-and-ternary-conditional.md) added `cond ? a : b` as a conditional value, so the `if` expression no longer had a job of its own.

## Decision

1. **Statement blocks.** Each statement starts with a hard keyword: `let`, `return`, `reject`, `emit`, `if`, or `match`. A bare expression is not a statement. Inside a statement, a line break is whitespace, so an expression wraps before or after any operator, `.`, `(`, `[`, `?`, `:`, `with`, or `rounded`. A statement ends where the next statement keyword or the closing `}` starts. `;` is optional. Two statements on one line need `;` between them, except after the `}` that ends an `if` or `match` statement.
2. **Item lists.** In `match` arms, `table` rows, and braced field lists (`Order { … }`, `with { … }`, `init { … }`, `is { … }`, `example { … }`), a line break or a comma separates two items, and a trailing comma is allowed. Inside `( … )` and `[ … ]`, a line break is whitespace and a comma separates items. Inside an item, a line break continues the item only after a trailing operator (`,`, `=>`, `?`, `:`, `+`, `&&`, `.`, and the other binary operators). A line that starts with an operator, `(`, `[`, or `.` starts a new item.
3. **`if` is a statement.** `if (condition) { … } else { … }` takes a parenthesized condition and is a statement only. `condition ? whenTrue : whenFalse` is the only conditional value. An `if` in an expression gets a parse error that names `?:`.
4. **`return` is required.** A function body gives its value with `return`. A block arm of a `match` is a statement block, and its `return` leaves the function. A value `match` arm is an expression.
5. **Canonical layout.** `trulic compile fix` removes each `;` that ends a line and joins a wrapped expression onto one line. A braced field list stays on one line with commas, or puts one item on each line without commas, as its author wrote it.

## Consequences

- Every `.trulic` file, documentation example, and test fixture moved to the new syntax in the same change.
- A block has no implicit value. The binder, the type checker, the outcome analysis, and code generation read a block's value only from its `return` statements.
- An error message that asked for `;` now asks for a line break or `;`. A bare expression in a block reports the statement keywords, and its help asks for `return`. A line in an item list that starts with a binary operator or `.` gets its own error, which says that the line break ended the item.
- Conditional values in living documentation and in `docs.json` use `?:`. The `if (…) { … } else { … }` form no longer appears in generated text.

## Constraints

- Every statement starts with a hard keyword. A new statement form that starts with an expression or an operator, such as an assignment or a bare call for its effect, needs an explicit end-of-statement rule. Reopen this decision before you add one.
- No statement keyword can continue an expression. If `match` or another statement keyword becomes a postfix or infix operator, a line break before it becomes ambiguous.

## Alternatives

| Option | Outcome |
| --- | --- |
| Keep the last expression of a block as its value, as in Rust | Rejected. With line breaks as whitespace, a reader cannot see where the value starts. The `if` and `match` statement forms needed special cases to tell a returned value from a statement. |
| End a statement at a line break unless an operator ends the line, as in Go and JavaScript | Rejected. The leading-operator wrap (`\n && y`, `\n .take(1)`) is common C# style, and the hard statement keywords make the rule unnecessary. |
| Continue an item when the next line cannot start one, such as a line that starts with `&&` | Rejected. The end of an item would depend on the token after the break, and a reader must check that token. One rule for every item list is easier to read, and the error names the fix. |
| Keep an author's wrap in `compile fix` | Deferred. The formatter lays out an expression on one line. Keeping a wrap needs a layout rule for each operator and for each list kind, because a line that starts with an operator ends an item. |
| Keep `if` expressions next to `?:` | Rejected. Two forms for one conditional value, with different `let` and `;` rules in their branches. |
| Keep commas on multiline braced lists | Rejected by the owner (#1684). `shape`, `match`, `table`, and `example` already put one item on each line without commas. |
