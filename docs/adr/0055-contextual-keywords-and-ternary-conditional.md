---
status: accepted (the `if` expression superseded in part by ADR-0056)
date: 2026-12-15
---

# ADR-0055: Contextual Keywords and Ternary Conditional Expressions

Related: #1666, #1420, #1684. [ADR-0056](0056-statement-and-item-list-separators.md) later removed `if` expressions.

## Context

Two friction points surfaced repeatedly across real domain specifications:

1. **Ordinary domain words were globally reserved (#1666).** The lexer reserved 69 words unconditionally, including common domain vocabulary such as `Floor`, `Ceiling`, `Away`, `to`, `by`, `on`, `tag`, `when`, `where`, `it`, and `rationale`. Authors could not declare `shape Lease { Floor: Integer, Ceiling: Money }`, `enum Side { Home, Away }`, or parameters named `to` and `by`.
2. **Value selection was verbose (#1420).** Choosing between two values required an `if` expression, `if (cond) { a } else { b }`, which added braces and noise inside expressions, lambdas, and decision tables, while also leaving living documentation to render top-level conditionals as opaque formulas rather than linked decision rows.

## Decision

1. **Shrink hard keywords to 30 and make the remaining 39 words contextual (#1666).**
   - Hard keywords stay reserved everywhere: the 22 structural and control words (`module`, `import`, `pure`, `contextual`, `extern`, `shape`, `entity`, `union`, `enum`, `error`, `trait`, `type`, `let`, `if`, `else`, `match`, `table`, `return`, `reject`, `emit`, `true`, `false`), the 2 visibility modifiers (`private`, `public`), and the 6 PascalCase built-in constructors (`Some`, `None`, `Option`, `Result`, `List`, `Map`).
   - All remaining 39 clause, verification, and rounding words lex as ordinary identifiers and are recognized by the parser only in their grammatical slots. The parser retags each recognized contextual token in the concrete syntax tree so downstream tools, formatting, and semantic highlighting distinguish keyword uses from identifier uses without re-parsing.
   - Module-level `rationale { … }` still triggers raw-prose lexing only at brace depth zero before declarations; elsewhere `rationale` is an ordinary identifier.
   - `it` resolves as the verification subject only inside `verify` blocks, where binding `it` as a `forall`, lambda, `let`, or pattern variable is rejected; outside `verify` blocks it is an ordinary identifier.

2. **Add the ternary conditional expression `cond ? a : b` (#1420).**
   - **Precedence:** `?:` sits below `||` and above `=>` lambdas; `with` binds tighter than `?:` so `cond ? r with { A: 1 } : r` updates only the true branch.
   - **Ban unparenthesized nesting:** Another `?:` directly inside the condition, `?` branch, or `:` branch without parentheses is a syntax error. Multi-way value selection belongs in `match` or `table`, or uses explicit parentheses.
   - **Guard `rounded` operands:** A `rounded` expression directly inside any slot of `?:` reports `TRULIC1012` until parenthesized, matching binary operators.
   - **No `??` or `?.`:** Optionality stays explicit through `Option<T>` and `match`.
   - **Shared semantics:** `?:` lowers to the one conditional HIR node, sharing lazy branch evaluation, call-site effect rules (`TRULIC2139`), SMT encoding, outcome obligations (`TRULIC3005`), and mutation analysis.

3. **Surface top-level conditionals in living documentation (`DocSystem` artifact version `0.47`).**
   - When a function body returns a conditional directly, living documentation emits a `conditional` rule carrying the condition, both branch values, and both branch outcome ids (then = 1, else = 0), rendered as a two-row `when` / `_otherwise_` table (or fenced `when` / `_otherwise_` blocks when a part spans multiple lines) with **"shown by"** links and full disclosure redaction.
   - Inline ternaries inside larger expressions remain in their enclosing formula in canonical `cond ? a : b` form.

## Consequences

- Authors can use `Floor`, `Ceiling`, `Away`, `to`, `by`, `on`, `tag`, `when`, `where`, `rationale`, and other contextual words as fields, enum members, parameters, and local bindings (`it` is free outside `verify` blocks and stays reserved for the verification subject inside them).
- `?` is now a valid punctuation token, so malformed syntax containing `?` reports a parse error (`TRULIC1001`) instead of an illegal-character lexer error (`TRULIC1006`).
- Generated `docs.json` moves from artifact version `0.46` to `0.47` to add the `conditional` rule variant.
- TextMate syntax highlighting uses contextual patterns for `rounded <Mode> to|by`, `transitions on`, `tag`, `it` in `verify` blocks, and `where` in `forall` headers, while keeping remaining line-insensitive clause words in its fallback `#keywords` group; the LSP semantic tokens provider overrides every token authoritatively from the concrete syntax tree.

## Constraints

- This decision assumes contextual keywords never introduce ambiguous expression-statement starts; hard keywords continue to anchor every statement and top-level declaration form needed for error recovery.
- This decision assumes nested ternary chains are discouraged in favor of `match` and `table`; if a future language revision admits chained ternaries without parentheses, revisit this ADR.

## Alternatives

| Option | Outcome |
| --- | --- |
| Keep all 69 keywords globally reserved and add escape syntax (`@Floor`) | Rejected. Escaped domain names hurt specification readability for business readers. |
| Allow right-associative unparenthesized `a ? b : c ? d : e` chains | Rejected. Chained ternaries obscure precedence and compete with `match` and `table`, which Trulic already provides for multi-way rules. |
| Render top-level returned `?:` as a plain `formula` rule in living docs | Rejected. A plain formula loses per-branch **"shown by"** evidence links and breaks parity with `match` and `table` decision documentation. |
