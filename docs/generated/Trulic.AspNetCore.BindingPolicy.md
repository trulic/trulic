# Module: Trulic.AspNetCore.BindingPolicy

[Source file](../../src/Trulic.AspNetCore/BindingPolicy.trulic)

_Project: `src/Trulic.AspNetCore`_

## Scenarios

- a custom method can also have a body · `HasBody` · verified
- only a structured parameter can take the body · `Parameter` · verified
- MVC owns other types, explicit binders and other greedy sources · `MvcBinding` · verified
- the explicit source comes first · `MvcBinding` · verified
- a server refusal takes precedence over parameter errors · `Respond` · verified
- preserve other server refusals · `UseModelError` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 29 passed ([HasBody](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/486173426f6479) 8, [Parameter](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/506172616d65746572) 4, [MvcBinding](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/4d766342696e64696e67) 9, [Respond](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/526573706f6e64) 4, [UseModelError](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/5573654d6f64656c4572726f72) 4)
- **Claims about all inputs:** none
- **Outcomes:** 25 of 25 with passing evidence (25 by examples: [HasBody](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/486173426f6479) 5, [Parameter](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/506172616d65746572) 3, [MvcBinding](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/4d766342696e64696e67) 14, [Respond](Trulic.AspNetCore.BindingPolicy.md#/declarations/function/526573706f6e64) 3)
- **Would we notice a change?** [29 changes](Trulic.AspNetCore.BindingPolicy.md#/evidence) · 29 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/42696e64696e67"></a>

### `private enum Binding`

| Member | Value | Wire string |
|---|---|---|
| `Text` | 0 | `Text` |
| `Fields` | 1 | `Fields` |
| `Body` | 2 | `Body` |
| `Header` | 3 | `Header` |
| `Defer` | 4 | `Defer` |
| `InvalidHeader` | 5 | `InvalidHeader` |

<a id="/declarations/enum/536f75726365"></a>

### `private enum Source`

| Member | Value | Wire string |
|---|---|---|
| `Body` | 0 | `Body` |
| `Header` | 1 | `Header` |
| `OtherGreedy` | 2 | `OtherGreedy` |
| `Values` | 3 | `Values` |

<a id="/declarations/enum/526573706f6e7365"></a>

### `private enum Response`

| Member | Value | Wire string |
|---|---|---|
| `Invoke` | 0 | `Invoke` |
| `ValidationProblem` | 1 | `ValidationProblem` |
| `StatusProblem` | 2 | `StatusProblem` |

<a id="/declarations/function/486173426f6479"></a>

### `private pure HasBody`(method: `String`): `Boolean`

ASP.NET Core supplies the canonical spelling of known methods.

**Rule:** cases of `method`

| case | result | shown by |
|---|---|---|
| `"GET"` | `false` | ["a custom method can also have a body", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/1) |
| `"HEAD"` | `false` | ["a custom method can also have a body", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/2) |
| `"DELETE"` | `false` | ["a custom method can also have a body", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/3) |
| `"OPTIONS"` | `false` | ["a custom method can also have a body", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/4) |
| `_` | `true` | ["a custom method can also have a body", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/5), ["a custom method can also have a body", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/6), ["a custom method can also have a body", row 7](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/7), ["a custom method can also have a body", row 8](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/8) |

**Verified behaviors:**

- **a custom method can also have a body** _[verified]_ — listed examples checked
  - <a id="/functions/HasBody/verify/1/row/1"></a>`"GET"` == false _[verified]_ — returned `false`
  - <a id="/functions/HasBody/verify/1/row/2"></a>`"HEAD"` == false _[verified]_ — returned `false`
  - <a id="/functions/HasBody/verify/1/row/3"></a>`"DELETE"` == false _[verified]_ — returned `false`
  - <a id="/functions/HasBody/verify/1/row/4"></a>`"OPTIONS"` == false _[verified]_ — returned `false`
  - <a id="/functions/HasBody/verify/1/row/5"></a>`"POST"` == true _[verified]_ — returned `true`
  - <a id="/functions/HasBody/verify/1/row/6"></a>`"PUT"` == true _[verified]_ — returned `true`
  - <a id="/functions/HasBody/verify/1/row/7"></a>`"PATCH"` == true _[verified]_ — returned `true`
  - <a id="/functions/HasBody/verify/1/row/8"></a>`"COPY"` == true _[verified]_ — returned `true`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/1)
- `false -> true` (occurrence 2) caught by `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/2)
- `false -> true` (occurrence 3) caught by `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/3)
- `false -> true` (occurrence 4) caught by `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/4)
- `true -> false` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/5), `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/6), `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 7](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/7), `Trulic.AspNetCore.BindingPolicy.HasBody` ["a custom method can also have a body", row 8](Trulic.AspNetCore.BindingPolicy.md#/functions/HasBody/verify/1/row/8)

<a id="/declarations/function/506172616d65746572"></a>

### `private pure Parameter`(isText: `Boolean`, hasBody: `Boolean`): [Binding](Trulic.AspNetCore.BindingPolicy.md#/declarations/enum/42696e64696e67)

A single text keeps its name in the route or query even on a method with a body.

**Rule:** decision table

| `isText` | `hasBody` | result | shown by |
|---|---|---|---|
| `true` | `_` | `Binding.Text` | ["only a structured parameter can take the body", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/1), ["only a structured parameter can take the body", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/2) |
| `_` | `true` | `Binding.Body` | ["only a structured parameter can take the body", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/3) |
| `_` | `_` | `Binding.Fields` | ["only a structured parameter can take the body", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/4) |

**Verified behaviors:**

- **only a structured parameter can take the body** _[verified]_ — listed examples checked
  - <a id="/functions/Parameter/verify/1/row/1"></a>`(isText: true, hasBody: true)` == Binding.Text _[verified]_ — returned a value
  - <a id="/functions/Parameter/verify/1/row/2"></a>`(isText: true, hasBody: false)` == Binding.Text _[verified]_ — returned a value
  - <a id="/functions/Parameter/verify/1/row/3"></a>`(isText: false, hasBody: true)` == Binding.Body _[verified]_ — returned a value
  - <a id="/functions/Parameter/verify/1/row/4"></a>`(isText: false, hasBody: false)` == Binding.Fields _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 5 changes · 5 caught by examples

- `(isText: Boolean, hasBody: Boolean) -> (hasBody: Boolean, isText: Boolean)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/2), `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/3)
- `(true, _); (_, true) -> (_, true); (true, _)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/1)
- `Binding.Text -> Binding.Fields` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/2)
- `Binding.Body -> Binding.Header` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/3)
- `Binding.Fields -> Binding.Body` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Parameter` ["only a structured parameter can take the body", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/Parameter/verify/1/row/4)

<a id="/declarations/function/4d766342696e64696e67"></a>

### `private pure MvcBinding`(generated: `Boolean`, customBinder: `Boolean`, source: [Source](Trulic.AspNetCore.BindingPolicy.md#/declarations/enum/536f75726365), isText: `Boolean`): [Binding](Trulic.AspNetCore.BindingPolicy.md#/declarations/enum/42696e64696e67)

A binder of the host takes precedence, even for an otherwise invalid header.

**Rule:** conditional

**when** `!generated || customBinder` — shown by ["MVC owns other types, explicit binders and other greedy sources", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/1), ["MVC owns other types, explicit binders and other greedy sources", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/2):

`Binding.Defer`

_otherwise_ — shown by ["MVC owns other types, explicit binders and other greedy sources", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/3), ["the explicit source comes first", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/1), ["the explicit source comes first", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/2), ["the explicit source comes first", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/3), ["the explicit source comes first", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/4), ["the explicit source comes first", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/5), ["the explicit source comes first", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/6):

```trulic
match source {
    OtherGreedy => Binding.Defer
    Body => Binding.Body
    Header => isText ? Binding.Header : Binding.InvalidHeader
    Values => isText ? Binding.Text : Binding.Fields
}
```

**Verified behaviors:**

- **MVC owns other types, explicit binders and other greedy sources** _[verified]_ — listed examples checked
  - <a id="/functions/MvcBinding/verify/1/row/1"></a>`(generated: false, customBinder: false, source: Source.Header, isText: false)` == Binding.Defer _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/1/row/2"></a>`(generated: true, customBinder: true, source: Source.Header, isText: false)` == Binding.Defer _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/1/row/3"></a>`(generated: true, customBinder: false, source: Source.OtherGreedy, isText: true)` == Binding.Defer _[verified]_ — returned a value
- **the explicit source comes first** _[verified]_ — listed examples checked
  - <a id="/functions/MvcBinding/verify/2/row/1"></a>`(generated: true, customBinder: false, source: Source.Body, isText: true)` == Binding.Body _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/2/row/2"></a>`(generated: true, customBinder: false, source: Source.Body, isText: false)` == Binding.Body _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/2/row/3"></a>`(generated: true, customBinder: false, source: Source.Header, isText: true)` == Binding.Header _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/2/row/4"></a>`(generated: true, customBinder: false, source: Source.Header, isText: false)` == Binding.InvalidHeader _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/2/row/5"></a>`(generated: true, customBinder: false, source: Source.Values, isText: true)` == Binding.Text _[verified]_ — returned a value
  - <a id="/functions/MvcBinding/verify/2/row/6"></a>`(generated: true, customBinder: false, source: Source.Values, isText: false)` == Binding.Fields _[verified]_ — returned a value

**Evidence:** 14 outcomes · 14 by rows · CC 8

**Mutation:** 13 changes · 13 caught by examples

- `(generated: Boolean, customBinder: Boolean) -> (customBinder: Boolean, generated: Boolean)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/2), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/3), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/4), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/5), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/6)
- `if (!generated || customBinder) { … } -> (removed)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/2)
- `!generated -> generated` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/2), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/3), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/4), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/5), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/6)
- `Binding.Defer -> Binding.InvalidHeader` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/2)
- `Binding.Defer -> Binding.InvalidHeader` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["MVC owns other types, explicit binders and other greedy sources", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/1/row/3)
- `Binding.Body -> Binding.Header` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/1), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/2)
- `isText ? … -> !isText ? …` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/3), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/4)
- `Binding.Header -> Binding.Defer` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/3)
- `Binding.InvalidHeader -> Binding.Text` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/4)
- `isText ? … -> !isText ? …` (occurrence 2) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/5), `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/6)
- `Binding.Text -> Binding.Fields` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 5](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/5)
- `Binding.Fields -> Binding.Body` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.MvcBinding` ["the explicit source comes first", row 6](Trulic.AspNetCore.BindingPolicy.md#/functions/MvcBinding/verify/2/row/6)

<a id="/declarations/function/526573706f6e64"></a>

### `private pure Respond`(refused: `Boolean`, errors: `Boolean`): [Response](Trulic.AspNetCore.BindingPolicy.md#/declarations/enum/526573706f6e7365)

**Rule:** decision table

| `refused` | `errors` | result | shown by |
|---|---|---|---|
| `true` | `_` | `Response.StatusProblem` | ["a server refusal takes precedence over parameter errors", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/1), ["a server refusal takes precedence over parameter errors", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/2) |
| `_` | `true` | `Response.ValidationProblem` | ["a server refusal takes precedence over parameter errors", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/3) |
| `_` | `_` | `Response.Invoke` | ["a server refusal takes precedence over parameter errors", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/4) |

**Verified behaviors:**

- **a server refusal takes precedence over parameter errors** _[verified]_ — listed examples checked
  - <a id="/functions/Respond/verify/1/row/1"></a>`(refused: true, errors: true)` == Response.StatusProblem _[verified]_ — returned a value
  - <a id="/functions/Respond/verify/1/row/2"></a>`(refused: true, errors: false)` == Response.StatusProblem _[verified]_ — returned a value
  - <a id="/functions/Respond/verify/1/row/3"></a>`(refused: false, errors: true)` == Response.ValidationProblem _[verified]_ — returned a value
  - <a id="/functions/Respond/verify/1/row/4"></a>`(refused: false, errors: false)` == Response.Invoke _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 5 changes · 5 caught by examples

- `(refused: Boolean, errors: Boolean) -> (errors: Boolean, refused: Boolean)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/2), `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/3)
- `(true, _); (_, true) -> (_, true); (true, _)` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/1)
- `Response.StatusProblem -> Response.Invoke` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/2)
- `Response.ValidationProblem -> Response.StatusProblem` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/3)
- `Response.Invoke -> Response.ValidationProblem` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.Respond` ["a server refusal takes precedence over parameter errors", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/Respond/verify/1/row/4)

<a id="/declarations/function/5573654d6f64656c4572726f72"></a>

### `private pure UseModelError`(status: `Integer`): `Boolean`

Only the unsupported content type has a corresponding MVC model error.

**Rule:** `status == 415`

**Verified behaviors:**

- **preserve other server refusals** _[verified]_ — listed examples checked
  - <a id="/functions/UseModelError/verify/1/row/1"></a>`413` == false _[verified]_ — returned a value
  - <a id="/functions/UseModelError/verify/1/row/2"></a>`414` == false _[verified]_ — returned a value
  - <a id="/functions/UseModelError/verify/1/row/3"></a>`415` == true _[verified]_ — returned a value
  - <a id="/functions/UseModelError/verify/1/row/4"></a>`416` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `== -> !=` (occurrence 1) caught by `Trulic.AspNetCore.BindingPolicy.UseModelError` ["preserve other server refusals", row 1](Trulic.AspNetCore.BindingPolicy.md#/functions/UseModelError/verify/1/row/1), `Trulic.AspNetCore.BindingPolicy.UseModelError` ["preserve other server refusals", row 2](Trulic.AspNetCore.BindingPolicy.md#/functions/UseModelError/verify/1/row/2), `Trulic.AspNetCore.BindingPolicy.UseModelError` ["preserve other server refusals", row 3](Trulic.AspNetCore.BindingPolicy.md#/functions/UseModelError/verify/1/row/3), `Trulic.AspNetCore.BindingPolicy.UseModelError` ["preserve other server refusals", row 4](Trulic.AspNetCore.BindingPolicy.md#/functions/UseModelError/verify/1/row/4)

## Verification work

- `Trulic.AspNetCore.BindingPolicy.HasBody` arguments · routine check · reached the input budget. Distinct inputs 480 of 480, checked 480, excluded 0, lost 0. Evaluator calls 480. Evaluator only. Sources Example 8, Boundary 6, Draw 476. Independent draws 48. Generator 5, seed 42.
- `Trulic.AspNetCore.BindingPolicy.UseModelError` arguments · routine check · reached the input budget. Distinct inputs 480 of 480, checked 480, excluded 0, lost 0. Evaluator calls 480. Evaluator only. Sources Example 4, Boundary 13, Draw 479. Independent draws 48. Generator 5, seed 42.
- `Trulic.AspNetCore.BindingPolicy.Parameter` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.AspNetCore.BindingPolicy.MvcBinding` arguments · routine check · checked the full admitted domain. Population 32 before admission. Distinct inputs 32 of 32, checked 32, excluded 0, lost 0. Evaluator calls 32. Evaluator only. Sources Example 9, Enumeration 32, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.AspNetCore.BindingPolicy.Respond` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 2.
- Inputs from the budget 1000. Evaluator calls 1000, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 25 outcomes · 25 by rows · CC 20

**Mutation:** 29 changes · 29 caught by examples

## Trust

No trust entries.

