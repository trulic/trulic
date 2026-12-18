---
status: accepted
date: 2026-12-16
amended: 2026-12-18
---

# ADR-0060: A lambda takes its parameters in one list and can have a block body

Related: #1670, #1805.

## Context

A callback of `fold` or `reduce` takes an accumulator and an element. Before #1670, a lambda took one parameter, so such a callback was curried: `acc => x => acc + x`. The binder, the typer, the evaluator and the emitter each found the inner lambda again and treated the pair as one callback of two parameters. Code generation turned the pair back into one C# lambda and renamed a shadowed outer parameter. A body was one expression, so a callback that needed a helper value or a branch moved its logic into a private function, or repeated a subexpression. `patterns/money.trulic` computed one remainder three times in a nested `count` to avoid a helper.

## Decision

- A lambda head names one parameter bare, `x => …`, or several in parentheses, `(acc, x) => …`. `(x) => …` is legal, and the formatter writes it `x => …`.
- A lambda that returns another lambda is a parse error (TRULIC1001). Its help names the one-list form. `trulic compile fix` does not rewrite it.
- A collection operation fixes the parameter count of its callback: two for `fold` and `reduce`, one for every other operation. Another count is TRULIC2120, which names the head to write. `_` can repeat, and then the body cannot read `_`; another repeated name is TRULIC1001.
- A body can be a block in braces. The block holds `let`, `if`, `match` and `return`, under the rules of a function body: every path ends with `return` (TRULIC2185 at the lambda), an unread `let` warns, and a guard narrows the paths after it. `return` leaves the lambda, also from a `match` arm. The lambda's value is the join of the returned values.
- A block body cannot `reject` or `emit` (TRULIC2139). A landing inside it throws, as one in an expression body does.
- A call in a lambda body to a function whose only rejections come from a `check … rejects` on a function without a `rejects` clause stays legal. Such a check is a throwing precondition for every caller (§3.3 of the language reference), and a lambda is one more caller. *Superseded by [ADR-0069](0069-a-function-check-declares-its-rejection.md): every function check declares its rejection, and a lambda handles such a call with a `match`.*

## Constraints

- A callback runs once per element, or not at all, inside an intrinsic. The intrinsic has no channel to carry a rejection or an intent out of one call of the callback. This is why a block body cannot `reject` or `emit`.
- Each intrinsic callback has a fixed parameter count. A callback that a user function takes, of any count, would need a function type in signatures, which Trulic does not have.
- A block body reuses the statement rules and the analyses of a function body, so a lambda body adds no new statement form.

## Alternatives considered

- **Keep the curried form beside the list form.** Two spellings of one callback, and every consumer keeps the code that reads a curried pair as one callback. Trulic is early, and the corpus moved in the same change.
- **Rewrite the curried form with `trulic compile fix`.** The corpus had eight curried sites, and the parse error names the replacement. A fix would keep a parser path for a form the language no longer has.
- **`reject` in a block body that rejects through the enclosing function.** The emitted callback runs inside a host collection call. The rejection would need an exception across that call and a catch at the function, which is the throw that the rejection channel replaces.
- **Treat a throwing check as a rejection that a lambda caller must declare (#1805).** A direct call of the same function does not declare it either. The rule belongs to all callers or none, and changing it for all callers is a separate language decision. [ADR-0069](0069-a-function-check-declares-its-rejection.md) made that decision for all callers.
- **Expression bodies only, with a `let … in` expression.** A second binding form beside the `let` statement, and no branch with an early `return`.

## Consequences

- Each curried lambda in existing source is a parse error. Its help names the replacement.
- A logic hash that covers a `fold` or `reduce` changes, because the callback is one lambda with two parameters. A mutation baseline records the new hash.
- Taint flows from the receiver to every parameter of a callback. The element parameter of a curried `fold` had no tags before.
- The SMT tier does not encode a lambda. A claim that reaches a block lambda is refused as a claim that reaches an expression lambda is.
