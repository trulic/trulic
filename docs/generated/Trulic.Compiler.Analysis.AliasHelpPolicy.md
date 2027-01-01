# Module: Trulic.Compiler.Analysis.AliasHelpPolicy

[Source file](../../src/Trulic.Compiler/Analysis/AliasHelpPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> The help of a constrained-alias refusal (TRULIC2093, TRULIC2094). Help is
> offered only where following it analyzes, so the advice depends on what the
> binder knows about the refused pair: where it stands, whether the values
> under the aliases still hold aliases, whether the raw values have an
> equality, and whether the source's raw value converts to the target alias.
> The analyzer reads those facts from the binder and this table picks the
> advice. Compiled into Trulic.Compiler through the checked-in bootstrap
> snapshot (ADR-0018).

## Scenarios

- sibling advice · `SiblingAdvice` · verified
- base advice · `BaseAdvice` · verified
- builder advice · `BuilderAdvice` · verified
- argument advice · `ArgumentAdvice` · verified
- advice texts · `Text` · verified

**Evidence in this build** · source `ce2af32e5d02`

- **Build:** passed
- **Examples:** 33 passed ([SiblingAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/5369626c696e67416476696365) 6, [BaseAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/42617365416476696365) 4, [BuilderAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/4275696c646572416476696365) 4, [ArgumentAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/417267756d656e74416476696365) 4, [Text](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/54657874) 15)
- **Claims about all inputs:** none
- **Outcomes:** 35 of 35 with passing evidence (35 by examples: [SiblingAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/5369626c696e67416476696365) 8, [BaseAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/42617365416476696365) 4, [BuilderAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/4275696c646572416476696365) 4, [ArgumentAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/417267756d656e74416476696365) 4, [Text](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/function/54657874) 15)
- **Would we notice a change?** [35 changes](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/evidence) · 35 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/416c696173416476696365"></a>

### `private enum AliasAdvice`

The advice a refusal gives.

| Member | Value | Wire string |
|---|---|---|
| `UnwrapOperands` | 0 | `UnwrapOperands` |
| `UnwrapOperandsAndElements` | 1 | `UnwrapOperandsAndElements` |
| `UnwrapContained` | 2 | `UnwrapContained` |
| `UnwrapContainedAndElements` | 3 | `UnwrapContainedAndElements` |
| `NoEquality` | 4 | `NoEquality` |
| `UnwrapBase` | 5 | `UnwrapBase` |
| `UnwrapContainedBase` | 6 | `UnwrapContainedBase` |
| `UnwrapContainerAlias` | 7 | `UnwrapContainerAlias` |
| `UnwrapBuilderSource` | 8 | `UnwrapBuilderSource` |
| `UseOrValidate` | 9 | `UseOrValidate` |
| `UseOrRevalidate` | 10 | `UseOrRevalidate` |
| `UseExpected` | 11 | `UseExpected` |
| `PassOrRevalidate` | 12 | `PassOrRevalidate` |
| `PassOrRevalidateElements` | 13 | `PassOrRevalidateElements` |
| `PassExpected` | 14 | `PassExpected` |

<a id="/declarations/function/5369626c696e67416476696365"></a>

### `private pure SiblingAdvice`(inside: `Boolean`, elements: `Boolean`, comparable: `Boolean`): [AliasAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/enum/416c696173416476696365)

The advice for two sibling aliases that meet at an equality, as operands
or inside them. Unwrapping helps only where the raw values have an
equality, and it must reach the aliases the unwrapped values still hold.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!comparable) {
        return AliasAdvice.NoEquality
    }
    if (inside) {
        return elements ? AliasAdvice.UnwrapContainedAndElements : AliasAdvice.UnwrapContained
    }
    return elements ? AliasAdvice.UnwrapOperandsAndElements : AliasAdvice.UnwrapOperands
}
```

</details>

**Verified behaviors:**

- **sibling advice** _[verified]_ — listed examples checked
  - <a id="/functions/SiblingAdvice/verify/1/row/1"></a>`(inside: false, elements: false, comparable: true)` == AliasAdvice.UnwrapOperands _[verified]_ — returned a value
  - <a id="/functions/SiblingAdvice/verify/1/row/2"></a>`(inside: false, elements: true, comparable: true)` == AliasAdvice.UnwrapOperandsAndElements _[verified]_ — returned a value
  - <a id="/functions/SiblingAdvice/verify/1/row/3"></a>`(inside: true, elements: false, comparable: true)` == AliasAdvice.UnwrapContained _[verified]_ — returned a value
  - <a id="/functions/SiblingAdvice/verify/1/row/4"></a>`(inside: true, elements: true, comparable: true)` == AliasAdvice.UnwrapContainedAndElements _[verified]_ — returned a value
  - <a id="/functions/SiblingAdvice/verify/1/row/5"></a>`(inside: false, elements: false, comparable: false)` == AliasAdvice.NoEquality _[verified]_ — returned a value
  - <a id="/functions/SiblingAdvice/verify/1/row/6"></a>`(inside: true, elements: true, comparable: false)` == AliasAdvice.NoEquality _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

- `(inside: Boolean, elements: Boolean) -> (elements: Boolean, inside: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/2), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3)
- `(elements: Boolean, comparable: Boolean) -> (comparable: Boolean, elements: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 6](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/6)
- `if (!comparable) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 5](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/5), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 6](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/6)
- `!comparable -> comparable` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/2), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/4), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 5](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/5), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 6](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/6)
- `AliasAdvice.NoEquality -> AliasAdvice.UnwrapBase` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 5](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/5), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 6](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/6)
- `if (inside) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/4)
- `elements ? … -> !elements ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/4)
- `AliasAdvice.UnwrapContainedAndElements -> AliasAdvice.NoEquality` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/4)
- `AliasAdvice.UnwrapContained -> AliasAdvice.UnwrapContainedAndElements` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/3)
- `elements ? … -> !elements ? …` (occurrence 2) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/2)
- `AliasAdvice.UnwrapOperandsAndElements -> AliasAdvice.UnwrapContained` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/2)
- `AliasAdvice.UnwrapOperands -> AliasAdvice.UnwrapOperandsAndElements` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` ["sibling advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/SiblingAdvice/verify/1/row/1)

<a id="/declarations/function/42617365416476696365"></a>

### `private pure BaseAdvice`(inside: `Boolean`, container: `Boolean`): [AliasAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/enum/416c696173416476696365)

The advice for an alias beside its own base: inside the operands, at a
container the alias renames, or at the operands.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| inside is true (`inside`) | `AliasAdvice.UnwrapContainedBase` | ["base advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/1), ["base advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/2) |
| inside is false | `container ? AliasAdvice.UnwrapContainerAlias : AliasAdvice.UnwrapBase` | ["base advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/3), ["base advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/4) |

**Verified behaviors:**

- **base advice** _[verified]_ — listed examples checked
  - <a id="/functions/BaseAdvice/verify/1/row/1"></a>`(inside: true, container: false)` == AliasAdvice.UnwrapContainedBase _[verified]_ — returned a value
  - <a id="/functions/BaseAdvice/verify/1/row/2"></a>`(inside: true, container: true)` == AliasAdvice.UnwrapContainedBase _[verified]_ — returned a value
  - <a id="/functions/BaseAdvice/verify/1/row/3"></a>`(inside: false, container: true)` == AliasAdvice.UnwrapContainerAlias _[verified]_ — returned a value
  - <a id="/functions/BaseAdvice/verify/1/row/4"></a>`(inside: false, container: false)` == AliasAdvice.UnwrapBase _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(inside: Boolean, container: Boolean) -> (container: Boolean, inside: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/3)
- `if (inside) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/2)
- `AliasAdvice.UnwrapContainedBase -> AliasAdvice.UnwrapContainerAlias` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/2)
- `container ? … -> !container ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/4)
- `AliasAdvice.UnwrapContainerAlias -> AliasAdvice.UnwrapBuilderSource` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/3)
- `AliasAdvice.UnwrapBase -> AliasAdvice.UnwrapContainedBase` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` ["base advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BaseAdvice/verify/1/row/4)

<a id="/declarations/function/4275696c646572416476696365"></a>

### `private pure BuilderAdvice`(sourceAlias: `Boolean`, converts: `Boolean`): [AliasAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/enum/416c696173416476696365)

The advice for a value a builder converts to an alias it does not
widen to. Validating the source helps only where its raw value converts
to the target alias.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| converts is false (`!converts`) | `AliasAdvice.UseExpected` | ["builder advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/3), ["builder advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/4) |
| converts is true | `sourceAlias ? AliasAdvice.UseOrRevalidate : AliasAdvice.UseOrValidate` | ["builder advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/1), ["builder advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/2) |

**Verified behaviors:**

- **builder advice** _[verified]_ — listed examples checked
  - <a id="/functions/BuilderAdvice/verify/1/row/1"></a>`(sourceAlias: true, converts: true)` == AliasAdvice.UseOrRevalidate _[verified]_ — returned a value
  - <a id="/functions/BuilderAdvice/verify/1/row/2"></a>`(sourceAlias: false, converts: true)` == AliasAdvice.UseOrValidate _[verified]_ — returned a value
  - <a id="/functions/BuilderAdvice/verify/1/row/3"></a>`(sourceAlias: true, converts: false)` == AliasAdvice.UseExpected _[verified]_ — returned a value
  - <a id="/functions/BuilderAdvice/verify/1/row/4"></a>`(sourceAlias: false, converts: false)` == AliasAdvice.UseExpected _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `(sourceAlias: Boolean, converts: Boolean) -> (converts: Boolean, sourceAlias: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/2), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/3)
- `if (!converts) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/4)
- `!converts -> converts` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/2), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/4)
- `AliasAdvice.UseExpected -> AliasAdvice.PassOrRevalidate` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/4)
- `sourceAlias ? … -> !sourceAlias ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/2)
- `AliasAdvice.UseOrRevalidate -> AliasAdvice.UseExpected` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/1)
- `AliasAdvice.UseOrValidate -> AliasAdvice.UseOrRevalidate` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` ["builder advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/BuilderAdvice/verify/1/row/2)

<a id="/declarations/function/417267756d656e74416476696365"></a>

### `private pure ArgumentAdvice`(elements: `Boolean`, converts: `Boolean`): [AliasAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/enum/416c696173416476696365)

The advice for an argument of a sibling alias of its parameter.
Revalidating helps only where the argument's raw value converts to the
parameter's alias, and must reach the alias elements the argument holds.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| converts is false (`!converts`) | `AliasAdvice.PassExpected` | ["argument advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/3), ["argument advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/4) |
| converts is true | `elements ? AliasAdvice.PassOrRevalidateElements : AliasAdvice.PassOrRevalidate` | ["argument advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/1), ["argument advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/2) |

**Verified behaviors:**

- **argument advice** _[verified]_ — listed examples checked
  - <a id="/functions/ArgumentAdvice/verify/1/row/1"></a>`(elements: false, converts: true)` == AliasAdvice.PassOrRevalidate _[verified]_ — returned a value
  - <a id="/functions/ArgumentAdvice/verify/1/row/2"></a>`(elements: true, converts: true)` == AliasAdvice.PassOrRevalidateElements _[verified]_ — returned a value
  - <a id="/functions/ArgumentAdvice/verify/1/row/3"></a>`(elements: false, converts: false)` == AliasAdvice.PassExpected _[verified]_ — returned a value
  - <a id="/functions/ArgumentAdvice/verify/1/row/4"></a>`(elements: true, converts: false)` == AliasAdvice.PassExpected _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `(elements: Boolean, converts: Boolean) -> (converts: Boolean, elements: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/4)
- `if (!converts) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/4)
- `!converts -> converts` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/2), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/4)
- `AliasAdvice.PassExpected -> AliasAdvice.UnwrapOperands` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/3), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/4)
- `elements ? … -> !elements ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/1), `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/2)
- `AliasAdvice.PassOrRevalidateElements -> AliasAdvice.PassExpected` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/2)
- `AliasAdvice.PassOrRevalidate -> AliasAdvice.PassOrRevalidateElements` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` ["argument advice", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/ArgumentAdvice/verify/1/row/1)

<a id="/declarations/function/54657874"></a>

### `private pure Text`(advice: [AliasAdvice](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/declarations/enum/416c696173416476696365), reason: `String`): `String`

The help text of an advice. The reason says why no conversion helps: the
two raw values for NoEquality, the refused conversion for UseExpected and
PassExpected. Every other advice reads no reason.

**Rule:** cases of `advice`

| case | result | shown by |
|---|---|---|
| `AliasAdvice.UnwrapOperands` | `"unwrap every alias layer on both operands before comparing the underlying values"` | ["advice texts", row 1](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/1) |
| `AliasAdvice.UnwrapOperandsAndElements` | `"unwrap every alias layer on both operands and on each element they hold before comparing the underlying values"` | ["advice texts", row 2](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/2) |
| `AliasAdvice.UnwrapContained` | `"unwrap the contained alias chains to their raw bases before comparing the containers"` | ["advice texts", row 3](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/3) |
| `AliasAdvice.UnwrapContainedAndElements` | `"unwrap the contained alias chains, and the alias elements inside them, to their raw bases before comparing the containers"` | ["advice texts", row 4](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/4) |
| `AliasAdvice.NoEquality` | `["these values cannot be compared: their raw values are ", reason, ", which have no equality"].join("")` | ["advice texts", row 5](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/5) |
| `AliasAdvice.UnwrapBase` | `"unwrap every alias layer before comparing the underlying values"` | ["advice texts", row 6](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/6) |
| `AliasAdvice.UnwrapContainedBase` | `"unwrap the contained alias values through every alias layer before comparing the containers"` | ["advice texts", row 7](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/7) |
| `AliasAdvice.UnwrapContainerAlias` | `"unwrap every layer of the container alias before comparing the containers"` | ["advice texts", row 8](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/8) |
| `AliasAdvice.UnwrapBuilderSource` | `"unwrap every alias layer on the source value before building the operand"` | ["advice texts", row 9](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/9) |
| `AliasAdvice.UseOrValidate` | `"use a value of the expected alias, or validate the source value for that alias"` | ["advice texts", row 10](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/10) |
| `AliasAdvice.UseOrRevalidate` | `"use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias"` | ["advice texts", row 11](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/11) |
| `AliasAdvice.UseExpected` | `["use a value of the expected alias; ", reason].join("")` | ["advice texts", row 12](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/12) |
| `AliasAdvice.PassOrRevalidate` | `"pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias"` | ["advice texts", row 13](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/13) |
| `AliasAdvice.PassOrRevalidateElements` | `"pass a value of the parameter's alias, or unwrap every argument alias layer and every alias element it holds, and revalidate it for that alias"` | ["advice texts", row 14](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/14) |
| `AliasAdvice.PassExpected` | `["pass a value of the parameter's alias; ", reason].join("")` | ["advice texts", row 15](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/15) |

**Verified behaviors:**

- **advice texts** _[verified]_ — listed examples checked
  - <a id="/functions/Text/verify/1/row/1"></a>`(AliasAdvice.UnwrapOperands, "")` == "unwrap every alias layer on both operands before comparing the underlying values" _[verified]_ — returned `"unwrap every alias layer on both operands before comparing the underlying values"`
  - <a id="/functions/Text/verify/1/row/2"></a>`(AliasAdvice.UnwrapOperandsAndElements, "")` == "unwrap every alias layer on both operands and on each element they hold before comparing the underlying values" _[verified]_ — returned `"unwrap every alias layer on both operands and on each element they hold before comparing the underlying values"`
  - <a id="/functions/Text/verify/1/row/3"></a>`(AliasAdvice.UnwrapContained, "")` == "unwrap the contained alias chains to their raw bases before comparing the containers" _[verified]_ — returned `"unwrap the contained alias chains to their raw bases before comparing the containers"`
  - <a id="/functions/Text/verify/1/row/4"></a>`(AliasAdvice.UnwrapContainedAndElements, "")` == "unwrap the contained alias chains, and the alias elements inside them, to their raw bases before comparing the containers" _[verified]_ — returned `"unwrap the contained alias chains, and the alias elements inside them, to their raw bases before comparing the containers"`
  - <a id="/functions/Text/verify/1/row/5"></a>``(AliasAdvice.NoEquality, "an `Integer` and a `String`")`` == "these values cannot be compared: their raw values are an \`Integer\` and a \`String\`, which have no equality" _[verified]_ — returned a value
  - <a id="/functions/Text/verify/1/row/6"></a>`(AliasAdvice.UnwrapBase, "")` == "unwrap every alias layer before comparing the underlying values" _[verified]_ — returned `"unwrap every alias layer before comparing the underlying values"`
  - <a id="/functions/Text/verify/1/row/7"></a>`(AliasAdvice.UnwrapContainedBase, "")` == "unwrap the contained alias values through every alias layer before comparing the containers" _[verified]_ — returned `"unwrap the contained alias values through every alias layer before comparing the containers"`
  - <a id="/functions/Text/verify/1/row/8"></a>`(AliasAdvice.UnwrapContainerAlias, "")` == "unwrap every layer of the container alias before comparing the containers" _[verified]_ — returned `"unwrap every layer of the container alias before comparing the containers"`
  - <a id="/functions/Text/verify/1/row/9"></a>`(AliasAdvice.UnwrapBuilderSource, "")` == "unwrap every alias layer on the source value before building the operand" _[verified]_ — returned `"unwrap every alias layer on the source value before building the operand"`
  - <a id="/functions/Text/verify/1/row/10"></a>`(AliasAdvice.UseOrValidate, "")` == "use a value of the expected alias, or validate the source value for that alias" _[verified]_ — returned `"use a value of the expected alias, or validate the source value for that alias"`
  - <a id="/functions/Text/verify/1/row/11"></a>`(AliasAdvice.UseOrRevalidate, "")` == "use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias" _[verified]_ — returned `"use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias"`
  - <a id="/functions/Text/verify/1/row/12"></a>``(AliasAdvice.UseExpected, "a `String` does not convert to `UserId`")`` == "use a value of the expected alias; a \`String\` does not convert to \`UserId\`" _[verified]_ — returned a value
  - <a id="/functions/Text/verify/1/row/13"></a>`(AliasAdvice.PassOrRevalidate, "")` == "pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias" _[verified]_ — returned `"pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias"`
  - <a id="/functions/Text/verify/1/row/14"></a>`(AliasAdvice.PassOrRevalidateElements, "")` == "pass a value of the parameter's alias, or unwrap every argument alias layer and every alias element it holds, and revalidate it for that alias" _[verified]_ — returned `"pass a value of the parameter's alias, or unwrap every argument alias layer and every alias element it holds, and revalidate it for that alias"`
  - <a id="/functions/Text/verify/1/row/15"></a>``(AliasAdvice.PassExpected, "a `String` does not convert to `UserId`")`` == "pass a value of the parameter's alias; a \`String\` does not convert to \`UserId\`" _[verified]_ — returned a value

**Evidence:** 15 outcomes · 15 by rows · CC 15

**Mutation:** 3 changes · 3 caught by examples

- `["these values cannot be compared: their raw values are ", reason, ", which have no equality"].join("") -> ["these values cannot be compared: their raw values are ", reason, ", which have no equality"].Reverse.join("")` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.Text` ["advice texts", row 5](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/5)
- `["use a value of the expected alias; ", reason].join("") -> ["use a value of the expected alias; ", reason].Reverse.join("")` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.Text` ["advice texts", row 12](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/12)
- `["pass a value of the parameter's alias; ", reason].join("") -> ["pass a value of the parameter's alias; ", reason].Reverse.join("")` (occurrence 1) caught by `Trulic.Compiler.Analysis.AliasHelpPolicy.Text` ["advice texts", row 15](Trulic.Compiler.Analysis.AliasHelpPolicy.md#/functions/Text/verify/1/row/15)

## Verification work

- `Trulic.Compiler.Analysis.AliasHelpPolicy.Text` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 15, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.AliasHelpPolicy.SiblingAdvice` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 6, Enumeration 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.AliasHelpPolicy.BaseAdvice` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.AliasHelpPolicy.BuilderAdvice` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.AliasHelpPolicy.ArgumentAdvice` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 1.
- Inputs from the budget 36. Evaluator calls 36, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 35 outcomes · 35 by rows · CC 29

**Mutation:** 35 changes · 35 caught by examples

## Trust

No trust entries.

